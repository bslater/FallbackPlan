using Bodu;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.Repository.Format.Resources;

namespace FallbackPlan.Repository.Format.Descriptor;

/// <summary>
/// Serialises and parses the repository descriptor (specification 01 §3;
/// FR-REP-002, NFR-COMP-003): <c>FBPKREPO</c> magic, u16 version, u16
/// reserved, u32 body length (max 65 536), deterministic CBOR body keys 1–8,
/// SHA-256 over everything before the digest. The magic is checked first —
/// an object without it is "not a FallbackPlan repository", never a parse
/// error — and the digest is verified before the body is interpreted.
/// </summary>
public static class RepositoryDescriptorCodec
{
    /// <summary>The descriptor magic, <c>"FBPKREPO"</c>.</summary>
    public static ReadOnlySpan<byte> Magic => "FBPKREPO"u8;

    /// <summary>The fixed framing before the body: magic, version, reserved, length.</summary>
    public const int HeaderLength = 16;

    /// <summary>The trailing SHA-256 length.</summary>
    public const int DigestLength = 32;

    /// <summary>The Argon2id KDF profile value (specification 01 §3.3).</summary>
    public const ushort KdfProfileArgon2id = 0x0001;

    /// <summary>
    /// The sealed-data-plane feature (ADR-0042): a format-v2 write-only
    /// repository names it in <c>required_features</c>, so a reader that
    /// predates it refuses through the 01 §3.2 path with the identifier
    /// named, never by half-reading sealed blobs.
    /// </summary>
    public const ushort FeatureSealedDataPlane = 0x0001;

    /// <summary>
    /// The reclaim-authority feature
    /// ([ADR-0055](../../../docs/adr/0055-reclaim-authority.md) §4): a
    /// repository naming it in <c>required_features</c> signs its tombstones
    /// under the reclaim key rather than the signing key, and a collector
    /// verifies them that way.
    /// </summary>
    /// <remarks>
    /// A repository-level statement and deliberately not the tombstone's own
    /// <c>schema_version</c>. A per-object version is a per-object choice and
    /// the attacker makes it — write a schema-1 tombstone and the weaker key
    /// is back. Required rather than optional for the same reason: an
    /// optional feature lets an older collector proceed and accept
    /// signing-key tombstones, which is the downgrade this exists to stop.
    /// </remarks>
    public const ushort FeatureReclaimAuthority = 0x0002;

    /// <summary>
    /// The relocatable-records feature
    /// ([ADR-0052](../../../docs/adr/0052-relocatable-records-format-v3.md)
    /// Amendment 1): a repository at format 3 or later names it in
    /// <c>required_features</c> — and a format-2 repository never does — so a
    /// reader that predates format 3 refuses through the 01 §3.2 path with
    /// the identifier named, rather than half-reading records whose nonces
    /// it would misconstruct.
    /// </summary>
    public const ushort FeatureRelocatableRecords = 0x0003;

    /// <summary>
    /// The index-generations feature
    /// ([ADR-0096](../../../docs/adr/0096-format-4-an-index-generation-per-delta.md)):
    /// a format-4 repository names it in <c>required_features</c>, beside
    /// <see cref="FeatureRelocatableRecords"/>, and a format-2 or format-3
    /// one never does. A reader that predates format 4 refuses the
    /// repository by that name at open, rather than refusing each delta's
    /// unknown key 12 and reporting the index damaged.
    /// </summary>
    public const ushort FeatureIndexGenerations = 0x0004;

    /// <summary>
    /// The delta-checkpoints feature
    /// ([ADR-0097](../../../docs/adr/0097-format-5-a-checkpoint-carries-its-deltas.md)):
    /// a format-5 repository names it in <c>required_features</c>, beside
    /// <see cref="FeatureIndexGenerations"/>, and an earlier one never does.
    /// A reader that predates format 5 refuses the repository by that name
    /// at open, rather than refusing each checkpoint's unknown key 10 and
    /// reporting the index damaged.
    /// </summary>
    public const ushort FeatureDeltaCheckpoints = 0x0005;

    /// <summary>
    /// <c>file-flags-and-link-forms</c>: a manifest may keep a file's or a
    /// folder's flags (06 §4.1 key 11) and name a link a mount point (06 §4
    /// key 14)
    /// ([ADR-0184](../../../docs/adr/0184-format-6-a-manifest-keeps-a-files-flags-and-a-links-form.md)):
    /// a format-6 repository names it in <c>required_features</c>, beside
    /// <c>delta-checkpoints</c>, and no earlier format may. A reader that
    /// predates format 6 refuses the repository by that name rather than
    /// reporting its first manifest carrying either key as damage.
    /// </summary>
    public const ushort FeatureFileFlagsAndLinkForms = 0x0006;

    /// <summary>
    /// <c>stand-in-failures</c>: a capture failure may say that what stands
    /// at its path is what the snapshot before held there (06 §8.1 key 4)
    /// ([ADR-0197](../../../docs/adr/0197-format-7-a-failure-says-what-stands-in-its-place.md)):
    /// a format-7 repository names it in <c>required_features</c>, beside
    /// <c>file-flags-and-link-forms</c>, and no earlier format may. A reader
    /// that predates format 7 refuses the repository by that name rather than
    /// reporting its first error manifest carrying the key as damage.
    /// </summary>
    public const ushort FeatureStandInFailures = 0x0007;

    /// <summary>
    /// <c>reference-runs</c>: a large file's segment references and holes may
    /// be written in reference runs its manifest lists in key 15 (06 §4,
    /// §4.4) ([ADR-0202](../../../docs/adr/0202-format-8-a-large-files-references-are-written-in-runs.md)):
    /// a format-8 repository names it in <c>required_features</c>, beside
    /// <c>stand-in-failures</c>, and no earlier format may. A reader that
    /// predates format 8 refuses the repository by that name rather than
    /// reading a large file's manifest as a file of nothing.
    /// </summary>
    public const ushort FeatureReferenceRuns = 0x0008;

    /// <summary>
    /// <c>unstated-record-lengths</c>: a record's cleartext header states no
    /// plaintext length, and a container that frames its records so is
    /// stamped 9 (04 §2.1)
    /// ([ADR-0223](../../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md)):
    /// a format-9 repository names it in <c>required_features</c>, beside
    /// <c>reference-runs</c>, and no earlier format may. A reader that
    /// predates format 9 refuses the repository by that name rather than
    /// reporting every header it writes as damage.
    /// </summary>
    public const ushort FeatureUnstatedRecordLengths = 0x0009;

    /// <summary>
    /// <c>padded-records</c>: a writer stores every record it frames under
    /// compression profile <c>zstd-padme-v1</c>, padded to a Padmé length
    /// (10 §4.2)
    /// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)):
    /// a format-10 repository names it in <c>required_features</c>, beside
    /// <c>unstated-record-lengths</c>, and no earlier format may. A reader
    /// that predates format 10 refuses the repository by that name rather
    /// than meeting a compression profile it does not know in every record.
    /// </summary>
    public const ushort FeaturePaddedRecords = 0x000A;

    /// <summary>
    /// <c>account-names</c>: a tree manifest may name the accounts its
    /// entries' access lists name by number (06 §5 key 6)
    /// ([ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)):
    /// a format-11 repository names it in <c>required_features</c>, beside
    /// <c>padded-records</c>, and no earlier format may. A reader that
    /// predates format 11 refuses the repository by that name at open rather
    /// than refusing, as damage, every folder whose tree names an account.
    /// </summary>
    public const ushort FeatureAccountNames = 0x000B;

    /// <summary>
    /// <c>blob-sealing-agreements</c>: a data blob's records seal their keys
    /// under one key agreement, each record's wrapping key derived with its
    /// object, and its data blobs are stamped 12 (05 §2.2)
    /// ([ADR-0235](../../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)):
    /// a format-12 repository names it in <c>required_features</c>, beside
    /// <c>account-names</c>, and no earlier format may. A reader that
    /// predates format 12 refuses the repository by that name at open rather
    /// than finding every data record's share refusing to open.
    /// </summary>
    public const ushort FeatureBlobSealingAgreements = 0x000C;

    /// <summary>The feature identifiers this implementation understands.</summary>
    private static readonly HashSet<ushort> Implemented =
    [
        FeatureSealedDataPlane, FeatureReclaimAuthority, FeatureRelocatableRecords, FeatureIndexGenerations,
        FeatureDeltaCheckpoints, FeatureFileFlagsAndLinkForms, FeatureStandInFailures, FeatureReferenceRuns,
        FeatureUnstatedRecordLengths, FeaturePaddedRecords, FeatureAccountNames, FeatureBlobSealingAgreements,
    ];

    /// <summary>Serialises a descriptor to its store bytes.</summary>
    public static byte[] Serialize(RepositoryDescriptor descriptor)
    {
        ThrowHelper.ThrowIfNull(descriptor);

        if (descriptor.KdfSalt.Length != 16)
        {
            throw new ArgumentException(Strings.RepositoryDescriptorCodec_KDFSaltExactlyBytes, nameof(descriptor));
        }

        // Only formats 2 to 8 are written (ADR-0042 §1, ADR-0052, ADR-0096,
        // ADR-0097, ADR-0184, ADR-0197, ADR-0202; format 1 withdrawn before freeze), and a descriptor of
        // any is nothing without its sealing public key — the verifier every
        // open compares against. A caller handing over anything else is a bug
        // refused here rather than a stored contradiction.
        if (!FormatVersions.IsReadable(descriptor.FormatVersion))
        {
            throw new ArgumentException(
                Strings.FormatRepositoryDescriptorCodec_FormatNotWritten(
                    FormatVersions.SealedDataPlane, FormatLimits.LatestFormatVersion),
                nameof(descriptor));
        }

        if (descriptor.SealingPublicKey.Length != 32)
        {
            throw new ArgumentException(
                Strings.FormatRepositoryDescriptorCodec_SealingKeyLength(descriptor.FormatVersion),
                nameof(descriptor));
        }

        if (FeatureVersionDisagreement(descriptor.FormatVersion, descriptor.RequiredFeatures) is { } disagreement)
        {
            throw new ArgumentException(disagreement, nameof(descriptor));
        }

        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(9);
        writer.WriteKey(1);
        writer.WriteByteString(descriptor.RepositoryId.ToArray());
        writer.WriteKey(2);
        writer.WriteUnsignedInteger(descriptor.FormatVersion);
        writer.WriteKey(3);
        writer.WriteStartArray(descriptor.RequiredFeatures.Count);
        foreach (var feature in descriptor.RequiredFeatures)
        {
            writer.WriteUnsignedInteger(feature);
        }

        writer.WriteEndArray();
        writer.WriteKey(4);
        writer.WriteStartArray(descriptor.OptionalFeatures.Count);
        foreach (var feature in descriptor.OptionalFeatures)
        {
            writer.WriteUnsignedInteger(feature);
        }

        writer.WriteEndArray();
        writer.WriteKey(5);
        writer.WriteStartMap(5);
        writer.WriteKey(1);
        writer.WriteUnsignedInteger(KdfProfileArgon2id);
        writer.WriteKey(2);
        writer.WriteByteString(descriptor.KdfSalt.Span);
        writer.WriteKey(3);
        writer.WriteUnsignedInteger(descriptor.KdfParameters.MemoryKiB);
        writer.WriteKey(4);
        writer.WriteUnsignedInteger(descriptor.KdfParameters.Iterations);
        writer.WriteKey(5);
        writer.WriteUnsignedInteger(descriptor.KdfParameters.Parallelism);
        writer.WriteEndMap();
        writer.WriteKey(6);
        writer.WriteUnsignedInteger(descriptor.CreatedAt);
        writer.WriteKey(7);
        writer.WriteTextString(descriptor.CreatedBy);
        writer.WriteKey(8);
        writer.WriteBoolean(descriptor.UnstableFormat);
        writer.WriteKey(9);
        writer.WriteByteString(descriptor.SealingPublicKey.Span);
        writer.WriteEndMap();

        var body = writer.Encode();

        if (body.Length > FormatLimits.MaxDescriptorCborLength)
        {
            throw new ArgumentException(Strings.FormatRepositoryDescriptorCodec_DescriptorBodyBytesLimit(body.Length, FormatLimits.MaxDescriptorCborLength),
                nameof(descriptor));
        }

        var buffer = new byte[HeaderLength + body.Length + DigestLength];
        var span = buffer.AsSpan();

        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt16BigEndian(span[8..], descriptor.FormatVersion);
        BinaryPrimitives.WriteUInt16BigEndian(span[10..], 0); // reserved, MUST be zero on write (00 §9)
        BinaryPrimitives.WriteUInt32BigEndian(span[12..], (uint)body.Length);
        body.CopyTo(span[HeaderLength..]);
        SHA256.HashData(span[..(HeaderLength + body.Length)], span[(HeaderLength + body.Length)..]);

        return buffer;
    }

    /// <summary>
    /// Parses candidate descriptor bytes through the 01 §3 sequence: magic
    /// first, then framing, then digest, then body — each refusal a distinct
    /// finding.
    /// </summary>
    public static DescriptorParseResult Parse(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;

        if (span.Length < 8 || !span[..8].SequenceEqual(Magic))
        {
            return new DescriptorParseResult.NotARepository();
        }

        if (span.Length < HeaderLength + DigestLength)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_TooShort((HeaderLength + DigestLength).ToString(CultureInfo.InvariantCulture), span.Length.ToString(CultureInfo.InvariantCulture)));
        }

        // 00 §9: the reserved field is ignored on read — a reader MUST NOT
        // refuse an object because it is non-zero.
        var cborLength = BinaryPrimitives.ReadUInt32BigEndian(span[12..]);

        if (cborLength > FormatLimits.MaxDescriptorCborLength)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_BodyPastLimit(cborLength.ToString(CultureInfo.InvariantCulture)));
        }

        if (span.Length != HeaderLength + (int)cborLength + DigestLength)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_LengthDisagrees(span.Length.ToString(CultureInfo.InvariantCulture), (HeaderLength + cborLength + DigestLength).ToString(CultureInfo.InvariantCulture)));
        }

        Span<byte> digest = stackalloc byte[DigestLength];
        SHA256.HashData(span[..(HeaderLength + (int)cborLength)], digest);

        if (!digest.SequenceEqual(span[(HeaderLength + (int)cborLength)..]))
        {
            return new DescriptorParseResult.IntegrityFailure();
        }

        var framingVersion = BinaryPrimitives.ReadUInt16BigEndian(span[8..]);

        try
        {
            return ParseBody(data.Slice(HeaderLength, (int)cborLength), framingVersion);
        }
        catch (CborFormatException exception)
        {
            return new DescriptorParseResult.FormatViolation(exception.Message);
        }
    }

    private static DescriptorParseResult ParseBody(ReadOnlyMemory<byte> body, ushort framingVersion)
    {
        var reader = new CanonicalCborReader(body);
        var count = reader.ReadStartMap();

        if (count != 9)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_KeyCount(count.ToString(CultureInfo.InvariantCulture)));
        }

        RepositoryId repositoryId = default;
        ushort formatVersion = 0;
        List<ushort>? required = null;
        List<ushort>? optional = null;
        Argon2Parameters? kdf = null;
        byte[]? salt = null;
        ulong createdAt = 0;
        string? createdBy = null;
        var unstable = false;
        byte[]? sealingPublicKey = null;

        for (var i = 0; i < count; i++)
        {
            var key = reader.ReadKey();

            switch (key)
            {
                case 1:
                    repositoryId = RepositoryId.FromBytes(reader.ReadFixedByteString(RepositoryId.Size));
                    break;
                case 2:
                    formatVersion = reader.ReadUInt16();
                    break;
                case 3:
                    required = ReadFeatureArray(reader);
                    break;
                case 4:
                    optional = ReadFeatureArray(reader);
                    break;
                case 5:
                    (kdf, salt) = ReadKdfParameters(reader);
                    break;
                case 6:
                    createdAt = reader.ReadUnsignedInteger();
                    break;
                case 7:
                    createdBy = reader.ReadTextString(maxUtf8Length: 256);
                    break;
                case 8:
                    unstable = reader.ReadBoolean();
                    break;
                case 9:
                    sealingPublicKey = reader.ReadFixedByteString(32);
                    break;
                default:
                    return new DescriptorParseResult.FormatViolation(
                        Strings.FormatRepositoryDescriptorCodec_UnknownKey(key.ToString(CultureInfo.InvariantCulture)));
            }
        }

        reader.ReadEndMap();
        reader.AssertEndOfDocument();

        if (required is null || optional is null || kdf is null || salt is null || createdBy is null)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.RepositoryDescriptorCodec_MandatoryKeyOmitted);
        }

        if (formatVersion != framingVersion)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_VersionDisagrees(formatVersion.ToString(CultureInfo.InvariantCulture), framingVersion.ToString(CultureInfo.InvariantCulture)));
        }

        // Refused by name, never misread (ADR-0014): format 1 — a master key
        // wrapped under the passphrase at /keys/ — was withdrawn before any
        // freeze, and no reader of it remains. A repository stamped with it
        // is re-seeded from a live installation, not opened. A version above
        // the newest this build reads is refused the same way, naming the
        // range, before the feature check can name the feature: either
        // refusal is by name, and the version is the earlier fact.
        if (!FormatVersions.IsReadable(formatVersion))
        {
            var stamped = formatVersion.ToString(CultureInfo.InvariantCulture);
            var oldest = FormatVersions.SealedDataPlane.ToString(CultureInfo.InvariantCulture);
            var newest = FormatLimits.LatestFormatVersion.ToString(CultureInfo.InvariantCulture);
            return new DescriptorParseResult.FormatViolation(
                formatVersion < FormatVersions.SealedDataPlane
                    ? Strings.FormatRepositoryDescriptorCodec_FormatWithdrawn(stamped, oldest, newest)
                    : Strings.FormatRepositoryDescriptorCodec_FormatTooNew(stamped, oldest, newest));
        }

        // A descriptor without its sealing public key has lost its verifier;
        // the map count admits the key, and this makes it mandatory.
        if (sealingPublicKey is null)
        {
            return new DescriptorParseResult.FormatViolation(
                Strings.FormatRepositoryDescriptorCodec_SealingKeyMissing(formatVersion.ToString(CultureInfo.InvariantCulture)));
        }

        var unsupported = required.Where(feature => !Implemented.Contains(feature)).ToArray();
        if (unsupported.Length > 0)
        {
            return new DescriptorParseResult.UnsupportedRequiredFeatures(unsupported);
        }

        // The version and its features name one fact (01 §3.2): a descriptor
        // in which they disagree was not written by a conforming writer, and
        // reading it either way would be a guess.
        if (FeatureVersionDisagreement(formatVersion, required) is { } disagreement)
        {
            return new DescriptorParseResult.FormatViolation(disagreement);
        }

        return new DescriptorParseResult.Ok(new RepositoryDescriptor(
            repositoryId,
            formatVersion,
            required,
            optional,
            kdf,
            salt,
            createdAt,
            createdBy,
            unstable,
            sealingPublicKey));
    }

    /// <summary>
    /// Why the version and the features it implies disagree, or null when
    /// they agree (01 §3.2): format 3 and later list relocatable-records,
    /// format 4 and later list index-generations, format 5 and later list
    /// delta-checkpoints, format 6 and later list file-flags-and-link-forms,
    /// format 7 and later list stand-in-failures, format 8 and later list
    /// reference-runs, format 9 and later list unstated-record-lengths,
    /// format 10 and later list padded-records, format 11 and later list
    /// account-names, format 12 and later list blob-sealing-agreements, and
    /// an earlier format lists none of the ten.
    /// </summary>
    private static string? FeatureVersionDisagreement(ushort formatVersion, IReadOnlyList<ushort> required) =>
        FeatureDisagreement(
            formatVersion, required, FeatureRelocatableRecords, "relocatable-records",
            FormatVersions.HasRelocatableRecords(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureIndexGenerations, "index-generations",
            FormatVersions.HasIndexGenerations(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureDeltaCheckpoints, "delta-checkpoints",
            FormatVersions.HasDeltaCheckpoints(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureFileFlagsAndLinkForms, "file-flags-and-link-forms",
            FormatVersions.HasFileFlagsAndLinkForms(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureStandInFailures, "stand-in-failures",
            FormatVersions.HasStandInFailures(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureReferenceRuns, "reference-runs",
            FormatVersions.HasReferenceRuns(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureUnstatedRecordLengths, "unstated-record-lengths",
            FormatVersions.HasUnstatedRecordLengths(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeaturePaddedRecords, "padded-records",
            FormatVersions.HasPaddedRecords(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureAccountNames, "account-names",
            FormatVersions.HasAccountNames(formatVersion))
        ?? FeatureDisagreement(
            formatVersion, required, FeatureBlobSealingAgreements, "blob-sealing-agreements",
            FormatVersions.HasBlobSealingAgreements(formatVersion));

    private static string? FeatureDisagreement(
        ushort formatVersion, IReadOnlyList<ushort> required, ushort feature, string name, bool implied)
    {
        if (required.Contains(feature) == implied)
        {
            return null;
        }

        var stamped = formatVersion.ToString(CultureInfo.InvariantCulture);
        var listed = feature.ToString("x4", CultureInfo.InvariantCulture);
        return implied
            ? Strings.FormatRepositoryDescriptorCodec_FeatureMissing(stamped, listed, name)
            : Strings.FormatRepositoryDescriptorCodec_FeatureUnexpected(stamped, listed, name);
    }

    private static List<ushort> ReadFeatureArray(CanonicalCborReader reader)
    {
        var count = reader.ReadStartArray(maxCount: 256);
        var features = new List<ushort>(count);

        for (var i = 0; i < count; i++)
        {
            features.Add(reader.ReadUInt16());
        }

        reader.ReadEndArray();
        return features;
    }

    private static (Argon2Parameters Kdf, byte[] Salt) ReadKdfParameters(CanonicalCborReader reader)
    {
        var count = reader.ReadStartMap();

        if (count != 5)
        {
            throw new CborFormatException(Strings.FormatRepositoryDescriptorCodec_KdfParametersCarriesKeysSpecification(count));
        }

        uint memory = 0;
        uint iterations = 0;
        byte parallelism = 0;
        byte[]? salt = null;

        for (var i = 0; i < count; i++)
        {
            switch (reader.ReadKey())
            {
                case 1:
                    var profile = reader.ReadUInt16();
                    if (profile != KdfProfileArgon2id)
                    {
                        throw new CborFormatException(Strings.FormatRepositoryDescriptorCodec_KdfProfileXNotArgon(profile));
                    }

                    break;
                case 2:
                    salt = reader.ReadFixedByteString(16);
                    break;
                case 3:
                    memory = reader.ReadUInt32();
                    break;
                case 4:
                    iterations = reader.ReadUInt32();
                    break;
                case 5:
                    parallelism = reader.ReadByte();
                    break;
                default:
                    throw new CborFormatException(Strings.RepositoryDescriptorCodec_KdfParametersCarriesUnknownKey);
            }
        }

        reader.ReadEndMap();

        if (salt is null)
        {
            throw new CborFormatException(Strings.RepositoryDescriptorCodec_KdfParametersOmitsSalt);
        }

        return (new Argon2Parameters { MemoryKiB = memory, Iterations = iterations, Parallelism = parallelism }, salt);
    }
}
