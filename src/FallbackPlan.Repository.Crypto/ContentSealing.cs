using System.Security.Cryptography;
using Bodu.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto.Resources;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// Seals a data blob's content key to the repository's X25519 public key and
/// opens it with the derived private key (ADR-0042 §2): a fresh ephemeral
/// keypair per seal, X25519 ECDH, HKDF-SHA256 binding both public shares,
/// AES-256-GCM over the content key. The nonce is fixed at zero because the
/// AEAD key is single-use by construction — a fresh ephemeral share per seal
/// means a fresh shared secret per seal. Format 12 seals a data blob's
/// record keys under one agreement instead, each under a wrapping key
/// derived with its object, and the agreement seals each object once
/// (<see cref="BlobSealingAgreement"/>).
/// </summary>
/// <remarks>
/// This is the format-critical X25519 use ADR-0019 Amendment 3 admits into
/// this assembly. The caller supplies the associated data that pins the
/// sealed share to its blob (repository id, blob id — specification 05's v2
/// envelope defines the exact bytes), so a share cannot be transplanted
/// between blobs without the open failing.
/// </remarks>
public static class ContentSealing
{
    /// <summary>An X25519 public share or scalar: 32 bytes.</summary>
    public const int KeyLength = 32;

    /// <summary>A sealed content key: ephemeral share ‖ ciphertext ‖ tag.</summary>
    public const int SealedLength = KeyLength + 32 + 16;

    private static readonly byte[] ZeroNonce = new byte[12];

    /// <summary>The info a content key's seal, and formats 3 to 11's record share, derives its key with (05 §2.1).</summary>
    private static ReadOnlySpan<byte> PerRecordInfo => "fbp/seal-content/v2"u8;

    /// <summary>
    /// The X25519 public key for a 32-byte private scalar. Exposed so hosts
    /// can mint envelope-recipient keypairs and prove granted scalars without
    /// touching the primitive themselves — ADR-0019 Amendment 3 confines
    /// X25519 to this assembly.
    /// </summary>
    /// <exception cref="ArgumentException">The scalar is not exactly 32 bytes.</exception>
    public static byte[] PublicKeyOf(ReadOnlySpan<byte> privateKey)
    {
        if (privateKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(privateKey));
        }

        using var exchange = X25519.Create();
        exchange.ImportPrivateKey(privateKey);
        return exchange.ExportPublicKey();
    }

    /// <summary>Seals <paramref name="contentKey"/> to <paramref name="recipientPublicKey"/>.</summary>
    /// <param name="recipientPublicKey">The repository's sealing public key.</param>
    /// <param name="contentKey">The 32-byte blob content key.</param>
    /// <param name="associatedData">The context that pins this share to its blob.</param>
    /// <exception cref="ArgumentException">A key is the wrong length.</exception>
    public static byte[] Seal(
        ReadOnlySpan<byte> recipientPublicKey, ReadOnlySpan<byte> contentKey, ReadOnlySpan<byte> associatedData)
    {
        ThrowIfUnsealableRecipient(recipientPublicKey, nameof(recipientPublicKey));

        if (contentKey.Length != 32)
        {
            throw new ArgumentException(Strings.FormatContentSealing_ContentKeyExactlyBytes(32), nameof(contentKey));
        }

        using var exchange = X25519.Create();
        exchange.GenerateKey();
        var ephemeralPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(recipientPublicKey);
        var aeadKey = DeriveAeadKey(shared, ephemeralPublic, recipientPublicKey);
        try
        {
            var sealedBytes = new byte[SealedLength];
            ephemeralPublic.CopyTo(sealedBytes, 0);
            using var aead = new AesGcm(aeadKey, tagSizeInBytes: 16);
            aead.Encrypt(
                ZeroNonce, contentKey, sealedBytes.AsSpan(KeyLength, 32), sealedBytes.AsSpan(KeyLength + 32, 16),
                associatedData);
            return sealedBytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(aeadKey);
        }
    }

    /// <summary>
    /// Seals <paramref name="contentKey"/> with a share whose key agreement
    /// was made ahead (ADR-0226), into <paramref name="destination"/>. The
    /// bytes are the construction <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>
    /// writes, and <see cref="Open"/> opens them; what differs is only when
    /// the ephemeral key was made. The share is spent, whatever the outcome
    /// past its checks.
    /// </summary>
    /// <param name="share">A share prepared for <paramref name="recipientPublicKey"/> and not yet spent.</param>
    /// <param name="recipientPublicKey">The repository's sealing public key.</param>
    /// <param name="contentKey">The 32-byte content key.</param>
    /// <param name="associatedData">The context that pins this share to what it keys.</param>
    /// <param name="destination">Exactly <see cref="SealedLength"/> bytes.</param>
    /// <exception cref="ArgumentException">A length is wrong, or the share was prepared for another recipient.</exception>
    /// <exception cref="InvalidOperationException">The share is spent or disposed.</exception>
    public static void Seal(
        PreparedSealingShare share,
        ReadOnlySpan<byte> recipientPublicKey,
        ReadOnlySpan<byte> contentKey,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(share);

        if (recipientPublicKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(recipientPublicKey));
        }

        if (contentKey.Length != 32)
        {
            throw new ArgumentException(Strings.FormatContentSealing_ContentKeyExactlyBytes(32), nameof(contentKey));
        }

        if (destination.Length != SealedLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_SealedExactlyBytes(SealedLength), nameof(destination));
        }

        // The agreement was made with the key the share names; sealed under
        // any other, the content key would open for nobody holding that one.
        if (!share.IsFor(recipientPublicKey))
        {
            throw new ArgumentException(Strings.ContentSealing_ShareForAnotherRecipient, nameof(share));
        }

        share.Spend();
        byte[]? aeadKey = null;
        try
        {
            aeadKey = DeriveAeadKey(share.SharedSecret, share.EphemeralPublicKey, recipientPublicKey);
            share.EphemeralPublicKey.CopyTo(destination);
            using var aead = new AesGcm(aeadKey, tagSizeInBytes: 16);
            aead.Encrypt(
                ZeroNonce, contentKey, destination.Slice(KeyLength, 32), destination.Slice(KeyLength + 32, 16),
                associatedData);
        }
        finally
        {
            if (aeadKey is not null)
            {
                CryptographicOperations.ZeroMemory(aeadKey);
            }

            share.Dispose();
        }
    }

    /// <summary>
    /// Seals one record's <paramref name="contentKey"/> under a data blob's
    /// key agreement (format 12;
    /// [ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md);
    /// specification 05 §2.2), into <paramref name="destination"/>: the
    /// agreement's ephemeral public key, then the content key sealed under
    /// AES-256-GCM with the zero nonce and a wrapping key derived from the
    /// agreement with <paramref name="objectId"/> in the HKDF info. The
    /// layout is format 3's, and
    /// <see cref="OpenUnderBlobAgreement"/> opens it.
    /// </summary>
    /// <remarks>
    /// The agreement refuses a second seal of one object, which is what keeps
    /// every wrapping key it derives single-use under the zero nonce. Every
    /// other refusal is made first, so a seal refused for a length or a
    /// recipient leaves the object unsealed under it.
    /// </remarks>
    /// <param name="agreement">The blob's agreement, made with <paramref name="recipientPublicKey"/>.</param>
    /// <param name="recipientPublicKey">The repository's sealing public key.</param>
    /// <param name="contentKey">The record's 32-byte content key.</param>
    /// <param name="objectId">The record's object identifier, which the derivation takes.</param>
    /// <param name="associatedData">The context that pins the share to its record.</param>
    /// <param name="destination">Exactly <see cref="SealedLength"/> bytes.</param>
    /// <exception cref="ArgumentException">A length is wrong, or the agreement was made with another recipient.</exception>
    /// <exception cref="InvalidOperationException">The agreement has sealed a record of this object already, or is disposed.</exception>
    public static void Seal(
        BlobSealingAgreement agreement,
        ReadOnlySpan<byte> recipientPublicKey,
        ReadOnlySpan<byte> contentKey,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData,
        Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(agreement);

        if (recipientPublicKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(recipientPublicKey));
        }

        if (contentKey.Length != 32)
        {
            throw new ArgumentException(Strings.FormatContentSealing_ContentKeyExactlyBytes(32), nameof(contentKey));
        }

        if (destination.Length != SealedLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_SealedExactlyBytes(SealedLength), nameof(destination));
        }

        if (!agreement.IsFor(recipientPublicKey))
        {
            throw new ArgumentException(Strings.ContentSealing_AgreementForAnotherRecipient, nameof(agreement));
        }

        Span<byte> wrappingKey = stackalloc byte[32];
        try
        {
            agreement.ClaimWrappingKey(objectId, wrappingKey);
            agreement.EphemeralPublicKey.CopyTo(destination);
            using var aead = new AesGcm(wrappingKey, tagSizeInBytes: 16);
            aead.Encrypt(
                ZeroNonce, contentKey, destination.Slice(KeyLength, 32), destination.Slice(KeyLength + 32, 16),
                associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappingKey);
        }
    }

    /// <summary>
    /// Opens one record's share sealed under its blob's agreement (format 12),
    /// deriving the wrapping key with <paramref name="objectId"/> as
    /// <see cref="Seal(BlobSealingAgreement, ReadOnlySpan{byte}, ReadOnlySpan{byte}, ObjectId, ReadOnlySpan{byte}, Span{byte})"/>
    /// did. A share sealed by formats 3 to 11's construction does not open
    /// here, nor this one by theirs.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share does not open: another object, repository or construction, or tampered bytes.</exception>
    public static byte[] OpenUnderBlobAgreement(
        ReadOnlySpan<byte> sealingPrivateKey,
        ReadOnlySpan<byte> sealedBytes,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData) =>
        OpenRecordShare(
            sealingPrivateKey, sealedBytes, objectId, associatedData, perRecordToo: false, out _);

    /// <summary>
    /// Opens one record's share whose construction its caller does not know:
    /// one agreement, then format 12's derivation and, failing that, formats
    /// 3 to 11's. Which opened it is said in
    /// <paramref name="underBlobAgreement"/>, for the caller to hold the
    /// record's own associated data to, which names its container's stamp.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The share opens by neither.</exception>
    public static byte[] OpenUnderEitherDerivation(
        ReadOnlySpan<byte> sealingPrivateKey,
        ReadOnlySpan<byte> sealedBytes,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData,
        out bool underBlobAgreement) =>
        OpenRecordShare(
            sealingPrivateKey, sealedBytes, objectId, associatedData, perRecordToo: true, out underBlobAgreement);

    private static byte[] OpenRecordShare(
        ReadOnlySpan<byte> sealingPrivateKey,
        ReadOnlySpan<byte> sealedBytes,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData,
        bool perRecordToo,
        out bool underBlobAgreement)
    {
        ThrowIfUnopenable(sealingPrivateKey, sealedBytes);
        var ephemeralPublic = sealedBytes[..KeyLength];
        Span<byte> shared = stackalloc byte[KeyLength];
        Span<byte> extract = stackalloc byte[KeyLength];
        try
        {
            var recipientPublic = Agree(sealingPrivateKey, ephemeralPublic, shared);
            ExtractAgreementKey(shared, ephemeralPublic, recipientPublic, extract);
            return OpenRecordShareUnder(extract, sealedBytes, objectId, associatedData, perRecordToo, out underBlobAgreement);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(extract);
        }
    }

    /// <summary>
    /// Refuses a share no agreement may be made for: a scalar or a share of
    /// the wrong length, or a share whose ephemeral key is a low-order point,
    /// which would make the secret one an attacker knows.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    internal static void ThrowIfUnopenable(ReadOnlySpan<byte> sealingPrivateKey, ReadOnlySpan<byte> sealedBytes)
    {
        if (sealingPrivateKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(sealingPrivateKey));
        }

        if (sealedBytes.Length != SealedLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_SealedExactlyBytes(SealedLength), nameof(sealedBytes));
        }

        if (X25519.IsLowOrderPoint(sealedBytes[..KeyLength]))
        {
            throw new ArgumentException(Strings.ContentSealing_LowOrderShare, nameof(sealedBytes));
        }
    }

    /// <summary>
    /// The one X25519 agreement a record's share is opened by: the sealing
    /// private key with the share's ephemeral public key, into
    /// <paramref name="shared"/>. Returns the sealing public key, which the
    /// derivations take as salt.
    /// </summary>
    internal static byte[] Agree(ReadOnlySpan<byte> sealingPrivateKey, ReadOnlySpan<byte> ephemeralPublic, Span<byte> shared)
    {
        using var exchange = X25519.Create();
        exchange.ImportPrivateKey(sealingPrivateKey);
        var recipientPublic = exchange.ExportPublicKey();
        var secret = exchange.DeriveSharedSecret(ephemeralPublic);
        try
        {
            secret.CopyTo(shared);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        return recipientPublic;
    }

    /// <summary>
    /// Opens one record's share under the HKDF extract of the agreement its
    /// ephemeral key makes with the sealing key, however that extract was
    /// come by: format 12's derivation with <paramref name="objectId"/>, and,
    /// where <paramref name="perRecordToo"/>, formats 3 to 11's after it.
    /// Both expand the one extract, since both take the agreement's secret as
    /// input and both public keys as salt.
    /// </summary>
    /// <exception cref="SealedContentException">The share opens by neither derivation tried.</exception>
    internal static byte[] OpenRecordShareUnder(
        ReadOnlySpan<byte> extract,
        ReadOnlySpan<byte> sealedBytes,
        ObjectId objectId,
        ReadOnlySpan<byte> associatedData,
        bool perRecordToo,
        out bool underBlobAgreement)
    {
        Span<byte> wrappingKey = stackalloc byte[32];
        var contentKey = new byte[32];
        try
        {
            ExpandRecordWrappingKey(extract, objectId, wrappingKey);
            if (TryOpenContentKey(wrappingKey, sealedBytes, associatedData, contentKey))
            {
                underBlobAgreement = true;
                return contentKey;
            }

            if (perRecordToo)
            {
                HKDF.Expand(HashAlgorithmName.SHA256, extract, wrappingKey, PerRecordInfo);
                if (TryOpenContentKey(wrappingKey, sealedBytes, associatedData, contentKey))
                {
                    underBlobAgreement = false;
                    return contentKey;
                }
            }

            CryptographicOperations.ZeroMemory(contentKey);
            throw new SealedContentException(Strings.ContentSealing_DoesNotOpen);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappingKey);
        }
    }

    private static bool TryOpenContentKey(
        ReadOnlySpan<byte> key, ReadOnlySpan<byte> sealedBytes, ReadOnlySpan<byte> associatedData, Span<byte> contentKey)
    {
        using var aead = new AesGcm(key, tagSizeInBytes: 16);
        try
        {
            aead.Decrypt(
                ZeroNonce, sealedBytes.Slice(KeyLength, 32), sealedBytes.Slice(KeyLength + 32, 16), contentKey,
                associatedData);
            return true;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(contentKey);
            return false;
        }
    }

    /// <summary>
    /// HKDF-SHA256's extract over a share's agreement (05 §2.2): the agreed
    /// secret as input keying material and both public keys as salt, into
    /// <paramref name="extract"/>. It takes nothing of a record, so one
    /// agreement's extract serves every record sealed under it, and both
    /// derivations, format 12's and formats 3 to 11's, expand it.
    /// </summary>
    internal static void ExtractAgreementKey(
        ReadOnlySpan<byte> shared,
        ReadOnlySpan<byte> ephemeralPublic,
        ReadOnlySpan<byte> recipientPublic,
        Span<byte> extract)
    {
        Span<byte> salt = stackalloc byte[KeyLength * 2];
        ephemeralPublic.CopyTo(salt);
        recipientPublic.CopyTo(salt[KeyLength..]);
        HKDF.Extract(HashAlgorithmName.SHA256, shared, salt, extract);
    }

    /// <summary>
    /// Format 12's wrapping key for one record, expanded from its agreement's
    /// extract with <c>"fbp/seal-record/v12"</c> followed by the object
    /// identifier as info: what HKDF-SHA256 over the agreement gives
    /// (05 §2.2). The object is what makes the keys of one agreement's
    /// records many keys rather than one, and so what the zero nonce rests
    /// on.
    /// </summary>
    internal static void ExpandRecordWrappingKey(ReadOnlySpan<byte> extract, ObjectId objectId, Span<byte> destination)
    {
        var label = "fbp/seal-record/v12"u8;
        Span<byte> info = stackalloc byte[label.Length + ObjectId.Size];
        label.CopyTo(info);
        objectId.CopyTo(info[label.Length..]);

        HKDF.Expand(HashAlgorithmName.SHA256, extract, destination, info);
    }

    /// <summary>
    /// Refuses a recipient no seal may be made to: the wrong length, or a
    /// low-order point, which would make the shared secret one an attacker
    /// knows. Sealing to one is refused wherever a seal's agreement is made,
    /// at once or ahead.
    /// </summary>
    internal static void ThrowIfUnsealableRecipient(ReadOnlySpan<byte> recipientPublicKey, string parameterName)
    {
        if (recipientPublicKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), parameterName);
        }

        // The mirror of the guard Open applies to the ephemeral share.
        if (X25519.IsLowOrderPoint(recipientPublicKey))
        {
            throw new ArgumentException(Strings.ContentSealing_LowOrderRecipient, parameterName);
        }
    }

    /// <summary>Opens a sealed content key with the derived private scalar.</summary>
    /// <param name="sealingPrivateKey">The repository's derived X25519 scalar.</param>
    /// <param name="sealedBytes">The sealed share as written by <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>.</param>
    /// <param name="associatedData">The same context the seal was pinned to.</param>
    /// <exception cref="ArgumentException">A length is wrong, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">
    /// The share does not open — wrong repository, wrong context, or tampered
    /// bytes, deliberately indistinguishable.
    /// </exception>
    public static byte[] Open(
        ReadOnlySpan<byte> sealingPrivateKey, ReadOnlySpan<byte> sealedBytes, ReadOnlySpan<byte> associatedData)
    {
        if (sealingPrivateKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(sealingPrivateKey));
        }

        if (sealedBytes.Length != SealedLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_SealedExactlyBytes(SealedLength), nameof(sealedBytes));
        }

        var ephemeralPublic = sealedBytes[..KeyLength];

        // A low-order share forces the shared secret to an attacker-known
        // value; refusing it here mirrors the pairing ceremony's guard.
        if (X25519.IsLowOrderPoint(ephemeralPublic))
        {
            throw new ArgumentException(Strings.ContentSealing_LowOrderShare, nameof(sealedBytes));
        }

        using var exchange = X25519.Create();
        exchange.ImportPrivateKey(sealingPrivateKey);
        var recipientPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(ephemeralPublic);
        var aeadKey = DeriveAeadKey(shared, ephemeralPublic, recipientPublic);
        try
        {
            var contentKey = new byte[32];
            using var aead = new AesGcm(aeadKey, tagSizeInBytes: 16);
            try
            {
                aead.Decrypt(
                    ZeroNonce, sealedBytes.Slice(KeyLength, 32), sealedBytes.Slice(KeyLength + 32, 16), contentKey,
                    associatedData);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(contentKey);
                throw new SealedContentException(Strings.ContentSealing_DoesNotOpen);
            }

            return contentKey;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(aeadKey);
        }
    }

    /// <summary>
    /// Seals an arbitrary small payload to a recipient public key — the
    /// provisioning and restore-grant envelopes (ADR-0042 §4). The same
    /// construction as <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte})"/> with a payload-length ciphertext
    /// and its own HKDF info, so a content-key share and an envelope can
    /// never be confused for one another.
    /// </summary>
    public static byte[] SealPayload(
        ReadOnlySpan<byte> recipientPublicKey, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> associatedData)
    {
        ThrowIfUnsealableRecipient(recipientPublicKey, nameof(recipientPublicKey));

        using var exchange = X25519.Create();
        exchange.GenerateKey();
        var ephemeralPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(recipientPublicKey);
        var aeadKey = DeriveEnvelopeKey(shared, ephemeralPublic, recipientPublicKey);
        try
        {
            var sealedBytes = new byte[KeyLength + payload.Length + 16];
            ephemeralPublic.CopyTo(sealedBytes, 0);
            using var aead = new AesGcm(aeadKey, tagSizeInBytes: 16);
            aead.Encrypt(
                ZeroNonce, payload, sealedBytes.AsSpan(KeyLength, payload.Length),
                sealedBytes.AsSpan(KeyLength + payload.Length, 16), associatedData);
            return sealedBytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(aeadKey);
        }
    }

    /// <summary>Opens a payload envelope sealed by <see cref="SealPayload"/>.</summary>
    /// <exception cref="ArgumentException">A length is impossible, or the ephemeral share is a low-order point.</exception>
    /// <exception cref="SealedContentException">The envelope does not open — wrong recipient, wrong purpose, or tampered bytes.</exception>
    public static byte[] OpenPayload(
        ReadOnlySpan<byte> recipientPrivateKey, ReadOnlySpan<byte> sealedBytes, ReadOnlySpan<byte> associatedData)
    {
        if (recipientPrivateKey.Length != KeyLength)
        {
            throw new ArgumentException(Strings.FormatContentSealing_KeyExactlyBytes(KeyLength), nameof(recipientPrivateKey));
        }

        if (sealedBytes.Length < KeyLength + 16)
        {
            throw new ArgumentException(Strings.FormatContentSealing_SealedExactlyBytes(KeyLength + 16), nameof(sealedBytes));
        }

        var ephemeralPublic = sealedBytes[..KeyLength];
        if (X25519.IsLowOrderPoint(ephemeralPublic))
        {
            throw new ArgumentException(Strings.ContentSealing_LowOrderShare, nameof(sealedBytes));
        }

        using var exchange = X25519.Create();
        exchange.ImportPrivateKey(recipientPrivateKey);
        var recipientPublic = exchange.ExportPublicKey();
        var shared = exchange.DeriveSharedSecret(ephemeralPublic);
        var aeadKey = DeriveEnvelopeKey(shared, ephemeralPublic, recipientPublic);
        try
        {
            var payload = new byte[sealedBytes.Length - KeyLength - 16];
            using var aead = new AesGcm(aeadKey, tagSizeInBytes: 16);
            try
            {
                aead.Decrypt(
                    ZeroNonce, sealedBytes.Slice(KeyLength, payload.Length), sealedBytes[^16..], payload,
                    associatedData);
            }
            catch (CryptographicException)
            {
                CryptographicOperations.ZeroMemory(payload);
                throw new SealedContentException(Strings.ContentSealing_DoesNotOpen);
            }

            return payload;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(aeadKey);
        }
    }

    private static byte[] DeriveEnvelopeKey(
        ReadOnlySpan<byte> shared, ReadOnlySpan<byte> ephemeralPublic, ReadOnlySpan<byte> recipientPublic)
    {
        Span<byte> salt = stackalloc byte[KeyLength * 2];
        ephemeralPublic.CopyTo(salt);
        recipientPublic.CopyTo(salt[KeyLength..]);

        var aeadKey = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, aeadKey, salt, "fbp/envelope/v2"u8);
        return aeadKey;
    }

    private static byte[] DeriveAeadKey(
        ReadOnlySpan<byte> shared, ReadOnlySpan<byte> ephemeralPublic, ReadOnlySpan<byte> recipientPublic)
    {
        // Extract-then-expand: an ECDH output is a curve point's coordinate,
        // not uniform bytes, so unlike the master-key hierarchy the extract
        // step is NOT omitted here. The salt binds both public shares, so a
        // share swapped for another repository's derives a different key.
        Span<byte> salt = stackalloc byte[KeyLength * 2];
        ephemeralPublic.CopyTo(salt);
        recipientPublic.CopyTo(salt[KeyLength..]);

        var aeadKey = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, aeadKey, salt, PerRecordInfo);
        return aeadKey;
    }
}

/// <summary>
/// A sealed content key that does not open — wrong repository, wrong
/// context, or tampered bytes, deliberately indistinguishable (the same
/// posture as <see cref="KeyUnwrapFailedException"/>).
/// </summary>
public sealed class SealedContentException(string message) : Exception(message);
