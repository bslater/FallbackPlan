using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing.Resources;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// The associated data that pins a format-3 data record's sealed content
/// key to its record (specification 05 §2.2;
/// [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md)
/// Amendment 1): repository id ‖ object id, 48 bytes. The
/// <see cref="SealedContentKey"/> construction with the blob identifier
/// replaced by the object identifier — so a share transplanted onto another
/// object's record, or into another repository, fails to open, while a share
/// copied with its record into another blob opens there, which is the point.
/// From format 12 a data blob's records seal their keys under one agreement,
/// each under a wrapping key derived with its object
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)),
/// and which construction a share took is its container's stamp to say.
/// </summary>
public static class SealedRecordKey
{
    /// <summary>The associated data length: a 16-byte repository id and a 32-byte object id.</summary>
    public const int AadLength = RepositoryId.Size + ObjectId.Size;

    /// <summary>The sealed share's length: 80 bytes, as <see cref="ContentSealing.SealedLength"/>.</summary>
    public const int SealedLength = ContentSealing.SealedLength;

    /// <summary>Writes the associated data for one record's sealed share.</summary>
    /// <exception cref="ArgumentException">The destination is not exactly 48 bytes.</exception>
    public static void WriteAad(RepositoryId repositoryId, ObjectId objectId, Span<byte> destination)
    {
        if (destination.Length != AadLength)
        {
            throw new ArgumentException(Strings.FormatSealedRecordKey_AadLength(AadLength), nameof(destination));
        }

        repositoryId.CopyTo(destination[..RepositoryId.Size]);
        objectId.CopyTo(destination[RepositoryId.Size..]);
    }

    /// <summary>Seals a content key for one record.</summary>
    public static byte[] Seal(
        ReadOnlySpan<byte> sealingPublicKey, ReadOnlySpan<byte> contentKey, RepositoryId repositoryId, ObjectId objectId)
    {
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return ContentSealing.Seal(sealingPublicKey, contentKey, aad);
    }

    /// <summary>
    /// Seals a content key for one record with a share prepared ahead
    /// ([ADR-0226](../../docs/adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)),
    /// into the record's share field: the same bytes
    /// <see cref="Seal(ReadOnlySpan{byte}, ReadOnlySpan{byte}, RepositoryId, ObjectId)"/>
    /// writes, opened the same way.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the share was prepared for another key.</exception>
    /// <exception cref="InvalidOperationException">The share is spent.</exception>
    public static void Seal(
        PreparedSealingShare share,
        ReadOnlySpan<byte> sealingPublicKey,
        ReadOnlySpan<byte> contentKey,
        RepositoryId repositoryId,
        ObjectId objectId,
        Span<byte> destination)
    {
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        ContentSealing.Seal(share, sealingPublicKey, contentKey, aad, destination);
    }

    /// <summary>
    /// Seals a content key for one record of a format-12 data blob under the
    /// blob's agreement, into the record's share field, with the record's
    /// object in the derivation as well as in the associated data.
    /// </summary>
    /// <exception cref="ArgumentException">A length is wrong, or the agreement was made with another key.</exception>
    /// <exception cref="InvalidOperationException">The agreement has sealed a record of this object already.</exception>
    public static void Seal(
        BlobSealingAgreement agreement,
        ReadOnlySpan<byte> sealingPublicKey,
        ReadOnlySpan<byte> contentKey,
        RepositoryId repositoryId,
        ObjectId objectId,
        Span<byte> destination)
    {
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        ContentSealing.Seal(agreement, sealingPublicKey, contentKey, objectId, aad, destination);
    }

    /// <summary>Opens one formats-3-to-11 record's sealed content key with the derived scalar.</summary>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public static byte[] Open(
        ReadOnlySpan<byte> sealingPrivateKey, ReadOnlySpan<byte> sealedBytes, RepositoryId repositoryId, ObjectId objectId)
    {
        ThrowHelper.ThrowIfNull(objectId);
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return ContentSealing.Open(sealingPrivateKey, sealedBytes, aad);
    }

    /// <summary>
    /// Opens one record's sealed content key by the construction its
    /// container's stamp names: a blob's agreement from stamp 12, an
    /// agreement of its own below.
    /// </summary>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public static byte[] Open(
        ReadOnlySpan<byte> sealingPrivateKey,
        ReadOnlySpan<byte> sealedBytes,
        RepositoryId repositoryId,
        ObjectId objectId,
        ushort containerVersion)
    {
        if (!FormatVersions.HasBlobSealingAgreements(containerVersion))
        {
            return Open(sealingPrivateKey, sealedBytes, repositoryId, objectId);
        }

        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return ContentSealing.OpenUnderBlobAgreement(sealingPrivateKey, sealedBytes, objectId, aad);
    }

    /// <summary>
    /// Opens one record's sealed content key whose container's stamp is not
    /// known, by either construction from one agreement, and says whether it
    /// was a blob's agreement that sealed it.
    /// </summary>
    /// <exception cref="SealedContentException">The share opens by neither.</exception>
    public static byte[] OpenUnderEitherDerivation(
        ReadOnlySpan<byte> sealingPrivateKey,
        ReadOnlySpan<byte> sealedBytes,
        RepositoryId repositoryId,
        ObjectId objectId,
        out bool underBlobAgreement)
    {
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return ContentSealing.OpenUnderEitherDerivation(
            sealingPrivateKey, sealedBytes, objectId, aad, out underBlobAgreement);
    }

    /// <summary>
    /// Opens one record's sealed content key by the construction its
    /// container's stamp names, as
    /// <see cref="Open(ReadOnlySpan{byte}, ReadOnlySpan{byte}, RepositoryId, ObjectId, ushort)"/>
    /// does, with a reader's agreements: from stamp 12 under the secret they
    /// keep for the share's ephemeral key.
    /// </summary>
    /// <exception cref="SealedContentException">The share does not open.</exception>
    public static byte[] Open(
        KeptAgreements agreements,
        ReadOnlySpan<byte> sealedBytes,
        RepositoryId repositoryId,
        ObjectId objectId,
        ushort containerVersion)
    {
        ArgumentNullException.ThrowIfNull(agreements);
        ThrowHelper.ThrowIfNull(objectId);
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return FormatVersions.HasBlobSealingAgreements(containerVersion)
            ? agreements.OpenUnderBlobAgreement(sealedBytes, objectId, aad)
            : agreements.Open(sealedBytes, aad);
    }

    /// <summary>
    /// Opens one record's sealed content key whose container's stamp is not
    /// known, by either construction from one secret, with a reader's
    /// agreements.
    /// </summary>
    /// <exception cref="SealedContentException">The share opens by neither.</exception>
    public static byte[] OpenUnderEitherDerivation(
        KeptAgreements agreements,
        ReadOnlySpan<byte> sealedBytes,
        RepositoryId repositoryId,
        ObjectId objectId,
        out bool underBlobAgreement)
    {
        ArgumentNullException.ThrowIfNull(agreements);
        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(repositoryId, objectId, aad);
        return agreements.OpenUnderEitherDerivation(sealedBytes, objectId, aad, out underBlobAgreement);
    }
}
