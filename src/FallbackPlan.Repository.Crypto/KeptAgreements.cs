using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// The X25519 key agreements a reader holding the repository's sealing
/// private key makes to open sealed shares, keeping the secret of each
/// format-12 share's ephemeral public key for the other shares that carry it
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)
/// Amendment 4). A format-12 writer seals a data blob's records under one
/// agreement, so their shares carry one ephemeral key and give one secret,
/// and a reader that keeps it opens the blob's records with one agreement
/// where each would make its own. Only the agreement is reused: each
/// record's wrapping key is still derived with its object, and its share
/// still checked under its own associated data.
/// </summary>
/// <remarks>
/// <para>
/// A kept secret opens nothing its reader cannot: it is a function of the
/// sealing private key, which the reader holds for its whole life, and of a
/// public key. What keeping changes is how long a derived secret lives, and
/// that is bounded. At most a stated number are kept, the least recently
/// used let go first, and each is zeroed when it is let go and when this is
/// disposed.
/// </para>
/// <para>
/// A share sealed under an agreement of its own, as formats 3 to 11 seal a
/// record's key and format 2 a blob's, carries an ephemeral key no other
/// share does, so its secret is not kept. Nor is the secret of a share that
/// does not open.
/// </para>
/// <para>
/// Shares are opened from many threads at once. The secrets are kept behind
/// a lock, and one is copied out under it for the derivation, so a secret
/// let go meanwhile is never read half zeroed. Two threads that miss one
/// secret together both make the agreement, and the second keeps nothing
/// more.
/// </para>
/// </remarks>
public sealed class KeptAgreements : IDisposable
{
    /// <summary>
    /// How many secrets are kept at once by default. A restore's read ahead
    /// holds two batches of at most 32 MiB of records each, so 64 blobs are
    /// every blob those span until the blobs average under a mebibyte of what
    /// is read from them. Past it a reader makes at worst an agreement a
    /// record, never more. Each is 32 bytes.
    /// </summary>
    public const int DefaultCapacity = 64;

    private readonly byte[] _sealingPrivateKey;
    private readonly int _capacity;

    // The secrets kept, by ephemeral key, and in the order of their last
    // use, least recent first. The sealing public key comes with the first
    // agreement made, and is the derivations' salt for every one after.
    private readonly Lock _gate = new();
    private readonly Dictionary<EphemeralKey, LinkedListNode<Kept>> _kept = [];
    private readonly LinkedList<Kept> _byUse = new();
    private byte[]? _recipientPublicKey;
    private bool _disposed;
    private long _agreementsMade;

    /// <summary>Creates the agreements of a reader over a copy of its sealing private key.</summary>
    /// <param name="sealingPrivateKey">The X25519 scalar the grant derives.</param>
    /// <param name="capacity">How many secrets are kept at once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below one.</exception>
    public KeptAgreements(ReadOnlySpan<byte> sealingPrivateKey, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _sealingPrivateKey = sealingPrivateKey.ToArray();
        _capacity = capacity;
    }

    /// <summary>How many X25519 agreements have been made to open shares.</summary>
    public long AgreementsMade => Interlocked.Read(ref _agreementsMade);

    /// <summary>How many secrets are kept now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _kept.Count;
            }
        }
    }

    /// <summary>
    /// Opens a share sealed under an agreement of its own: a format-2 data
    /// blob's content key or a record's key of formats 3 to 11. One agreement,
    /// kept by nothing.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public byte[] Open(ReadOnlySpan<byte> sealedBytes, ReadOnlySpan<byte> associatedData)
    {
        ContentSealing.ThrowIfUnopenable(_sealingPrivateKey, sealedBytes);
        Interlocked.Increment(ref _agreementsMade);
        return ContentSealing.Open(_sealingPrivateKey, sealedBytes, associatedData);
    }

    /// <summary>
    /// Opens one record's share sealed under its blob's agreement (format
    /// 12), as <see cref="ContentSealing.OpenUnderBlobAgreement"/> does, under
    /// the secret kept for its ephemeral key or, with none kept, an agreement
    /// that is kept once the share opens.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public byte[] OpenUnderBlobAgreement(ReadOnlySpan<byte> sealedBytes, ObjectId objectId, ReadOnlySpan<byte> associatedData) =>
        OpenRecordShare(sealedBytes, objectId, associatedData, perRecordToo: false, out _);

    /// <summary>
    /// Opens one record's share whose construction its caller does not know,
    /// as <see cref="ContentSealing.OpenUnderEitherDerivation"/> does: by
    /// format 12's derivation and then formats 3 to 11's, from one secret.
    /// The secret is kept only where format 12's opened it.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share opens by neither.</exception>
    public byte[] OpenUnderEitherDerivation(
        ReadOnlySpan<byte> sealedBytes, ObjectId objectId, ReadOnlySpan<byte> associatedData, out bool underBlobAgreement) =>
        OpenRecordShare(sealedBytes, objectId, associatedData, perRecordToo: true, out underBlobAgreement);

    /// <summary>The secrets kept now, as the arrays that hold them: for a test to see them zeroed when they go.</summary>
    internal byte[][] KeptSecrets()
    {
        lock (_gate)
        {
            return [.. _byUse.Select(kept => kept.Secret)];
        }
    }

    private byte[] OpenRecordShare(
        ReadOnlySpan<byte> sealedBytes,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData,
        bool perRecordToo,
        out bool underBlobAgreement)
    {
        ContentSealing.ThrowIfUnopenable(_sealingPrivateKey, sealedBytes);
        var ephemeralPublic = sealedBytes[..ContentSealing.KeyLength];
        var ephemeralKey = EphemeralKey.Of(ephemeralPublic);
        Span<byte> shared = stackalloc byte[ContentSealing.KeyLength];
        try
        {
            var recipientPublic = CopyKept(ephemeralKey, shared);
            var wasKept = recipientPublic is not null;
            if (recipientPublic is null)
            {
                Interlocked.Increment(ref _agreementsMade);
                recipientPublic = ContentSealing.Agree(_sealingPrivateKey, ephemeralPublic, shared);
            }

            var contentKey = ContentSealing.OpenRecordShareUnder(
                shared, recipientPublic, sealedBytes, objectId, associatedData, perRecordToo, out underBlobAgreement);
            if (!wasKept && underBlobAgreement)
            {
                Keep(ephemeralKey, shared, recipientPublic);
            }

            return contentKey;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    /// <summary>
    /// Copies the secret kept for <paramref name="ephemeralKey"/> into
    /// <paramref name="shared"/> and returns the sealing public key, or
    /// returns null where none is kept.
    /// </summary>
    private byte[]? CopyKept(EphemeralKey ephemeralKey, Span<byte> shared)
    {
        lock (_gate)
        {
            if (!_kept.TryGetValue(ephemeralKey, out var node))
            {
                return null;
            }

            _byUse.Remove(node);
            _byUse.AddLast(node);
            node.Value.Secret.CopyTo(shared);
            return _recipientPublicKey;
        }
    }

    private void Keep(EphemeralKey ephemeralKey, ReadOnlySpan<byte> shared, byte[] recipientPublic)
    {
        lock (_gate)
        {
            if (_disposed || _kept.ContainsKey(ephemeralKey))
            {
                return;
            }

            _recipientPublicKey ??= recipientPublic;
            _kept[ephemeralKey] = _byUse.AddLast(new Kept(ephemeralKey, shared.ToArray()));
            while (_kept.Count > _capacity && _byUse.First is { } leastRecent)
            {
                _byUse.RemoveFirst();
                _kept.Remove(leastRecent.Value.EphemeralKey);
                CryptographicOperations.ZeroMemory(leastRecent.Value.Secret);
            }
        }
    }

    /// <summary>Zeroes the sealing private key and every secret kept; nothing is kept after.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CryptographicOperations.ZeroMemory(_sealingPrivateKey);
            foreach (var kept in _byUse)
            {
                CryptographicOperations.ZeroMemory(kept.Secret);
            }

            _kept.Clear();
            _byUse.Clear();
        }
    }

    private sealed record Kept(EphemeralKey EphemeralKey, byte[] Secret);

    /// <summary>A share's 32-byte ephemeral public key, compared by every byte.</summary>
    private readonly record struct EphemeralKey(UInt128 Low, UInt128 High)
    {
        public static EphemeralKey Of(ReadOnlySpan<byte> ephemeralPublic) => new(
            BinaryPrimitives.ReadUInt128LittleEndian(ephemeralPublic),
            BinaryPrimitives.ReadUInt128LittleEndian(ephemeralPublic[16..]));
    }
}
