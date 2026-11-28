using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>
/// One blob the archiver sealed and uploaded, with its record table, which is
/// what index-delta publication projects entries from (specification 07 §10:
/// every index-entry field is present in the footer).
/// </summary>
/// <remarks>
/// A session's blobs keep their tables in its spool rather than in memory,
/// readable while the session runs (ADR-0201); a single-file archive's result
/// carries them in memory, read back before its session ended.
/// </remarks>
public sealed record ArchivedBlob(
    BlobId BlobId,
    StoreBlobKey StoreBlobKey,
    ObjectKey StoreKey,
    IReadOnlyList<byte> Digest,
    IReadOnlyList<byte> MerkleRoot,
    int RecordCount,
    long Length,
    IReadOnlyList<RecordTableEntry> RecordTable);

/// <summary>
/// The outcome of archiving one file version: the ordered logical segment
/// references (the future manifest's content, specification 06 §3), the
/// blobs written, and — in memory only — each segment's content identifier
/// and the segmentation parameters, which is what positional prior-version
/// comparison consumes (specification 09 §5–§6). Content identifiers never
/// reach a durable object (specification 02 §2); this type is
/// catalogue-domain data.
/// </summary>
/// <remarks>
/// Past a chunk, a file's references and content identifiers wait in the
/// session's spool as it is archived, readable while the session runs
/// (ADR-0201 Amendment 3). A tree snapshot keeps nothing of a file's result
/// once its manifest is written and its catalogue facts are in the spool
/// (Amendment 4). A single file's result carries both in memory.
/// </remarks>
public sealed class ArchiveResult
{
    internal ArchiveResult(
        IReadOnlyList<SegmentReference> segmentReferences,
        IReadOnlyList<ContentId> segmentContentIds,
        IReadOnlyList<ArchivedBlob> blobs,
        long logicalLength,
        IReadOnlyList<byte> wholeFileHash,
        SegmentationProfile segmentationProfile,
        SegmentSize segmentSize,
        CdcParameters? cdcParameters,
        IReadOnlyList<SparseExtent>? holes = null)
    {
        Holes = holes ?? [];
        SegmentReferences = segmentReferences;
        SegmentContentIds = segmentContentIds;
        Blobs = blobs;
        LogicalLength = logicalLength;
        WholeFileHash = wholeFileHash;
        SegmentationProfile = segmentationProfile;
        SegmentSize = segmentSize;
        CdcParameters = cdcParameters;
    }

    /// <summary>The ordered logical segment references.</summary>
    public IReadOnlyList<SegmentReference> SegmentReferences { get; }

    /// <summary>
    /// Each segment's content identifier, parallel to
    /// <see cref="SegmentReferences"/>. In-memory only — never durable.
    /// </summary>
    public IReadOnlyList<ContentId> SegmentContentIds { get; }

    /// <summary>The blobs sealed and uploaded for this version.</summary>
    public IReadOnlyList<ArchivedBlob> Blobs { get; }

    /// <summary>The file's logical length.</summary>
    public long LogicalLength { get; }

    /// <summary>SHA-256 over the whole plaintext file.</summary>
    public IReadOnlyList<byte> WholeFileHash { get; }

    /// <summary>The segmentation profile this version used.</summary>
    public SegmentationProfile SegmentationProfile { get; }

    /// <summary>The segment size this version used (fixed-v1).</summary>
    public SegmentSize SegmentSize { get; }

    /// <summary>The cdc parameters this version used (cdc-v1); part of the reuse key (specification 09 §5).</summary>
    public CdcParameters? CdcParameters { get; }

    /// <summary>The number of records this archive run wrote.</summary>
    public int RecordsWritten => Blobs.Sum(blob => blob.RecordCount);

    /// <summary>
    /// The file's holes as it was archived sparse, ascending: what its
    /// references and these tile the file with (06 §3.2). None for a file
    /// archived dense. Past a chunk, they wait in the session's spool as its
    /// references do (ADR-0201 Amendment 6).
    /// </summary>
    public IReadOnlyList<SparseExtent> Holes { get; }

}
