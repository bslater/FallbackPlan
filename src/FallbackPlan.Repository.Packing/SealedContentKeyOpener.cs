using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// A restore grant's capability to open sealed content keys, in the two
/// shapes the formats define: one key per blob carried in a format-2 data
/// envelope ([ADR-0042](../../docs/adr/0042-write-only-repositories.md) §2),
/// and one key per record carried in a format-3 data record's prefix
/// (specification 05 §2.2), sealed under an agreement of its own or, from
/// a container stamped 12, under its blob's agreement with its object in
/// the derivation. A reader is handed this rather than a delegate
/// because the two questions share one scalar and one repository identity,
/// and because which one a blob asks is decided by its envelope and not by
/// the caller that opened it.
/// </summary>
/// <remarks>
/// The derived scalar is copied into the opener's <see cref="KeptAgreements"/>
/// and zeroed on <see cref="Dispose"/>, with every agreement they keep; the
/// authority it came from stays the caller's to dispose. A
/// <see cref="BlobReader"/> keeps the reference and never disposes it — the
/// component that built the opener outlives its readers and owns the
/// lifetime.
/// </remarks>
public sealed class SealedContentKeyOpener : IDisposable
{
    /// <summary>
    /// How many record keys opened ahead are held for their reads by
    /// default: a restore's read ahead at its budget over small records,
    /// with room to spare (ADR-0228). Each is 32 bytes and its 80-byte share.
    /// </summary>
    public const int DefaultKeysAheadCapacity = 8_192;

    private readonly KeptAgreements _agreements;
    private readonly RepositoryId _repositoryId;
    private readonly int _keysAheadCapacity;

    // Keys opened before their reads, each with the share it came from and
    // whether a blob's agreement sealed it: it answers only that share, read
    // in a container whose stamp names that construction. Reads may come
    // from more than one thread, so the holding is behind a lock; the
    // opening is not.
    private readonly Lock _ahead = new();
    private readonly Dictionary<ObjectId, Held> _heldAhead = [];
    private Queue<ObjectId> _heldOrder = new();

    /// <summary>Creates an opener over a copy of the grant's derived scalar.</summary>
    /// <param name="sealingPrivateKey">The X25519 scalar the passphrase derives.</param>
    /// <param name="repositoryId">The repository the shares are pinned to.</param>
    /// <param name="keysAheadCapacity">How many record keys opened ahead are held at once.</param>
    /// <param name="agreementsKeptCapacity">How many format-12 agreements are kept at once.</param>
    /// <exception cref="ArgumentOutOfRangeException">A capacity is below one.</exception>
    public SealedContentKeyOpener(
        ReadOnlySpan<byte> sealingPrivateKey,
        RepositoryId repositoryId,
        int keysAheadCapacity = DefaultKeysAheadCapacity,
        int agreementsKeptCapacity = KeptAgreements.DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keysAheadCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(agreementsKeptCapacity, 1);
        _agreements = new KeptAgreements(sealingPrivateKey, agreementsKeptCapacity);
        _repositoryId = repositoryId;
        _keysAheadCapacity = keysAheadCapacity;
    }

    /// <summary>
    /// How many X25519 key agreements this opener has made: one for every
    /// share sealed under an agreement of its own, and one for each
    /// format-12 ephemeral key whose agreement was not kept when a share
    /// carrying it was opened (ADR-0235 Amendment 4).
    /// </summary>
    public long AgreementsMade => _agreements.AgreementsMade;

    /// <summary>How many format-12 ephemeral keys' agreements are kept now.</summary>
    public int AgreementsKept => _agreements.Count;

    /// <summary>The agreements this opener makes and keeps, for a test to look into.</summary>
    internal KeptAgreements Agreements => _agreements;

    /// <summary>How many record keys have been opened ahead.</summary>
    public long KeysOpenedAhead { get; private set; }

    /// <summary>How many reads took a key opened ahead.</summary>
    public long KeysAnsweredAhead { get; private set; }

    /// <summary>How many keys opened ahead are held now.</summary>
    public int KeysHeldAhead
    {
        get
        {
            lock (_ahead)
            {
                return _heldAhead.Count;
            }
        }
    }

    /// <summary>
    /// Whether a key opened ahead is held for <paramref name="objectId"/>,
    /// whatever share it came from. A read ahead asks before it finds the
    /// record's share, since a key held for the object is not opened again
    /// (ADR-0228 §2). Asking gives and takes no key: the one held is still
    /// given only to a read of the share it came from.
    /// </summary>
    public bool HoldsKeyAhead(ObjectId objectId)
    {
        lock (_ahead)
        {
            return _heldAhead.ContainsKey(objectId);
        }
    }

    /// <summary>Opens a format-2 data blob's per-blob content key from its envelope.</summary>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public byte[] OpenBlobKey(BlobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return SealedContentKey.Open(_agreements, envelope.SealedContentKey, _repositoryId, envelope.BlobId);
    }

    /// <summary>
    /// Opens one format-3 data record's content key from the share its
    /// prefix carries, by the construction its container's stamp names.
    /// </summary>
    /// <param name="share">The record's 80-byte sealed key.</param>
    /// <param name="objectId">The record's object identifier — the share's associated data.</param>
    /// <param name="containerVersion">The stamp of the container the record was read in.</param>
    /// <exception cref="SealedContentException">
    /// The share does not open. That is this <em>record's</em> damage and
    /// never the blob's: a share transplanted onto another object refuses
    /// here while every other record in the blob still reads.
    /// </exception>
    public byte[] OpenRecordKey(ReadOnlySpan<byte> share, ObjectId objectId, ushort containerVersion)
    {
        var underBlobAgreement = FormatVersions.HasBlobSealingAgreements(containerVersion);
        if (TakeHeld(share, objectId, underBlobAgreement) is { } held)
        {
            return held.Key;
        }

        return SealedRecordKey.Open(_agreements, share, _repositoryId, objectId, containerVersion);
    }

    /// <summary>
    /// Opens one format-3 data record's content key where all that is known
    /// of its container is that its header states no length: stamp 9 or 12.
    /// The share says which, by the construction that opens it, and
    /// <paramref name="containerVersion"/> answers it for the record's own
    /// associated data to check (ADR-0235).
    /// </summary>
    /// <exception cref="SealedContentException">The share opens by neither construction.</exception>
    public byte[] OpenRecordKeyOfStampNineOrLater(
        ReadOnlySpan<byte> share, ObjectId objectId, out ushort containerVersion)
    {
        if (TakeHeld(share, objectId, underBlobAgreement: null) is { } held)
        {
            containerVersion = StampOpenedBy(held.UnderBlobAgreement);
            return held.Key;
        }

        var key = SealedRecordKey.OpenUnderEitherDerivation(
            _agreements, share, _repositoryId, objectId, out var underBlobAgreement);
        containerVersion = StampOpenedBy(underBlobAgreement);
        return key;
    }

    private static ushort StampOpenedBy(bool underBlobAgreement) =>
        underBlobAgreement ? FormatVersions.BlobSealingAgreements : FormatVersions.UnstatedRecordLengths;

    /// <summary>
    /// The key held ahead for this very share, taken, or null. A held key is
    /// for one read: taken whichever share asks, and given only to the share
    /// it came from and to a read whose stamp, where one says, names the
    /// construction that opened it. Another is a different seal, opened at
    /// its read as it always was.
    /// </summary>
    private Held? TakeHeld(ReadOnlySpan<byte> share, ObjectId objectId, bool? underBlobAgreement)
    {
        lock (_ahead)
        {
            if (!_heldAhead.Remove(objectId, out var held))
            {
                return null;
            }

            if (share.SequenceEqual(held.Share)
                && (underBlobAgreement is not { } wanted || wanted == held.UnderBlobAgreement))
            {
                KeysAnsweredAhead++;
                return held;
            }

            CryptographicOperations.ZeroMemory(held.Key);
            return null;
        }
    }

    /// <summary>
    /// Opens the keys of format-3 data records about to be read, together
    /// and across the processor, and holds each for the read that asks with
    /// the same share (ADR-0228).
    /// </summary>
    /// <remarks>
    /// Nothing here can change what a read says. A share that does not open
    /// is not held, and its read opens it and refuses it as before; a key is
    /// given only to a read of the share it came from. A key already held is
    /// not opened again. Past the opener's capacity the oldest are let go,
    /// zeroed, and their reads open them. Of the shares that carry one
    /// ephemeral key, as a format-12 blob's do, one is opened before the
    /// rest, so that the rest find its agreement kept rather than each
    /// making it at once.
    /// </remarks>
    /// <param name="records">
    /// Each record's 80-byte share and its object identifier, of containers
    /// whose stamps are not known: each is opened by either construction,
    /// from one agreement.
    /// </param>
    public void OpenRecordKeysAhead(IReadOnlyList<(ReadOnlyMemory<byte> Share, ObjectId ObjectId)> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        OpenRecordKeysAhead(
            [.. records.Select(record => (record.Share, record.ObjectId, (ushort?)null))]);
    }

    /// <summary>
    /// The same, for records whose containers' stamps are known where they
    /// are: such a share is opened by the construction its stamp names, and
    /// one whose stamp is null by either.
    /// </summary>
    /// <param name="records">Each record's share, its object identifier, and its container's stamp or null.</param>
    public void OpenRecordKeysAhead(
        IReadOnlyList<(ReadOnlyMemory<byte> Share, ObjectId ObjectId, ushort? ContainerVersion)> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        List<(byte[] Share, ObjectId ObjectId, ushort? ContainerVersion)> wanted;
        lock (_ahead)
        {
            wanted = [];
            foreach (var (share, objectId, containerVersion) in records)
            {
                if (!_heldAhead.ContainsKey(objectId) && share.Length == SealedRecordKey.SealedLength)
                {
                    wanted.Add((share.ToArray(), objectId, containerVersion));
                }
            }
        }

        if (wanted.Count == 0)
        {
            return;
        }

        var opened = new (byte[] Key, bool UnderBlobAgreement)?[wanted.Count];
        var first = new List<int>(wanted.Count);
        var rest = new List<int>();
        var ephemeralKeys = new HashSet<(UInt128, UInt128)>();
        for (var index = 0; index < wanted.Count; index++)
        {
            (ephemeralKeys.Add(EphemeralKeyOf(wanted[index].Share)) ? first : rest).Add(index);
        }

        foreach (var indices in new[] { first, rest })
        {
            Parallel.For(0, indices.Count, at =>
            {
                var index = indices[at];
                var (share, objectId, containerVersion) = wanted[index];
                try
                {
                    if (containerVersion is { } stamp)
                    {
                        opened[index] = (
                            SealedRecordKey.Open(_agreements, share, _repositoryId, objectId, stamp),
                            FormatVersions.HasBlobSealingAgreements(stamp));
                    }
                    else
                    {
                        var key = SealedRecordKey.OpenUnderEitherDerivation(
                            _agreements, share, _repositoryId, objectId, out var underBlobAgreement);
                        opened[index] = (key, underBlobAgreement);
                    }
                }
                catch (Exception refusal) when (refusal is SealedContentException or ArgumentException)
                {
                    // The read opens it and says why.
                }
            });
        }

        lock (_ahead)
        {
            for (var index = 0; index < wanted.Count; index++)
            {
                if (opened[index] is not { } key)
                {
                    continue;
                }

                KeysOpenedAhead++;
                if (_heldAhead.TryGetValue(wanted[index].ObjectId, out var earlier))
                {
                    CryptographicOperations.ZeroMemory(earlier.Key);
                }
                else
                {
                    _heldOrder.Enqueue(wanted[index].ObjectId);
                }

                _heldAhead[wanted[index].ObjectId] = new Held(wanted[index].Share, key.Key, key.UnderBlobAgreement);
            }

            while (_heldAhead.Count > _keysAheadCapacity && _heldOrder.TryDequeue(out var oldest))
            {
                if (_heldAhead.Remove(oldest, out var letGo))
                {
                    CryptographicOperations.ZeroMemory(letGo.Key);
                }
            }

            // A key its read took leaves its place in the order behind; the
            // order is rebuilt before those outnumber what is held.
            if (_heldOrder.Count > 2 * Math.Max(_heldAhead.Count, _keysAheadCapacity / 2))
            {
                _heldOrder = new Queue<ObjectId>(_heldOrder.Where(_heldAhead.ContainsKey));
            }
        }
    }

    private static (UInt128, UInt128) EphemeralKeyOf(byte[] share) => (
        BinaryPrimitives.ReadUInt128LittleEndian(share),
        BinaryPrimitives.ReadUInt128LittleEndian(share.AsSpan(16)));

    /// <inheritdoc />
    public void Dispose()
    {
        _agreements.Dispose();
        lock (_ahead)
        {
            foreach (var held in _heldAhead.Values)
            {
                CryptographicOperations.ZeroMemory(held.Key);
            }

            _heldAhead.Clear();
            _heldOrder.Clear();
        }
    }

    private sealed record Held(byte[] Share, byte[] Key, bool UnderBlobAgreement);
}
