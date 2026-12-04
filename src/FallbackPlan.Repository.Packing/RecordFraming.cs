using FallbackPlan.Domain;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;

namespace FallbackPlan.Repository.Packing;

/// <summary>
/// What sits between a record's 54-byte header and its ciphertext, by the
/// container's format version and class (specification 04 §2): nothing in a
/// format-2 container; a 12-byte carried nonce in every format-3 record; and,
/// in a format-3 data record of the sealed plane, the 80-byte sealed record
/// key after it. One name for the one arithmetic every length site does, so
/// that a reader sizes its range read, a footer bounds its table, and a
/// writer bounds its blob from the same answer.
/// </summary>
public static class RecordFraming
{
    /// <summary>The carried nonce's offset within the prefix: first.</summary>
    public const int NonceOffset = 0;

    /// <summary>The sealed record key's offset within the prefix: after the nonce.</summary>
    public const int SealedKeyOffset = RecordNonce.AesGcmLength;

    /// <summary>
    /// The longest prefix any container puts in front of a record's
    /// ciphertext — a format-3 data record's carried nonce and sealed key.
    /// A caller that must size a read <em>before</em> it has the blob's
    /// envelope (a prefetch, which is what folds the envelope into the
    /// first run) uses this and over-fetches by at most 92 bytes per record
    /// rather than paying a read to learn the exact figure.
    /// </summary>
    public const int MaxPrefixLength = RecordNonce.AesGcmLength + SealedRecordKey.SealedLength;

    /// <summary>
    /// The largest a record of this stored length can be framed as, in any
    /// container this reader accepts — the bound that lets a range be sized
    /// without the envelope.
    /// </summary>
    public static long MaxRecordLength(uint storedLength) =>
        RecordHeader.Length + MaxPrefixLength + storedLength + Crypto.RecordCipher.TagLength;

    /// <summary>The prefix length for a container of this version and class.</summary>
    public static int PrefixLength(ushort formatVersion, BlobClass blobClass)
    {
        if (!FormatVersions.HasRelocatableRecords(formatVersion))
        {
            return 0;
        }

        return FormatVersions.SealsContentPerRecord(formatVersion, blobClass == BlobClass.Data)
            ? RecordNonce.AesGcmLength + SealedRecordKey.SealedLength
            : RecordNonce.AesGcmLength;
    }

    /// <summary>A record's whole size in a container of this version and class: header, prefix, ciphertext, tag.</summary>
    public static long RecordLength(ushort formatVersion, BlobClass blobClass, uint storedLength) =>
        RecordHeader.Length + PrefixLength(formatVersion, blobClass) + storedLength + Crypto.RecordCipher.TagLength;

    /// <summary>
    /// The plaintext length a record's opened payload states, where its
    /// header states none (04 §2.1, 10 §4.1; ADR-0223): the stored length of
    /// a record stored as it is, the content size of a compressed record's
    /// frame, the content size of a padded record's frame once its padding
    /// is found to be what a conforming writer puts there (10 §4.2;
    /// ADR-0224), and null when the frame states none or the padding is not
    /// that. Asked only once the tag has opened the payload, so the answer is
    /// the writer's; the writer and every reader ask it here so that none of
    /// them disagrees about it.
    /// </summary>
    /// <param name="profile">The record's compression profile.</param>
    /// <param name="opened">The record's stored payload, decrypted.</param>
    public static ulong? PlaintextLengthOf(CompressionProfile profile, ReadOnlySpan<byte> opened)
    {
        if (profile == CompressionProfile.ZstdV1)
        {
            return ZstdSegmentDecompressor.FrameContentSize(opened);
        }

        if (profile == CompressionProfile.ZstdPadmeV1)
        {
            return RecordPadding.TryFindFrame(opened, out var frameOffset, out _)
                ? ZstdSegmentDecompressor.FrameContentSize(opened[frameOffset..])
                : null;
        }

        return (ulong)opened.Length;
    }
}
