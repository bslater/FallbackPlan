using System.Buffers.Binary;
using System.Text;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.Repository.Format.Resources;

namespace FallbackPlan.Repository.Format.Manifests;

/// <summary>One directory entry: raw name bytes, the entry's manifest object identifier, and its kind (specification 06 §5 key 1).</summary>
public sealed record TreeEntry(ReadOnlyMemory<byte> Name, ObjectId ObjectId, EntryKind EntryKind);

/// <summary>
/// A directory (specification 06 §5, object type <c>0x03</c>). Entries are
/// sorted by the <b>raw bytes</b> of their names — byte order, never a
/// collation, because collation is locale-dependent and would break object
/// identifiers. A sharded directory chains manifests via
/// <see cref="Continuation"/> (06 §9); metadata, name, and normalisation
/// ride on the first manifest of a chain only.
/// </summary>
public sealed record TreeManifest
{
    /// <summary>The sorted entries (key 1).</summary>
    public required IReadOnlyList<TreeEntry> Entries { get; init; }

    /// <summary>The directory's own metadata (key 2); null on chain continuations.</summary>
    public EntryMetadata? Metadata { get; init; }

    /// <summary>The directory's name, raw bytes (key 3); null on continuations.</summary>
    public ReadOnlyMemory<byte>? Name { get; init; }

    /// <summary>The name's normalisation (key 4); null on continuations.</summary>
    public NameNormalisation? NameNormalisation { get; init; }

    /// <summary>The next manifest in a sharded chain (key 5); null on the last and on unsharded trees.</summary>
    public ObjectId? Continuation { get; init; }

    /// <summary>
    /// The accounts the access lists this manifest covers name by number,
    /// sorted by kind and then by id (key 6, format 11); null where it names
    /// none. Any manifest of a chain may carry it, each naming its own
    /// entries' accounts.
    /// </summary>
    public IReadOnlyList<AccountName>? AccountNames { get; init; }
}

/// <summary>
/// Encodes and decodes tree manifests, enforcing 06 §5's sorting and
/// duplicate rules per manifest; whole-chain rules live in
/// <see cref="TreeChain"/>.
/// </summary>
public static class TreeManifestCodec
{
    /// <summary>Encodes a tree manifest canonically.</summary>
    /// <exception cref="ManifestValidationException">The manifest violates specification 06 §5.</exception>
    public static byte[] Encode(TreeManifest manifest)
    {
        ThrowHelper.ThrowIfNull(manifest);
        ValidateEntryOrder(manifest.Entries);
        if (manifest.AccountNames is { } accountNames)
        {
            ValidateAccountNames(accountNames);
        }

        var isFirst = manifest.Name is not null;
        if (isFirst != (manifest.NameNormalisation is not null) || (manifest.Metadata is not null && !isFirst))
        {
            throw new ManifestValidationException(Strings.TreeManifestCodec_MetadataNameNameNormalisationRide);
        }

        var writer = new CanonicalCborWriter();
        var keyCount = 1
            + (manifest.Metadata is not null ? 1 : 0)
            + (manifest.Name is not null ? 1 : 0)
            + (manifest.NameNormalisation is not null ? 1 : 0)
            + (manifest.Continuation is not null ? 1 : 0)
            + (manifest.AccountNames is not null ? 1 : 0);

        writer.WriteStartMap(keyCount);
        writer.WriteKey(1);
        writer.WriteStartArray(manifest.Entries.Count);
        foreach (var entry in manifest.Entries)
        {
            writer.WriteStartArray(3);
            writer.WriteByteString(entry.Name.Span);
            writer.WriteByteString(entry.ObjectId.ToArray());
            writer.WriteUnsignedInteger((ushort)entry.EntryKind);
            writer.WriteEndArray();
        }

        writer.WriteEndArray();

        if (manifest.Metadata is { } metadata)
        {
            writer.WriteKey(2);
            FileVersionManifestCodec.WriteMetadata(writer, metadata);
        }

        if (manifest.Name is { } name)
        {
            writer.WriteKey(3);
            writer.WriteByteString(name.Span);
        }

        if (manifest.NameNormalisation is { } normalisation)
        {
            writer.WriteKey(4);
            writer.WriteUnsignedInteger((byte)normalisation);
        }

        if (manifest.Continuation is { } continuation)
        {
            writer.WriteKey(5);
            writer.WriteByteString(continuation.ToArray());
        }

        if (manifest.AccountNames is { } names)
        {
            writer.WriteKey(6);
            writer.WriteStartArray(names.Count);
            foreach (var account in names)
            {
                writer.WriteStartArray(3);
                writer.WriteUnsignedInteger((byte)account.Kind);
                if (account.IsLinux)
                {
                    writer.WriteUnsignedInteger(account.Number);
                }
                else
                {
                    writer.WriteByteString(account.Sid.Span);
                }

                writer.WriteTextString(account.Name);
                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndMap();

        var encoded = writer.Encode();
        if (encoded.Length > FormatLimits.MaxMetadataObjectSize)
        {
            throw new ManifestValidationException(Strings.FormatTreeManifestCodec_EncodedTreeManifestBytesDirectory(encoded.Length));
        }

        return encoded;
    }

    /// <summary>Decodes and validates one tree manifest.</summary>
    /// <exception cref="ManifestValidationException">The bytes violate specification 06 §5 — a damage finding.</exception>
    public static TreeManifest Decode(ReadOnlyMemory<byte> data)
    {
        try
        {
            return DecodeCore(data);
        }
        catch (CborFormatException exception)
        {
            throw new ManifestValidationException(Strings.FormatTreeManifestCodec_TreeManifestNotCanonicalCBOR(exception.Message), exception);
        }
    }

    private static TreeManifest DecodeCore(ReadOnlyMemory<byte> data)
    {
        var reader = new CanonicalCborReader(data);
        var count = reader.ReadStartMap();

        List<TreeEntry>? entries = null;
        EntryMetadata? metadata = null;
        byte[]? name = null;
        NameNormalisation? normalisation = null;
        ObjectId? continuation = null;
        List<AccountName>? accountNames = null;

        for (var i = 0; i < count; i++)
        {
            switch (reader.ReadKey())
            {
                case 1:
                    var entryCount = reader.ReadStartArray(maxCount: 10_000_000);
                    entries = new List<TreeEntry>(entryCount);
                    for (var j = 0; j < entryCount; j++)
                    {
                        var elements = reader.ReadStartArray(maxCount: 3);
                        if (elements != 3)
                        {
                            throw new ManifestValidationException(Strings.FormatTreeManifestCodec_TreeEntryExactlyThreeElements(elements));
                        }

                        var entryName = reader.ReadByteString(maxLength: 1024);
                        var objectId = ObjectId.FromBytes(reader.ReadFixedByteString(32));
                        var kind = reader.ReadUInt16();
                        if (kind is < 1 or > 4)
                        {
                            throw new ManifestValidationException(Strings.FormatFileVersionManifestCodec_EntryKindUnassigned(kind));
                        }

                        reader.ReadEndArray();
                        entries.Add(new TreeEntry(entryName, objectId, (EntryKind)kind));
                    }

                    reader.ReadEndArray();
                    break;
                case 2:
                    metadata = FileVersionManifestCodec.ReadMetadata(reader);
                    break;
                case 3:
                    name = reader.ReadByteString(maxLength: 1024);
                    break;
                case 4:
                    var norm = reader.ReadByte();
                    if (norm > 2)
                    {
                        throw new ManifestValidationException(Strings.FormatFileVersionManifestCodec_NameNormalisationUnassigned(norm));
                    }

                    normalisation = (NameNormalisation)norm;
                    break;
                case 5:
                    continuation = ObjectId.FromBytes(reader.ReadFixedByteString(32));
                    break;
                case 6:
                    accountNames = ReadAccountNames(reader);
                    break;
                default:
                    throw new ManifestValidationException(Strings.TreeManifestCodec_TreeManifestCarriesUnknownKey);
            }
        }

        reader.ReadEndMap();
        reader.AssertEndOfDocument();

        if (entries is null)
        {
            throw new ManifestValidationException(Strings.TreeManifestCodec_TreeManifestOmitsEntries);
        }

        ValidateEntryOrder(entries);
        if (accountNames is not null)
        {
            ValidateAccountNames(accountNames);
        }

        return new TreeManifest
        {
            Entries = entries,
            Metadata = metadata,
            // A null byte[] would silently convert to a PRESENT empty
            // memory through the implicit conversion — keep absence absent.
            Name = name is null ? null : (ReadOnlyMemory<byte>?)name,
            NameNormalisation = normalisation,
            Continuation = continuation,
            AccountNames = accountNames,
        };
    }

    /// <summary>
    /// Reads key 6. Each entry's kind is read before its id, because the kind
    /// says whether the id is a number or a SID.
    /// </summary>
    private static List<AccountName> ReadAccountNames(CanonicalCborReader reader)
    {
        var count = reader.ReadStartArray(maxCount: 10_000_000);
        var names = new List<AccountName>(count);
        for (var i = 0; i < count; i++)
        {
            var elements = reader.ReadStartArray(maxCount: 3);
            if (elements != 3)
            {
                throw new ManifestValidationException(Strings.FormatTreeManifestCodec_AccountNameExactlyThreeElements(elements));
            }

            var kind = reader.ReadUnsignedInteger();
            if (kind is < (ulong)AccountNameKind.LinuxAccount or > (ulong)AccountNameKind.WindowsDomainGroup)
            {
                throw new ManifestValidationException(Strings.FormatTreeManifestCodec_AccountNameKindUnassigned(kind));
            }

            AccountName account;
            if (kind <= (ulong)AccountNameKind.LinuxGroup)
            {
                var number = reader.ReadUnsignedInteger();
                if (number > uint.MaxValue)
                {
                    throw new ManifestValidationException(Strings.FormatTreeManifestCodec_AccountNameNumberPastU32(number));
                }

                account = AccountName.Posix((AccountNameKind)kind, (uint)number, reader.ReadTextString(maxUtf8Length: MaxAccountNameBytes));
            }
            else
            {
                var sid = reader.ReadByteString(maxLength: MaxDeclarableSidBytes);
                account = AccountName.Windows((AccountNameKind)kind, sid, reader.ReadTextString(maxUtf8Length: MaxAccountNameBytes));
            }

            reader.ReadEndArray();
            names.Add(account);
        }

        reader.ReadEndArray();
        return names;
    }

    /// <summary>The longest name key 6 holds, in UTF-8 bytes.</summary>
    private const int MaxAccountNameBytes = 512;

    /// <summary>
    /// The longest a SID's count of sub-authorities can declare it. A SID
    /// holds at most fifteen, and one that declares more is refused as a SID
    /// that does not read, not as a string too long.
    /// </summary>
    private const int MaxDeclarableSidBytes = 8 + (4 * byte.MaxValue);

    /// <summary>
    /// 06 §5 key 6, held at write and at read alike: present only where it
    /// names someone, strictly ascending by kind and then by id, an assigned
    /// kind, a SID that reads and is <c>S-1-5-21-…</c>, and a name of 1 to
    /// 512 UTF-8 bytes.
    /// </summary>
    internal static void ValidateAccountNames(IReadOnlyList<AccountName> names)
    {
        if (names.Count == 0)
        {
            throw new ManifestValidationException(Strings.TreeManifestCodec_AccountNamesEmpty);
        }

        for (var i = 0; i < names.Count; i++)
        {
            var account = names[i];
            if (account.Kind is < AccountNameKind.LinuxAccount or > AccountNameKind.WindowsDomainGroup)
            {
                throw new ManifestValidationException(Strings.FormatTreeManifestCodec_AccountNameKindUnassigned((byte)account.Kind));
            }

            if (!account.IsLinux)
            {
                ValidateSid(account.Sid.Span);
            }

            var nameBytes = Encoding.UTF8.GetByteCount(account.Name);
            if (nameBytes is 0 or > MaxAccountNameBytes)
            {
                throw new ManifestValidationException(Strings.FormatTreeManifestCodec_AccountNameNameLength(nameBytes));
            }

            if (i > 0 && AccountName.IdOrder.Compare(names[i - 1], account) >= 0)
            {
                throw new ManifestValidationException(Strings.TreeManifestCodec_AccountNamesMUSTSortByKindThenId);
            }
        }
    }

    /// <summary>
    /// A SID in binary form: revision 1, its count of sub-authorities, the
    /// 48-bit identifier authority big-endian, then each sub-authority
    /// little-endian. Key 6 names only authority 5 with a first sub-authority
    /// of 21, the accounts and groups of a machine or a domain.
    /// </summary>
    private static void ValidateSid(ReadOnlySpan<byte> sid)
    {
        if (sid.Length < 8 || sid[0] != 1 || sid[1] is < 1 or > 15 || sid.Length != 8 + (4 * sid[1]))
        {
            throw new ManifestValidationException(Strings.TreeManifestCodec_AccountNameSidUnreadable);
        }

        if (!sid[2..8].SequenceEqual(NtAuthority) || BinaryPrimitives.ReadUInt32LittleEndian(sid[8..]) != 21)
        {
            throw new ManifestValidationException(Strings.TreeManifestCodec_AccountNameSidNotOfTheForm);
        }
    }

    /// <summary>Identifier authority 5, as a SID holds it.</summary>
    private static ReadOnlySpan<byte> NtAuthority => [0, 0, 0, 0, 0, 5];

    /// <summary>
    /// 06 §5: ascending raw-byte order, no duplicate names. Entries differing
    /// only by case or normalisation are legitimate — that becomes a
    /// restore-plan conflict, never a capture error.
    /// </summary>
    internal static void ValidateEntryOrder(IReadOnlyList<TreeEntry> entries)
    {
        for (var i = 1; i < entries.Count; i++)
        {
            var comparison = entries[i - 1].Name.Span.SequenceCompareTo(entries[i].Name.Span);

            if (comparison > 0)
            {
                throw new ManifestValidationException(Strings.TreeManifestCodec_TreeEntriesMUSTSortedRaw);
            }

            if (comparison == 0)
            {
                throw new ManifestValidationException(Strings.TreeManifestCodec_TreeMUSTNOTContainTwo);
            }
        }
    }
}

/// <summary>
/// Whole-chain validation for sharded directories (specification 06 §9):
/// every manifest except the last carries a continuation, chain-order
/// sorting applies to the <b>logical</b> concatenated list, head-only fields
/// stay on the head, every manifest that names an account gives it one name,
/// and a cycle or missing continuation target is a damage finding — a
/// truncated directory that reads as complete is silent data loss.
/// </summary>
public static class TreeChain
{
    /// <summary>
    /// Validates an ordered chain of decoded manifests against 06 §9 and
    /// returns the logical entry list.
    /// </summary>
    /// <exception cref="ManifestValidationException">The chain violates 06 §9 — a damage finding.</exception>
    public static IReadOnlyList<TreeEntry> ValidateAndFlatten(IReadOnlyList<TreeManifest> chain)
    {
        ThrowHelper.ThrowIfNull(chain);

        if (chain.Count == 0)
        {
            throw new ManifestValidationException(Strings.TreeChain_TreeChainLeastOneManifest);
        }

        if (chain[0].Name is null)
        {
            throw new ManifestValidationException(Strings.TreeChain_FirstManifestChainCarriesName);
        }

        var entries = new List<TreeEntry>();

        for (var i = 0; i < chain.Count; i++)
        {
            var manifest = chain[i];
            var isLast = i == chain.Count - 1;

            if (isLast != (manifest.Continuation is null))
            {
                throw new ManifestValidationException(Strings.TreeChain_EachManifestExceptLastCarries);
            }

            if (i > 0 && (manifest.Name is not null || manifest.NameNormalisation is not null || manifest.Metadata is not null))
            {
                throw new ManifestValidationException(Strings.TreeChain_ContinuationsMUSTNOTCarryMetadata);
            }

            if (i > 0 && entries.Count > 0 && manifest.Entries.Count > 0 &&
                entries[^1].Name.Span.SequenceCompareTo(manifest.Entries[0].Name.Span) >= 0)
            {
                throw new ManifestValidationException(Strings.TreeChain_EveryEntryManifestMUSTSort);
            }

            entries.AddRange(manifest.Entries);
        }

        // The whole logical list obeys §5's rules, not just each shard.
        TreeManifestCodec.ValidateEntryOrder(entries);
        _ = AccountNamesOf(chain);

        return entries;
    }

    /// <summary>
    /// The accounts a chain's manifests name (06 §5 key 6), merged: sorted
    /// by kind and then by id, each once. Empty where none names any.
    /// </summary>
    /// <exception cref="ManifestValidationException">
    /// A manifest's names break 06 §5, or two manifests give one account two
    /// names (06 §9) — a damage finding.
    /// </exception>
    public static IReadOnlyList<AccountName> AccountNamesOf(IReadOnlyList<TreeManifest> chain)
    {
        ThrowHelper.ThrowIfNull(chain);

        var named = new List<AccountName>();
        foreach (var manifest in chain)
        {
            if (manifest.AccountNames is { } names)
            {
                TreeManifestCodec.ValidateAccountNames(names);
                named.AddRange(names);
            }
        }

        named.Sort(AccountName.IdOrder);

        var merged = new List<AccountName>(named.Count);
        foreach (var account in named)
        {
            if (merged.Count > 0 && AccountName.IdOrder.Compare(merged[^1], account) == 0)
            {
                if (!string.Equals(merged[^1].Name, account.Name, StringComparison.Ordinal))
                {
                    throw new ManifestValidationException(Strings.TreeChain_OneAccountTwoNames);
                }

                continue;
            }

            merged.Add(account);
        }

        return merged;
    }
}
