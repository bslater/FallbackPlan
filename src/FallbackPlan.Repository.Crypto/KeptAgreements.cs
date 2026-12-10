using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// The X25519 key agreements a reader holding the repository's sealing
/// private key makes to open sealed shares, keeping what each format-12
/// share's ephemeral public key agrees for the other shares that carry it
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
/// What is kept is not the secret but HKDF-SHA256's extract over it, with
/// both public keys as salt (Amendment 6): a record's wrapping key is that
/// extract expanded with its object, and the extract takes nothing of a
/// record, so it is made once an agreement and the secret is let go as soon
/// as it is made. Both derivations a share may be read by expand the same
/// extract.
/// </para>
/// <para>
/// A kept extract opens nothing its reader cannot: it is a function of the
/// sealing private key, which the reader holds for its whole life, and of a
/// public key. What keeping changes is how long a derived secret lives, and
/// that is bounded. At most a stated number are kept, the least recently
/// used let go first, and each is zeroed when it is let go and when this is
/// disposed.
/// </para>
/// <para>
/// A share sealed under an agreement of its own, as formats 3 to 11 seal a
/// record's key and format 2 a blob's, carries an ephemeral key no other
/// share does, so nothing of its agreement is kept. Nor is anything of a
/// share that does not open.
/// </para>
/// <para>
/// Shares are opened from many threads at once. The extracts are kept behind
/// a lock, and one is copied out under it for the derivation, so an extract
/// let go meanwhile is never read half zeroed. Two threads that miss one
/// together both make the agreement, and the second keeps nothing more.
/// </para>
/// </remarks>
public sealed class KeptAgreements : IDisposable
{
    /// <summary>
    /// How many extracts are kept at once by default. A restore's read ahead
    /// holds two batches of at most 32 MiB of records each, so 64 blobs are
    /// every blob those span until the blobs average under a mebibyte of what
    /// is read from them. Past it a reader makes at worst an agreement a
    /// record, never more. Each is 32 bytes.
    /// </summary>
    public const int DefaultCapacity = 64;

    private readonly byte[] _sealingPrivateKey;
    private readonly int _capacity;

    // The extracts kept, by ephemeral key, and in the order of their last
    // use, least recent first.
    private readonly Lock _gate = new();
    private readonly Dictionary<EphemeralKey, LinkedListNode<Kept>> _kept = [];
    private readonly LinkedList<Kept> _byUse = new();
    private bool _disposed;
    private long _agreementsMade;
    private long _extractsMade;

    /// <summary>Creates the agreements of a reader over a copy of its sealing private key.</summary>
    /// <param name="sealingPrivateKey">The X25519 scalar the grant derives.</param>
    /// <param name="capacity">How many extracts are kept at once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below one.</exception>
    public KeptAgreements(ReadOnlySpan<byte> sealingPrivateKey, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _sealingPrivateKey = sealingPrivateKey.ToArray();
        _capacity = capacity;
    }

    /// <summary>How many X25519 agreements have been made to open shares.</summary>
    public long AgreementsMade => Interlocked.Read(ref _agreementsMade);

    /// <summary>
    /// How many HKDF extracts have been made to open record shares by their
    /// object: one for each agreement made to open them, none for a share
    /// opened under an extract kept.
    /// </summary>
    public long ExtractsMade => Interlocked.Read(ref _extractsMade);

    /// <summary>How many extracts are kept now.</summary>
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
    /// the extract kept for its ephemeral key or, with none kept, an
    /// agreement whose extract is kept once the share opens.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public byte[] OpenUnderBlobAgreement(ReadOnlySpan<byte> sealedBytes, ObjectId objectId, ReadOnlySpan<byte> associatedData) =>
        OpenRecordShare(sealedBytes, objectId, associatedData, perRecordToo: false, out _);

    /// <summary>
    /// Opens one record's share whose construction its caller does not know,
    /// as <see cref="ContentSealing.OpenUnderEitherDerivation"/> does: by
    /// format 12's derivation and then formats 3 to 11's, from one extract.
    /// The extract is kept only where format 12's opened it.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share opens by neither.</exception>
    public byte[] OpenUnderEitherDerivation(
        ReadOnlySpan<byte> sealedBytes, ObjectId objectId, ReadOnlySpan<byte> associatedData, out bool underBlobAgreement) =>
        OpenRecordShare(sealedBytes, objectId, associatedData, perRecordToo: true, out underBlobAgreement);

    /// <summary>The extracts kept now, as the arrays that hold them: for a test to see what is kept, and see it zeroed when it goes.</summary>
    internal byte[][] KeptSecrets()
    {
        lock (_gate)
        {
            return [.. _byUse.Select(kept => kept.Extract)];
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
        Span<byte> extract = stackalloc byte[ContentSealing.KeyLength];
        try
        {
            var wasKept = CopyKept(ephemeralKey, extract);
            if (!wasKept)
            {
                Interlocked.Increment(ref _agreementsMade);
                AgreeAndExtract(ephemeralPublic, extract);
            }

            var contentKey = ContentSealing.OpenRecordShareUnder(
                extract, sealedBytes, objectId, associatedData, perRecordToo, out underBlobAgreement);
            if (!wasKept && underBlobAgreement)
            {
                Keep(ephemeralKey, extract);
            }

            return contentKey;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(extract);
        }
    }

    /// <summary>
    /// The agreement <paramref name="ephemeralPublic"/> makes with the
    /// sealing private key, and its extract into <paramref name="extract"/>;
    /// the secret goes as soon as the extract is made.
    /// </summary>
    private void AgreeAndExtract(ReadOnlySpan<byte> ephemeralPublic, Span<byte> extract)
    {
        Span<byte> shared = stackalloc byte[ContentSealing.KeyLength];
        try
        {
            var recipientPublic = ContentSealing.Agree(_sealingPrivateKey, ephemeralPublic, shared);
            ContentSealing.ExtractAgreementKey(shared, ephemeralPublic, recipientPublic, extract);
            Interlocked.Increment(ref _extractsMade);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    /// <summary>
    /// Copies the extract kept for <paramref name="ephemeralKey"/> into
    /// <paramref name="extract"/>, or says none is kept.
    /// </summary>
    private bool CopyKept(EphemeralKey ephemeralKey, Span<byte> extract)
    {
        lock (_gate)
        {
            if (!_kept.TryGetValue(ephemeralKey, out var node))
            {
                return false;
            }

            _byUse.Remove(node);
            _byUse.AddLast(node);
            node.Value.Extract.CopyTo(extract);
            return true;
        }
    }

    private void Keep(EphemeralKey ephemeralKey, ReadOnlySpan<byte> extract)
    {
        lock (_gate)
        {
            if (_disposed || _kept.ContainsKey(ephemeralKey))
            {
                return;
            }

            _kept[ephemeralKey] = _byUse.AddLast(new Kept(ephemeralKey, extract.ToArray()));
            while (_kept.Count > _capacity && _byUse.First is { } leastRecent)
            {
                _byUse.RemoveFirst();
                _kept.Remove(leastRecent.Value.EphemeralKey);
                CryptographicOperations.ZeroMemory(leastRecent.Value.Extract);
            }
        }
    }

    /// <summary>Zeroes the sealing private key and every extract kept; nothing is kept after.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CryptographicOperations.ZeroMemory(_sealingPrivateKey);
            foreach (var kept in _byUse)
            {
                CryptographicOperations.ZeroMemory(kept.Extract);
            }

            _kept.Clear();
            _byUse.Clear();
        }
    }

    private sealed record Kept(EphemeralKey EphemeralKey, byte[] Extract);

    /// <summary>A share's 32-byte ephemeral public key, compared by every byte.</summary>
    private readonly record struct EphemeralKey(UInt128 Low, UInt128 High)
    {
        public static EphemeralKey Of(ReadOnlySpan<byte> ephemeralPublic) => new(
            BinaryPrimitives.ReadUInt128LittleEndian(ephemeralPublic),
            BinaryPrimitives.ReadUInt128LittleEndian(ephemeralPublic[16..]));
    }
}
