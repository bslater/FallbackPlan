using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// A restore grant's capability to open sealed content keys, in the two
/// shapes the formats define: one key per blob carried in a format-2 data
/// envelope ([ADR-0042](../../docs/adr/0042-write-only-repositories.md) §2),
/// and one key per record carried in a format-3 data record's prefix
/// (specification 05 §2.2). A reader is handed this rather than a delegate
/// because the two questions share one scalar and one repository identity,
/// and because which one a blob asks is decided by its envelope and not by
/// the caller that opened it.
/// </summary>
/// <remarks>
/// The derived scalar is copied here and zeroed on <see cref="Dispose"/>;
/// the authority it came from stays the caller's to dispose. A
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

    private readonly byte[] _sealingPrivateKey;
    private readonly RepositoryId _repositoryId;
    private readonly int _keysAheadCapacity;

    // Keys opened before their reads, each with the share it came from,
    // which is the only share it answers. Reads may come from more than one
    // thread, so the holding is behind a lock; the opening is not.
    private readonly Lock _ahead = new();
    private readonly Dictionary<ObjectId, (byte[] Share, byte[] Key)> _heldAhead = [];
    private Queue<ObjectId> _heldOrder = new();

    /// <summary>Creates an opener over a copy of the grant's derived scalar.</summary>
    /// <param name="sealingPrivateKey">The X25519 scalar the passphrase derives.</param>
    /// <param name="repositoryId">The repository the shares are pinned to.</param>
    /// <param name="keysAheadCapacity">How many record keys opened ahead are held at once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keysAheadCapacity"/> is below one.</exception>
    public SealedContentKeyOpener(
        ReadOnlySpan<byte> sealingPrivateKey, RepositoryId repositoryId, int keysAheadCapacity = DefaultKeysAheadCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keysAheadCapacity, 1);
        _sealingPrivateKey = sealingPrivateKey.ToArray();
        _repositoryId = repositoryId;
        _keysAheadCapacity = keysAheadCapacity;
    }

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

    /// <summary>Opens a format-2 data blob's per-blob content key from its envelope.</summary>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public byte[] OpenBlobKey(BlobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return SealedContentKey.Open(_sealingPrivateKey, envelope.SealedContentKey, _repositoryId, envelope.BlobId);
    }

    /// <summary>Opens one format-3 data record's content key from the share its prefix carries.</summary>
    /// <param name="share">The record's 80-byte sealed key.</param>
    /// <param name="objectId">The record's object identifier — the share's associated data.</param>
    /// <exception cref="SealedContentException">
    /// The share does not open. That is this <em>record's</em> damage and
    /// never the blob's: a share transplanted onto another object refuses
    /// here while every other record in the blob still reads.
    /// </exception>
    public byte[] OpenRecordKey(ReadOnlySpan<byte> share, ObjectId objectId)
    {
        lock (_ahead)
        {
            if (_heldAhead.Remove(objectId, out var held))
            {
                // Taken, whichever share asks: a key is held for one read.
                // Another share for the object is a different seal, and is
                // opened here as it always was.
                if (share.SequenceEqual(held.Share))
                {
                    KeysAnsweredAhead++;
                    return held.Key;
                }

                CryptographicOperations.ZeroMemory(held.Key);
            }
        }

        return SealedRecordKey.Open(_sealingPrivateKey, share, _repositoryId, objectId);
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
    /// zeroed, and their reads open them.
    /// </remarks>
    /// <param name="records">Each record's 80-byte share and its object identifier.</param>
    public void OpenRecordKeysAhead(IReadOnlyList<(ReadOnlyMemory<byte> Share, ObjectId ObjectId)> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        List<(byte[] Share, ObjectId ObjectId)> wanted;
        lock (_ahead)
        {
            wanted = [];
            foreach (var (share, objectId) in records)
            {
                if (!_heldAhead.ContainsKey(objectId) && share.Length == SealedRecordKey.SealedLength)
                {
                    wanted.Add((share.ToArray(), objectId));
                }
            }
        }

        if (wanted.Count == 0)
        {
            return;
        }

        var opened = new byte[]?[wanted.Count];
        Parallel.For(0, wanted.Count, index =>
        {
            try
            {
                opened[index] = SealedRecordKey.Open(_sealingPrivateKey, wanted[index].Share, _repositoryId, wanted[index].ObjectId);
            }
            catch (Exception refusal) when (refusal is SealedContentException or ArgumentException)
            {
                // The read opens it and says why.
            }
        });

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

                _heldAhead[wanted[index].ObjectId] = (wanted[index].Share, key);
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

    /// <inheritdoc />
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_sealingPrivateKey);
        lock (_ahead)
        {
            foreach (var (_, key) in _heldAhead.Values)
            {
                CryptographicOperations.ZeroMemory(key);
            }

            _heldAhead.Clear();
            _heldOrder.Clear();
        }
    }
}
