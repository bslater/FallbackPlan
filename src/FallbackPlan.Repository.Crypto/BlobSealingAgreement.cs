using System.Security.Cryptography;
using Bodu.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto.Resources;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// The one X25519 key agreement a format-12 writer makes for the records of
/// a data blob it seals
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
/// specification 05 §2.2): a fresh ephemeral key's public share and the
/// secret it agrees with the repository's sealing public key. Each record's
/// key is sealed under a wrapping key derived from that secret with the
/// record's object identifier in the derivation, so one agreement seals many
/// records and no two of them under one key.
/// </summary>
/// <remarks>
/// <para>
/// The zero nonce every seal uses is sound only while no two records are
/// sealed under one agreement and one object, so the agreement refuses a
/// second record of an object itself rather than leaving that to every
/// writer's deduplication. It is used by one thread at a time; the claim is
/// taken under a lock all the same, so a misuse fails rather than sealing
/// twice.
/// </para>
/// <para>
/// The ephemeral private key is discarded once the agreement is made, and so
/// is the agreed secret. What is held in its place is HKDF-SHA256's extract
/// over it, with both public keys as salt: every record's wrapping key is
/// that extract expanded with the record's object (05 §2.2), and it takes
/// nothing of a record, so it is made once. It is a function of the secret
/// and is held as the secret would be: as long as the blob it seals is being
/// written, zeroed when the agreement is disposed, and never written
/// anywhere, so a writer resumed from its spool makes another. That is no
/// more than the writer already holds, since the blob's record-key seed,
/// which it keeps as long, derives every key these seals protect.
/// </para>
/// </remarks>
public sealed class BlobSealingAgreement : IDisposable
{
    private readonly byte[] _recipientPublicKey;
    private readonly byte[] _ephemeralPublicKey;
    private readonly byte[] _extract = new byte[ContentSealing.KeyLength];
    private readonly HashSet<ObjectId> _sealed = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    private BlobSealingAgreement(byte[] recipientPublicKey, byte[] ephemeralPublicKey, ReadOnlySpan<byte> sharedSecret)
    {
        _recipientPublicKey = recipientPublicKey;
        _ephemeralPublicKey = ephemeralPublicKey;
        Extract(sharedSecret);
    }

    internal ReadOnlySpan<byte> EphemeralPublicKey => _ephemeralPublicKey;

    /// <summary>How many HKDF extracts this agreement has made: one, however many records it seals.</summary>
    internal long ExtractsMade { get; private set; }

    /// <summary>Makes a fresh ephemeral key and its agreement with <paramref name="recipientPublicKey"/>.</summary>
    /// <param name="recipientPublicKey">The repository's sealing public key.</param>
    /// <exception cref="ArgumentException">The key is the wrong length or a low-order point.</exception>
    public static BlobSealingAgreement Make(ReadOnlySpan<byte> recipientPublicKey)
    {
        ContentSealing.ThrowIfUnsealableRecipient(recipientPublicKey, nameof(recipientPublicKey));

        using var exchange = X25519.Create();
        exchange.GenerateKey();
        var ephemeralPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(recipientPublicKey);
        try
        {
            return new BlobSealingAgreement(recipientPublicKey.ToArray(), ephemeralPublic, shared);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    /// <summary>Whether this agreement was made with <paramref name="recipientPublicKey"/>.</summary>
    public bool IsFor(ReadOnlySpan<byte> recipientPublicKey) => recipientPublicKey.SequenceEqual(_recipientPublicKey);

    /// <summary>
    /// Takes <paramref name="objectId"/> for a seal and derives its wrapping
    /// key into <paramref name="destination"/>, or refuses because this
    /// agreement has sealed a record of it already or is disposed. Both are
    /// done under one lock, so a disposal cannot zero the secret between the
    /// claim and the derivation.
    /// </summary>
    /// <exception cref="InvalidOperationException">The object is sealed under this agreement already, or the agreement is disposed.</exception>
    internal void ClaimWrappingKey(ObjectId objectId, Span<byte> destination)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new InvalidOperationException(Strings.BlobSealingAgreement_Disposed);
            }

            if (!_sealed.Add(objectId))
            {
                throw new InvalidOperationException(Strings.BlobSealingAgreement_ObjectAlreadySealed);
            }

            ContentSealing.ExpandRecordWrappingKey(_extract, objectId, destination);
        }
    }

    /// <summary>The extract this agreement holds, as the array that holds it: for a test to see what is held, and see it zeroed.</summary>
    internal byte[] HeldExtract() => _extract;

    /// <summary>Zeroes the extract held in place of the agreed secret; the agreement seals nothing after.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CryptographicOperations.ZeroMemory(_extract);
            _sealed.Clear();
        }
    }

    private void Extract(ReadOnlySpan<byte> sharedSecret)
    {
        ContentSealing.ExtractAgreementKey(sharedSecret, _ephemeralPublicKey, _recipientPublicKey, _extract);
        ExtractsMade++;
    }
}
