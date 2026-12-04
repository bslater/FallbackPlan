using System.Security.Cryptography;
using Bodu.Security.Cryptography;
using FallbackPlan.Repository.Crypto.Resources;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// One seal's key agreement, made before the seal is
/// ([ADR-0226](../../docs/adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)):
/// a fresh ephemeral X25519 key's public share and the secret it agrees
/// with the recipient's public key. Nothing about it depends on what it
/// will seal, so it can be made on another thread, ahead, and the seal
/// left with the key derivation and the AEAD.
/// </summary>
/// <remarks>
/// <para>
/// The ephemeral private key is discarded as soon as the agreement is
/// made; the share holds only the public share, which the sealed bytes
/// carry anyway, and the agreed secret. That secret keys exactly one seal:
/// <see cref="ContentSealing.Seal(PreparedSealingShare, ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte}, Span{byte})"/>
/// spends the share and zeroes it, and a spent or disposed share seals
/// nothing, because a second seal would reuse the AEAD key under the zero
/// nonce.
/// </para>
/// <para>
/// A share is used by one thread at a time; the spend is atomic all the
/// same, so a misuse fails rather than sealing twice.
/// </para>
/// </remarks>
public sealed class PreparedSealingShare : IDisposable
{
    private readonly byte[] _recipientPublicKey;
    private readonly byte[] _ephemeralPublicKey;
    private readonly byte[] _sharedSecret;
    private int _spent;

    private PreparedSealingShare(byte[] recipientPublicKey, byte[] ephemeralPublicKey, byte[] sharedSecret)
    {
        _recipientPublicKey = recipientPublicKey;
        _ephemeralPublicKey = ephemeralPublicKey;
        _sharedSecret = sharedSecret;
    }

    internal ReadOnlySpan<byte> EphemeralPublicKey => _ephemeralPublicKey;

    internal ReadOnlySpan<byte> SharedSecret => _sharedSecret;

    /// <summary>Makes a fresh ephemeral key and its agreement with <paramref name="recipientPublicKey"/>.</summary>
    /// <param name="recipientPublicKey">The key the share will seal to.</param>
    /// <exception cref="ArgumentException">The key is the wrong length or a low-order point.</exception>
    public static PreparedSealingShare Prepare(ReadOnlySpan<byte> recipientPublicKey)
    {
        ContentSealing.ThrowIfUnsealableRecipient(recipientPublicKey, nameof(recipientPublicKey));

        using var exchange = X25519.Create();
        exchange.GenerateKey();
        var ephemeralPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(recipientPublicKey);
        return new PreparedSealingShare(recipientPublicKey.ToArray(), ephemeralPublic, shared);
    }

    /// <summary>Whether this share was prepared for <paramref name="recipientPublicKey"/>.</summary>
    public bool IsFor(ReadOnlySpan<byte> recipientPublicKey) => recipientPublicKey.SequenceEqual(_recipientPublicKey);

    /// <summary>Marks the share spent, or refuses because it already is.</summary>
    /// <exception cref="InvalidOperationException">The share is spent or disposed.</exception>
    internal void Spend()
    {
        if (Interlocked.Exchange(ref _spent, 1) != 0)
        {
            throw new InvalidOperationException(Strings.PreparedSealingShare_Spent);
        }
    }

    /// <summary>Zeroes the agreed secret; the share seals nothing after.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _spent, 1);
        CryptographicOperations.ZeroMemory(_sharedSecret);
    }
}
