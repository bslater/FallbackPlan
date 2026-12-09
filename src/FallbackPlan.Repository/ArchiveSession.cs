using Bodu;
using System.Buffers;
using System.Collections;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Repository.Segmentation;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>A single-segment record written for an alternate stream (ADR-0026 §Decision 5).</summary>
public sealed record SingleSegmentRecord(ObjectId ObjectId, ContentId ContentId, ulong Length);

/// <summary>
/// One archiving session spanning many files: the specification 04 §5
/// pipeline per segment, with <b>blob continuity across files</b> — a blob
/// seals at the policy's targets, never at a file boundary, so a thousand
/// small files do not become a thousand tiny blobs (specification 05 §5:
/// job completion, not file completion, seals the open blob). Created by
/// <see cref="FileArchiver.OpenSession"/>; owned buffers and keys live for
/// the session and are zeroed on disposal.
/// </summary>
public sealed class ArchiveSession : IAsyncDisposable
{
    private static readonly byte[] ZeroBlock = new byte[64 * 1024];

    private readonly CapturePolicy _policy;
    private readonly RepositoryId _repositoryId;
    private readonly WriterId _writerId;
    private readonly KeyGeneration _generation;
    private readonly IObjectStore _store;
    private readonly IBlobCounterAllocator _counters;
    private readonly string _spoolDirectory;
    private readonly SpoolPinnedConfiguration _pinned;
    private readonly IIntentScope? _intentScope;
    private readonly byte[] _classKey;
    private readonly byte[]? _sealingPublicKey;

    // Each sealed data record's key agreement, made ahead off the ordered
    // stage (ADR-0226). Opened with the session's first writer that seals
    // per record, so a session that writes no data makes none, and kept for
    // every blob after, since the recipient never changes in a session.
    private SealingSharePool? _sealingShares;
    private int _filesStaged;

    // Enough ready that a run of small records finds one waiting while the
    // producer catches up; a share held is under a hundred bytes.
    private const int SealingShareDepth = 64;

    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly StoreBlobKeyDeriver _storeKeyDeriver;
    private readonly ILogger? _logger;

    // Codecs are pooled rather than shared or made per-segment. One wraps a
    // native compressor context and documents itself as not thread-safe, so the
    // concurrent stage cannot share one; and construction allocates that
    // context, so building one per segment would trade a lock for an
    // allocation. The bag holds at most as many as can be in flight.
    private readonly ConcurrentBag<ZstdSegmentCodec> _codecs = [];

    /// <summary>
    /// The most of one file's segment references, and as many content
    /// identifiers, a session holds in memory as it archives the file. Each
    /// chunk this many fills waits in the session's spool, so a file of any
    /// size costs a session this much (ADR-0201 Amendment 3).
    /// </summary>
    public const int ReferencesHeldPerFile = 65_536;

    /// <summary>
    /// The most of the tree identifiers, and as many access times, a tree
    /// snapshot's walk holds in memory. A walk writes a tree a folder and a
    /// snapshot may have millions, so each chunk this many fills waits in the
    /// session's spool, and what stays of it is the chunk's place there
    /// (ADR-0201 Amendment 7).
    /// </summary>
    public const int TreesHeldPerWalk = 1_024;

    /// <summary>Where this session keeps its spool, beside which a run's other spools are kept.</summary>
    internal string SpoolDirectory => _spoolDirectory;

    // Segment buffers, pooled per session rather than through
    // ArrayPool<byte>.Shared. Shared pools arrays this large, but
    // process-wide: what it is lent stays after the session is done, until
    // its own trimming, and other components rent from it. ArrayPool.Create
    // was worse again: its implementation takes a lock per rent. A bag of
    // same-sized buffers is what this actually needs, and it holds no more
    // than can be in flight.
    private readonly ConcurrentBag<byte[]> _buffers = [];

    // A file in flight's buffers, of the small-file bound (ADR-0229 §7). Under
    // fixed-v1 the bound is the segment size and these are never used.
    private readonly ConcurrentBag<byte[]> _smallBuffers = [];
    private long _segmentBufferBytes;
    private readonly RecordBuffer _recordBuffer = new();
    private readonly List<ArchivedBlob> _blobs = [];

    // The uploaded blobs' record tables, which wait for publication (ADR-0201).
    // Opened with the first blob uploaded, and closed — which deletes it — when
    // the session is disposed, so a blob's table is readable only while the
    // session that wrote it runs.
    private RecordTableSpill? _recordTables;

    // A tree snapshot's captured files' catalogue facts (ADR-0201 Amendment 4),
    // beside the spill and closed with it.
    private CapturedFileLog? _capturedFiles;

    // Its folders' entries and the hints it owes (ADR-0201 Amendment 5),
    // beside the spill and closed with it.
    private CapturedFolderLog? _capturedFolders;
    private SpooledHintSet? _hints;

    // Upload leaves the archive loop (ADR-0029 §2). A sealed blob is handed to
    // a bounded set of workers and the loop continues; before this, the whole
    // pipeline stalled for the duration of every PUT — the largest structural
    // stall in the design, and worst precisely where it matters most, on a slow
    // or remote destination.
    private readonly Channel<SealedBlob> _uploads;

    // Each failure an upload worker died of, by reference: the drain
    // rethrows the very object, which is how a capture tells it apart from
    // a read of its own.
    private readonly ConcurrentDictionary<Exception, byte> _uploadFailures = new(ReferenceEqualityComparer.Instance);
    private readonly Task[] _uploadWorkers;
    private readonly Lock _blobGate = new();
    private readonly ReusePredicate? _mayReuseSegment;

    // Every record this session has written, in memory until its blob is
    // uploaded and in the spool after (ADR-0201).
    private readonly WrittenSet _written = new();

    // One append at a time, whichever file asks (ADR-0229 §4). A record's
    // ordinal is its nonce and comes from the blob's record count; the record
    // buffer holds one record; the upload channel has a single writer; the
    // sealing-share pool is made on first use. Held across a blob's open, a
    // record's append and a blob's seal, and nothing longer.
    private readonly SemaphoreSlim _appending = new(1, 1);
    private BlobWriter? _writer;
    private bool _resumeAttempted;

    // The repository's version, not a blob's: what this session stamps into
    // the containers it writes is FormatVersions.ContainerVersion of it, and
    // the two numbers differ for every format-2 metadata blob.
    private readonly ushort _repositoryFormatVersion;

    internal ArchiveSession(
        CapturePolicy policy,
        RepositoryId repositoryId,
        WriterId writerId,
        KeyGeneration generation,
        RepositoryKeySet keys,
        IObjectStore store,
        IBlobCounterAllocator counters,
        string spoolDirectory,
        SpoolPinnedConfiguration pinned,
        IIntentScope? intentScope,
        ReusePredicate? mayReuseSegment,
        ushort repositoryFormatVersion,
        ILogger? logger = null)
    {
        _logger = logger;
        _repositoryFormatVersion = repositoryFormatVersion;
        _mayReuseSegment = mayReuseSegment;
        _policy = policy;
        _repositoryId = repositoryId;
        _writerId = writerId;
        _generation = generation;
        _store = store;
        _counters = counters;
        _spoolDirectory = spoolDirectory;
        _pinned = pinned;
        _intentScope = intentScope;
        // A repository has no data key: its data blobs seal their records
        // under per-blob content keys, and the footer — the structure plane —
        // derives from the METADATA class key (ADR-0042 §2). The session's
        // class key is therefore the structure key, and the sealing public
        // key rides beside it for CreateSealed below.
        _classKey = keys.DeriveClassKey(BlobClass.Metadata, generation);
        _sealingPublicKey = keys.SealingPublicKey.ToArray();

        _objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);
        _storeKeyDeriver = new StoreBlobKeyDeriver(keys.KeyIdKey);

        // Bounded by the one concurrency setting (ADR-0029 §3), so the memory
        // bound stays statable: blobs in flight are part of what NFR-PERF-001
        // counts. A full channel back-pressures the archive loop rather than
        // queueing without limit.
        // Capacity is concurrency + 1, not concurrency. At 1 they would be in
        // lock-step — the archive loop blocked handing over while the single
        // worker uploaded — which measured *slower* than the inline upload it
        // replaced. One slot of slack is what makes the hand-off a hand-off.
        // The memory bound stays statable: blobs in flight are bounded, and by
        // a number the setting still names.
        _uploads = Channel.CreateBounded<SealedBlob>(new BoundedChannelOptions(policy.Concurrency + 1)
        {
            SingleReader = false,
            SingleWriter = true,
        });

        _uploadWorkers = [.. Enumerable.Range(0, policy.Concurrency).Select(_ => Task.Run(UploadWorkerAsync))];
    }

    /// <summary>How much of the run's counted plan this session has backed up (ADR-0088).</summary>
    internal BackedUpTally BackedUp { get; } = new();

    /// <summary>How many files this session archived through the staged pipeline (ADR-0029 §1).</summary>
    internal int FilesStaged => Volatile.Read(ref _filesStaged);

    /// <summary>Every blob sealed and uploaded by this session so far.</summary>
    /// <remarks>
    /// A snapshot, not a view. Upload workers append to the underlying list
    /// while the archive loop runs (ADR-0029 §2), and handing out the live list
    /// would let a caller enumerate it during a resize.
    /// </remarks>
    public IReadOnlyList<ArchivedBlob> Blobs
    {
        get
        {
            lock (_blobGate)
            {
                return [.. _blobs];
            }
        }
    }

    /// <summary>The blobs sealed since <paramref name="sealedBefore"/>, and the count now.</summary>
    /// <remarks>
    /// One lock acquisition for both, because taking the count and the tail
    /// separately would let an upload land between them and attribute a blob to
    /// the wrong call.
    /// </remarks>
    private List<ArchivedBlob> BlobsSealedSince(int sealedBefore)
    {
        lock (_blobGate)
        {
            return [.. _blobs.Skip(sealedBefore)];
        }
    }

    private int SealedBlobCount()
    {
        lock (_blobGate)
        {
            return _blobs.Count;
        }
    }

    /// <summary>
    /// Whether an existing segment record may be referenced instead of written
    /// again (09 §5–§6; NFR-PERF-010; FR-DED-002).
    /// </summary>
    /// <remarks>
    /// The predicate answers with the index <em>and</em> the configured trust
    /// domain, so under the default it may perform a read before saying yes
    /// (<see cref="DedupTrustGate"/>). It is called from the concurrent stage
    /// on several threads at once and owns whatever serialisation its state
    /// needs — the session no longer holds a lock across it, because a lock
    /// held across a verification fetch would serialise the pipeline behind
    /// the network.
    /// </remarks>
    private ValueTask<bool> MayReuseSegmentAsync(ObjectId objectId, CancellationToken cancellationToken) =>
        _mayReuseSegment is null
            ? ValueTask.FromResult(false)
            : _mayReuseSegment(objectId, cancellationToken);

    /// <summary>
    /// Archives one file as a new version, comparing against
    /// <paramref name="priorVersion"/> exactly as
    /// <see cref="FileArchiver.ArchiveAsync(Stream, ArchiveResult?, CancellationToken)"/>
    /// documents. The returned result's <see cref="ArchiveResult.Blobs"/>
    /// holds only the blobs sealed <em>during this call</em> — a blob still
    /// open when the call returns is attributed to the call that seals it;
    /// <see cref="Blobs"/> aggregates the session.
    /// </summary>
    public ValueTask<ArchiveResult> ArchiveFileAsync(
        Stream source, ArchiveResult? priorVersion, CancellationToken cancellationToken) =>
        ArchiveFileAsync(source, priorVersion, tally: null, cancellationToken);

    /// <summary>
    /// Archives one file as <see cref="ArchiveFileAsync(Stream, ArchiveResult?, CancellationToken)"/>
    /// does, its segments counting against <paramref name="tally"/>: the
    /// share of <see cref="BackedUp"/> its walk began for it (ADR-0229 §6).
    /// </summary>
    internal ValueTask<ArchiveResult> ArchiveFileAsync(
        Stream source, ArchiveResult? priorVersion, FileTally? tally, CancellationToken cancellationToken) =>
        ArchiveFileAsync(source, priorVersion, tally, inFlight: false, cancellationToken);

    /// <summary>
    /// Archives one file as <see cref="ArchiveFileAsync(Stream, ArchiveResult?, FileTally?, CancellationToken)"/>
    /// does. One of the walk's files in flight (<paramref name="inFlight"/>) is
    /// read as the one segment it can be, into buffers of the small-file
    /// bound, and refused with <see cref="SmallFileGrewException"/> if it
    /// reads longer (ADR-0229 §7).
    /// </summary>
    internal async ValueTask<ArchiveResult> ArchiveFileAsync(
        Stream source, ArchiveResult? priorVersion, FileTally? tally, bool inFlight, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(source);

        var usesCdc = _policy.SegmentationProfile == SegmentationProfile.CdcV1;

        // The reuse key (09 §5): content identifier + logical length +
        // segmentation profile + segmentation parameters, all matching.
        var comparable = priorVersion is not null &&
            priorVersion.SegmentationProfile == _policy.SegmentationProfile &&
            (usesCdc
                ? priorVersion.CdcParameters == _policy.CdcParameters
                : priorVersion.SegmentSize == _policy.SegmentSize);

        // cdc-v1 compares by content across the whole prior version — an
        // insertion shifts positions but not content (09 §3.2, §6).
        Dictionary<ContentId, (ObjectId ObjectId, long Length)>? priorByContent = null;
        if (comparable && usesCdc)
        {
            priorByContent = new Dictionary<ContentId, (ObjectId, long)>(priorVersion!.SegmentReferences.Count);
            for (var i = 0; i < priorVersion.SegmentReferences.Count; i++)
            {
                priorByContent.TryAdd(
                    priorVersion.SegmentContentIds[i],
                    (priorVersion.SegmentReferences[i].ObjectId, priorVersion.SegmentReferences[i].LogicalLength));
            }
        }

        var references = NewReferences();
        var contentIds = NewContentIds();
        var file = new FileInFlight(tally, inFlight);
        var sealedBefore = SealedBlobCount();
        using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // The carry is one of the session's segment buffers, so it is made once
        // a session rather than once a file, and zeroed with them at disposal.
        // Only this method reads through the reader, so it is returned once
        // the last segment is read. A file in flight has no carry: it is one
        // segment or none.
        var carry = usesCdc && !inFlight ? RentBuffer() : null;
        ISegmentReader segmentReader = inFlight
            ? new InFlightSegmentReader(source, _policy.ShortestSegmentBytes)
            : usesCdc
                ? new CdcSegmentReader(source, _policy.CdcParameters!.Value, carry)
                : new FixedSegmentReader(source, _policy.SegmentSize);

        var logicalLength = 0L;
        var reuse = new ReuseContext(priorByContent, comparable && !usesCdc ? priorVersion : null);

        // The first two segments are read before anything is staged. The staged
        // pipeline overlaps one segment's preparation with the append of the
        // one before (ADR-0029 §1), and a file of one segment or none has
        // nothing to overlap: its segment is prepared and appended on this
        // task, through the same stages in the same order (Amendment 12).
        (SegmentDescriptor Segment, byte[] Plaintext)? first = null;
        (SegmentDescriptor Segment, byte[] Plaintext)? second = null;
        try
        {
            first = await ReadSegmentAsync(segmentReader, inFlight, cancellationToken).ConfigureAwait(false);
            if (first is not null)
            {
                second = await ReadSegmentAsync(segmentReader, inFlight, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (first is { } read)
            {
                ReturnBuffer(read.Plaintext);
            }

            if (carry is not null)
            {
                ReturnBuffer(carry);
            }

            throw;
        }

        if (second is not { } next)
        {
            if (carry is not null)
            {
                ReturnBuffer(carry);
            }

            if (first is { } only)
            {
                logicalLength = only.Segment.Offset + only.Segment.Length;
                var segment = await PrepareSegmentAsync(only.Segment, only.Plaintext, reuse, staged: false, cancellationToken)
                    .ConfigureAwait(false);
                try
                {
                    await HashAndAppendAsync(segment, wholeFile, references, contentIds, file, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    ReturnBuffer(segment.Plaintext);
                    if (segment.Compressed is not null)
                    {
                        ReturnBuffer(segment.Compressed);
                    }
                }
            }

            await AwaitClaimantsAsync(file, cancellationToken).ConfigureAwait(false);
            return Archived();
        }

        // The staged pipeline (ADR-0029 §1). Each entry is a segment already in
        // flight; the channel's FIFO order is the reorder buffer, so the barrier
        // below sees segments in the order the reader produced them without
        // having to reconstruct that order. Capacity bounds how many are in
        // flight, and with it the memory NFR-PERF-001 bounds — the +1 is the
        // slack the upload channel's comment explains.
        var prepared = Channel.CreateBounded<Task<PreparedSegment>>(
            new BoundedChannelOptions(_policy.Concurrency + 1)
            {
                SingleReader = true,
                SingleWriter = true,
            });

        // The barrier runs on its own task and is the only thread that feeds
        // the whole-file hash and appends this file's segments, in order,
        // while the file is staged; an unstaged file's own task does instead.
        // The blob writer and what is behind it are shared with every file in
        // flight, and each append takes them under _appending (ADR-0229 §4).
        Interlocked.Increment(ref _filesStaged);
        var barrier = Task.Run(
            () => DrainPreparedAsync(prepared.Reader, references, contentIds, file, wholeFile, cancellationToken),
            CancellationToken.None);

        // The second segment's buffer is this method's to return until a
        // preparation is started on it, which then owns it.
        byte[]? unstaged = next.Plaintext;
        try
        {
            await prepared.Writer.WriteAsync(
                PrepareSegmentAsync(first!.Value.Segment, first.Value.Plaintext, reuse, staged: true, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            unstaged = null;
            await prepared.Writer.WriteAsync(
                PrepareSegmentAsync(next.Segment, next.Plaintext, reuse, staged: true, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            logicalLength = next.Segment.Offset + next.Segment.Length;

            while (await ReadSegmentAsync(segmentReader, inFlight, cancellationToken).ConfigureAwait(false) is { } read)
            {
                logicalLength = read.Segment.Offset + read.Segment.Length;
                await prepared.Writer.WriteAsync(
                    PrepareSegmentAsync(read.Segment, read.Plaintext, reuse, staged: true, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }

            prepared.Writer.TryComplete();
        }
        catch (Exception exception)
        {
            prepared.Writer.TryComplete(exception);
        }
        finally
        {
            if (unstaged is not null)
            {
                ReturnBuffer(unstaged);
            }

            if (carry is not null)
            {
                ReturnBuffer(carry);
            }
        }

        // Always awaited, including when the producer failed: the barrier owns
        // returning every rented buffer, so abandoning it would leak them.
        await barrier.ConfigureAwait(false);
        await AwaitClaimantsAsync(file, cancellationToken).ConfigureAwait(false);

        return Archived();

        ArchiveResult Archived()
        {
            var hash = new byte[32];
            wholeFile.GetHashAndReset(hash);

            return new ArchiveResult(
                references,
                contentIds,
                BlobsSealedSince(sealedBefore),
                logicalLength,
                hash,
                _policy.SegmentationProfile,
                _policy.SegmentSize,
                _policy.CdcParameters);
        }
    }

    /// <summary>
    /// The reader's next segment, in a buffer rented for it, or null at the
    /// end of the source.
    /// </summary>
    /// <remarks>
    /// Rented per segment, not per session: the reader fills the head of
    /// whatever buffer it is given, so one shared buffer would be overwritten
    /// by the next read while a segment before it was still being prepared.
    /// </remarks>
    private async ValueTask<(SegmentDescriptor Segment, byte[] Plaintext)?> ReadSegmentAsync(
        ISegmentReader reader, bool inFlight, CancellationToken cancellationToken)
    {
        var plaintext = RentBuffer(inFlight);
        SegmentDescriptor? read;
        try
        {
            read = await reader.ReadNextAsync(plaintext, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ReturnBuffer(plaintext);
            throw;
        }

        if (read is not { } segment)
        {
            ReturnBuffer(plaintext);
            return null;
        }

        EngineDiagnostics.ArchiveBytesLogical.Add(segment.Length);
        return (segment, plaintext);
    }

    /// <summary>What a segment can be compared against for reuse (09 §6).</summary>
    /// <remarks>
    /// Both members are read-only for the file's duration, which is what lets
    /// the reuse tests run in the concurrent stage: they need the content id,
    /// and the content id is what moved off the serial path.
    /// </remarks>
    private readonly record struct ReuseContext(
        Dictionary<ContentId, (ObjectId ObjectId, long Length)>? ByContent,
        ArchiveResult? Positional);

    /// <summary>
    /// A segment carried from the concurrent stage to the ordered barrier.
    /// </summary>
    /// <remarks>
    /// It owns its rented buffers. The barrier returns them once it has either
    /// appended the record or decided there is none to append — no other path
    /// may return them, or one segment's buffer would be handed out while
    /// another still held a span into it.
    /// </remarks>
    private sealed record PreparedSegment(
        long Offset,
        int Length,
        ContentId ContentId,
        ObjectId ObjectId,
        byte[] Plaintext,
        byte[]? Compressed,
        int PayloadLength,
        CompressionProfile Profile,
        bool NeedsRecord,
        bool AwaitsClaimant = false);

    /// <summary>
    /// What one file in flight carries through its appends: its share of the
    /// progress count (ADR-0229 §6), and the segments it reused from claims
    /// another file had not yet appended (§5).
    /// </summary>
    /// <remarks>Its list is added to by the file's own barrier alone, and read once that is done.</remarks>
    private sealed class FileInFlight(FileTally? tally, bool inFlight = false)
    {
        public FileTally? Tally { get; } = tally;

        /// <summary>Whether it is one of the walk's files in flight, whose buffers are of the small-file bound.</summary>
        public bool InFlight { get; } = inFlight;

        public List<ObjectId>? Awaited { get; private set; }

        public void Await(ObjectId objectId) => (Awaited ??= []).Add(objectId);
    }

    /// <summary>
    /// The concurrent stage: content id, reuse, object id, dedup reservation and
    /// compression. Everything here may run on any thread and in any order.
    /// </summary>
    private async Task<PreparedSegment> PrepareSegmentAsync(
        SegmentDescriptor segment, byte[] plaintext, ReuseContext reuse, bool staged, CancellationToken cancellationToken)
    {
        // Staged, yield first so the producer is not the thread that does this
        // work — otherwise the pipeline is a channel with a serial loop behind
        // it. Unstaged, the caller waits for this and nothing else runs beside.
        if (staged)
        {
            await Task.Yield();
        }

        ObjectId? claimed = null;
        try
        {
            var contentId = ContentHasher.Hash(plaintext.AsSpan(0, segment.Length));

            // Content-based reuse (09 §6, cdc-v1): the same bytes anywhere in
            // the prior version need no new record.
            if (reuse.ByContent is not null &&
                reuse.ByContent.TryGetValue(contentId, out var prior) &&
                prior.Length == segment.Length)
            {
                return Reused(segment, plaintext, contentId, prior.ObjectId);
            }

            // Positional reuse (09 §6, fixed-v1): identical content at the same
            // position of the prior version needs no new record.
            if (reuse.Positional is { } positional &&
                segment.Index < positional.SegmentReferences.Count &&
                positional.SegmentReferences[(int)segment.Index].LogicalLength == segment.Length &&
                positional.SegmentContentIds[(int)segment.Index] == contentId)
            {
                return Reused(
                    segment, plaintext, contentId, positional.SegmentReferences[(int)segment.Index].ObjectId);
            }

            var objectId = _objectIdDeriver.Derive(ObjectType.SegmentRecord, contentId);

            // Segment reuse by object identifier (09 §6; NFR-PERF-010). The
            // in-session half is a reservation: whoever claims the id writes the
            // record, and anyone else with the same content is reused. Claiming
            // before compressing is what keeps the record count deterministic
            // when two identical segments are in flight at once.
            if (await MayReuseSegmentAsync(objectId, cancellationToken).ConfigureAwait(false))
            {
                return Reused(segment, plaintext, contentId, objectId);
            }

            if (!_written.TryClaim(objectId, out var pending))
            {
                return Reused(segment, plaintext, contentId, objectId, awaitsClaimant: pending);
            }

            claimed = objectId;
            var codec = RentCodec();
            byte[]? compressed = null;
            var payloadLength = segment.Length;
            var profile = CompressionProfile.None;

            try
            {
                if (codec is not null)
                {
                    var destination = RentBufferLike(plaintext);
                    if (codec.TryCompressForStorage(
                            plaintext.AsSpan(0, segment.Length),
                            _policy.Compression.ThresholdPermille,
                            destination,
                            out var written))
                    {
                        compressed = destination;
                        payloadLength = written;
                        profile = CompressionProfile.ZstdV1;
                    }
                    else
                    {
                        ReturnBuffer(destination);
                    }
                }
            }
            finally
            {
                ReturnCodec(codec);
            }

            return new PreparedSegment(
                segment.Offset,
                segment.Length,
                contentId,
                objectId,
                plaintext,
                compressed,
                payloadLength,
                profile,
                NeedsRecord: true);
        }
        catch
        {
            // The buffer belongs to this method once it is handed over, so a
            // failure here returns it rather than leaving it to a barrier that
            // will never see this item; and so does the claim.
            if (claimed is { } unwritten)
            {
                ReleaseClaim(unwritten);
            }

            ReturnBuffer(plaintext);
            throw;
        }
    }

    private static PreparedSegment Reused(
        SegmentDescriptor segment, byte[] plaintext, ContentId contentId, ObjectId objectId, bool awaitsClaimant = false)
    {
        EngineDiagnostics.ArchiveSegments.Add(1, new KeyValuePair<string, object?>("reused", "true"));

        return new PreparedSegment(
            segment.Offset,
            segment.Length,
            contentId,
            objectId,
            plaintext,
            Compressed: null,
            PayloadLength: 0,
            CompressionProfile.None,
            NeedsRecord: false,
            awaitsClaimant);
    }

    /// <summary>
    /// The ordered barrier (ADR-0029 §1): assign ordinal, encrypt, append,
    /// digest — strictly in the order the reader produced the segments.
    /// </summary>
    /// <remarks>
    /// Single-threaded within the file, which is what keeps its segments in
    /// order. <see cref="BlobWriter.AppendRecordAsync"/> takes its ordinal
    /// from the record count and is not re-entrant; the ordinal is the AEAD
    /// nonce, so two callers racing to one ordinal is the failure specification
    /// 05 §6.1 calls catastrophic. Across the files in flight, that and the
    /// upload channel's <c>SingleWriter</c> rest on <see cref="_appending"/>,
    /// which each record's append takes (ADR-0229 §4).
    /// </remarks>
    private async Task DrainPreparedAsync(
        ChannelReader<Task<PreparedSegment>> reader,
        SpooledList<SegmentReference> references,
        SpooledList<ContentId> contentIds,
        FileInFlight file,
        IncrementalHash wholeFile,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;

        await foreach (var pending in reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            PreparedSegment segment;
            try
            {
                segment = await pending.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Keep draining. The producer blocks on a full channel, so
                // abandoning the loop here would deadlock it, and every item
                // still queued is holding rented buffers.
                failure ??= exception;
                continue;
            }

            try
            {
                if (failure is null)
                {
                    await HashAndAppendAsync(segment, wholeFile, references, contentIds, file, cancellationToken)
                        .ConfigureAwait(false);
                }
                else if (segment.NeedsRecord)
                {
                    // Claimed by its preparation, and never to be appended:
                    // the file has failed (ADR-0229 §5).
                    ReleaseClaim(segment.ObjectId);
                }
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
            finally
            {
                ReturnBuffer(segment.Plaintext);
                if (segment.Compressed is not null)
                {
                    ReturnBuffer(segment.Compressed);
                }
            }
        }

        if (failure is not null)
        {
            throw failure;
        }
    }

    /// <summary>
    /// Feeds a segment to the whole-file hash, then appends it.
    /// </summary>
    /// <remarks>
    /// The whole-file hash covers the file in order, reused segments too, so it
    /// is fed here and nowhere else. It is the barrier's rather than the
    /// reader's so that it runs beside the reader's scan, cdc-v1's serial
    /// floor, not after it. A segment of
    /// <see cref="BlobWriter.HashesInParallelFrom"/> or more that needs a
    /// record is hashed beside its append. Both only read its buffers, and the
    /// hash has finished when this returns. So the hash takes one segment at a
    /// time, in order, and has let go of a segment's buffers before the
    /// barrier returns them.
    /// </remarks>
    private async ValueTask HashAndAppendAsync(
        PreparedSegment segment,
        IncrementalHash wholeFile,
        SpooledList<SegmentReference> references,
        SpooledList<ContentId> contentIds,
        FileInFlight file,
        CancellationToken cancellationToken)
    {
        var plaintext = segment.Plaintext.AsMemory(0, segment.Length);
        if (!segment.NeedsRecord || segment.Length < BlobWriter.HashesInParallelFrom)
        {
            wholeFile.AppendData(plaintext.Span);
            await AppendPreparedAsync(segment, references, contentIds, file, cancellationToken).ConfigureAwait(false);
            return;
        }

        var hashed = Task.Run(() => wholeFile.AppendData(plaintext.Span), CancellationToken.None);
        try
        {
            await AppendPreparedAsync(segment, references, contentIds, file, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await hashed.ConfigureAwait(false);
        }
    }

    private async ValueTask AppendPreparedAsync(
        PreparedSegment segment,
        SpooledList<SegmentReference> references,
        SpooledList<ContentId> contentIds,
        FileInFlight file,
        CancellationToken cancellationToken)
    {
        if (segment.NeedsRecord)
        {
            var payload = segment.Compressed is null
                ? segment.Plaintext.AsMemory(0, segment.Length)
                : segment.Compressed.AsMemory(0, segment.PayloadLength);

            await AppendToBlobAsync(
                segment.ObjectId, segment.Profile, segment.Length, payload, file.Tally, segment.Length, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            BackedUp.SegmentReused(file.Tally, segment.ObjectId, segment.Length, ClaimantPending(segment.ObjectId));
            if (segment.AwaitsClaimant)
            {
                file.Await(segment.ObjectId);
            }
        }

        references.Add(new SegmentReference(segment.Offset, segment.Length, segment.ObjectId));
        contentIds.Add(segment.ContentId);
    }

    /// <summary>The policy this session archives under.</summary>
    internal CapturePolicy Policy => _policy;

    /// <summary>Whether <paramref name="objectId"/> is claimed by a file of this session and not yet appended.</summary>
    internal bool ClaimantPending(ObjectId objectId) => _written.ClaimantPending(objectId);

    /// <summary>A file's references as it is archived, a chunk at a time in memory (ADR-0201 Amendment 3).</summary>
    private SpooledList<SegmentReference> NewReferences() =>
        new(chunk => Spill().AppendReferences(chunk), ReferencesHeldPerFile);

    /// <summary>A file's content identifiers as it is archived, a chunk at a time in memory.</summary>
    private SpooledList<ContentId> NewContentIds() =>
        new(chunk => Spill().AppendContentIds(chunk), ReferencesHeldPerFile);

    /// <summary>
    /// The access times the trees a tree snapshot's walk writes state, a chunk
    /// at a time in memory (ADR-0201 Amendment 7).
    /// </summary>
    internal SpooledList<(ObjectId TreeId, ulong AccessedAt)> NewAccessTimes() =>
        new(chunk => Spill().AppendAccessTimes(chunk), TreesHeldPerWalk);

    /// <summary>A file's holes as it is archived sparse, a chunk at a time in memory (ADR-0201 Amendment 6).</summary>
    private SpooledList<SparseExtent> NewHoles() =>
        new(chunk => Spill().AppendHoles(chunk), ReferencesHeldPerFile);

    /// <summary>
    /// The catalogue facts of the files a tree snapshot has captured in this
    /// session, which wait in its spool until the snapshot publishes
    /// (ADR-0201 Amendment 4). Readable while the session runs.
    /// </summary>
    internal CapturedFileLog CapturedFiles
    {
        get
        {
            var spill = Spill();
            lock (_blobGate)
            {
                return _capturedFiles ??= CapturedFileLog.Create(spill.CapturedFilesPath);
            }
        }
    }

    /// <summary>
    /// The entries of the folders a tree snapshot holds, which wait in this
    /// session's spool until the catalogue records them (ADR-0201 Amendment 5).
    /// </summary>
    internal CapturedFolderLog CapturedFolders
    {
        get
        {
            var spill = Spill();
            lock (_blobGate)
            {
                return _capturedFolders ??= CapturedFolderLog.Create(spill.CapturedFoldersPath);
            }
        }
    }

    /// <summary>
    /// The source-identity hints a tree snapshot owes, which wait in this
    /// session's spool until it publishes them (ADR-0201 Amendment 5).
    /// </summary>
    internal SpooledHintSet SourceIdentityHints
    {
        get
        {
            var spill = Spill();
            lock (_blobGate)
            {
                return _hints ??= SpooledHintSet.Create(spill.HintsPath);
            }
        }
    }

    /// <summary>
    /// Writes a metadata blob's record table to this session's spill and
    /// returns it as read back from there, as a data blob's is (ADR-0201
    /// Amendment 4): a tree snapshot's metadata blobs hold an entry for every
    /// manifest, one a file.
    /// </summary>
    internal IReadOnlyList<RecordTableEntry> SpillRecordTable(IReadOnlyList<RecordTableEntry> table) =>
        Spill().Append(table);

    private RecordTableSpill Spill()
    {
        lock (_blobGate)
        {
            return _recordTables ??= RecordTableSpill.Create(_spoolDirectory);
        }
    }

    /// <summary>The bytes of segment buffers this session has made, in both its pools.</summary>
    internal long SegmentBufferBytes => Interlocked.Read(ref _segmentBufferBytes);

    /// <summary>
    /// A buffer big enough for any segment this policy can produce, or, for a
    /// file in flight, for the one segment it can be (ADR-0229 §7).
    /// </summary>
    private byte[] RentBuffer(bool inFlight = false)
    {
        var small = inFlight && _policy.ShortestSegmentBytes < _policy.MaximumSegmentBytes;
        if ((small ? _smallBuffers : _buffers).TryTake(out var buffer))
        {
            return buffer;
        }

        var bytes = small ? _policy.ShortestSegmentBytes : _policy.MaximumSegmentBytes;
        Interlocked.Add(ref _segmentBufferBytes, bytes);
        return new byte[bytes];
    }

    /// <summary>A buffer for a compressed form of the plaintext held in <paramref name="plaintext"/>: as large, no larger.</summary>
    private byte[] RentBufferLike(byte[] plaintext) => RentBuffer(inFlight: plaintext.Length < _policy.MaximumSegmentBytes);

    /// <summary>
    /// Returns a segment buffer for reuse within this session.
    /// </summary>
    /// <remarks>
    /// Deliberately not cleared here. These buffers hold plaintext, and the
    /// session-long ones they replaced were zeroed on return because they went
    /// back to a pool other components draw from. This bag is private to one
    /// session and hands buffers back only to the same pipeline, so zeroing on
    /// every return would be an 8 MiB memset per segment that protects nothing.
    /// They are zeroed once, at disposal, before they become garbage.
    /// </remarks>
    private void ReturnBuffer(byte[] buffer) =>
        (buffer.Length == _policy.MaximumSegmentBytes ? _buffers : _smallBuffers).Add(buffer);

    private ZstdSegmentCodec? RentCodec() =>
        _policy.Compression.Profile != CompressionProfile.ZstdV1
            ? null
            : _codecs.TryTake(out var codec)
                ? codec
                : new ZstdSegmentCodec(_policy.Compression.ZstdLevel, _policy.MaximumSegmentBytes);

    private void ReturnCodec(ZstdSegmentCodec? codec)
    {
        if (codec is not null)
        {
            _codecs.Add(codec);
        }
    }

    /// <summary>
    /// Archives a sparse file: only the data runs between
    /// <paramref name="holes"/> are read and stored; the whole-file hash
    /// covers the materialised form, zeroes included (specification 06 §4.2),
    /// so the references plus the holes tile <c>[0, logical_length)</c>
    /// exactly as 06 §3.2 requires. Holes must be ascending,
    /// non-overlapping, and inside <c>[0, logicalLength)</c> — the scanner's
    /// contract; a violation falls back to dense archiving, because sparse
    /// capture is an optimisation and never a correctness input. A file with
    /// no hole is archived dense.
    /// </summary>
    public ValueTask<ArchiveResult> ArchiveSparseFileAsync(
        Stream source, IEnumerable<SparseExtent> holes, long logicalLength, CancellationToken cancellationToken) =>
        ArchiveSparseFileAsync(source, holes, logicalLength, tally: null, cancellationToken);

    /// <summary>
    /// Archives a sparse file as
    /// <see cref="ArchiveSparseFileAsync(Stream, IEnumerable{SparseExtent}, long, CancellationToken)"/>
    /// does, its segments counting against <paramref name="tally"/> (ADR-0229 §6).
    /// </summary>
    internal ValueTask<ArchiveResult> ArchiveSparseFileAsync(
        Stream source,
        IEnumerable<SparseExtent> holes,
        long logicalLength,
        FileTally? tally,
        CancellationToken cancellationToken) =>
        ArchiveSparseFileAsync(source, holes, logicalLength, tally, inFlight: false, cancellationToken);

    /// <summary>
    /// Archives a sparse file as
    /// <see cref="ArchiveSparseFileAsync(Stream, IEnumerable{SparseExtent}, long, FileTally?, CancellationToken)"/>
    /// does. One of the walk's files in flight (<paramref name="inFlight"/>)
    /// reads each data run as the one segment it can be, into buffers of the
    /// small-file bound, and is refused with
    /// <see cref="SmallFileGrewException"/> if it is longer than the bound as
    /// it opens or as it is read (ADR-0229 §7).
    /// </summary>
    internal async ValueTask<ArchiveResult> ArchiveSparseFileAsync(
        Stream source,
        IEnumerable<SparseExtent> holes,
        long logicalLength,
        FileTally? tally,
        bool inFlight,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(holes);

        // Before the first hole is asked for or anything is claimed.
        if (inFlight && logicalLength > _policy.ShortestSegmentBytes)
        {
            throw new SmallFileGrewException(_policy.ShortestSegmentBytes);
        }

        // Taken one at a time as the file is read, and kept as its references
        // are, a chunk in memory and the rest in the spool (ADR-0201
        // Amendment 6), so the file's holes are never one list here. Each is
        // held to the contract as it comes; one that breaks it sends the file
        // back to be archived dense, from its start, as a malformed list
        // always did. What the sparse attempt stored is referenced by nothing,
        // and a collection takes it.
        using var given = holes.GetEnumerator();
        var kept = NewHoles();
        ulong previousEnd = 0;
        SparseExtent? next = null;
        bool Advance()
        {
            next = null;
            if (!given.MoveNext())
            {
                return true;
            }

            var hole = given.Current;
            if (!HoleFollows(hole, previousEnd, logicalLength))
            {
                return false;
            }

            previousEnd = hole.Offset + hole.Length;
            next = hole;
            return true;
        }

        if (!Advance() || next is null)
        {
            // None at all, or a first that breaks the contract.
            return await ArchiveDenseFromStartAsync(source, tally, inFlight, cancellationToken).ConfigureAwait(false);
        }

        var references = NewReferences();
        var contentIds = NewContentIds();
        var file = new FileInFlight(tally, inFlight);
        var sealedBefore = SealedBlobCount();
        using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        long position = 0;
        var malformed = false;

        // One rental for the call. This path is serial by nature — a run's
        // segments are read and appended one at a time — so nothing else can be
        // holding a span into the buffer when the next read fills it. Each run's
        // reader carries in the same carry, the one before it being done.
        var segmentBuffer = RentBuffer(inFlight);
        var carry = _policy.SegmentationProfile == SegmentationProfile.CdcV1 && !inFlight ? RentBuffer() : null;
        try
        {
        while (position < logicalLength)
        {
            if (next is { } hole && (long)hole.Offset == position)
            {
                // A hole: zeroes into the hash, nothing into storage.
                var remaining = (long)hole.Length;
                while (remaining > 0)
                {
                    var block = (int)Math.Min(remaining, ZeroBlock.Length);
                    wholeFile.AppendData(ZeroBlock.AsSpan(0, block));
                    remaining -= block;
                }

                kept.Add(hole);
                position += (long)hole.Length;
                if (!Advance())
                {
                    malformed = true;
                    break;
                }

                continue;
            }

            var runEnd = next is { } following ? (long)following.Offset : logicalLength;
            source.Seek(position, SeekOrigin.Begin);
            var run = new BoundedReadStream(source, runEnd - position);

            ISegmentReader segmentReader = inFlight
                ? new InFlightSegmentReader(run, _policy.ShortestSegmentBytes)
                : _policy.SegmentationProfile == SegmentationProfile.CdcV1
                    ? new CdcSegmentReader(run, _policy.CdcParameters!.Value, carry)
                    : new FixedSegmentReader(run, _policy.SegmentSize);

            while (await segmentReader.ReadNextAsync(segmentBuffer, cancellationToken).ConfigureAwait(false) is { } segment)
            {
                var plaintext = segmentBuffer.AsMemory(0, segment.Length);
                var contentId = ContentHasher.Hash(plaintext.Span);
                wholeFile.AppendData(plaintext.Span);

                var objectId = await AppendSegmentRecordAsync(contentId, plaintext, planned: true, file, cancellationToken)
                    .ConfigureAwait(false);
                references.Add(new SegmentReference(position + segment.Offset, segment.Length, objectId));
                contentIds.Add(contentId);
            }

            position = runEnd;
        }
        }
        finally
        {
            ReturnBuffer(segmentBuffer);
            if (carry is not null)
            {
                ReturnBuffer(carry);
            }
        }

        if (malformed)
        {
            return await ArchiveDenseFromStartAsync(source, tally, inFlight, cancellationToken).ConfigureAwait(false);
        }

        await AwaitClaimantsAsync(file, cancellationToken).ConfigureAwait(false);
        var hash = new byte[32];
        wholeFile.GetHashAndReset(hash);

        return new ArchiveResult(
            references,
            contentIds,
            BlobsSealedSince(sealedBefore),
            logicalLength,
            hash,
            _policy.SegmentationProfile,
            _policy.SegmentSize,
            _policy.CdcParameters,
            kept);
    }

    /// <summary>
    /// Archives a stream that must fit in exactly one segment — the v1
    /// bound for alternate data streams (ADR-0026 §Decision 5). Returns
    /// null when the content exceeds one segment; the caller records error
    /// reason 6 naming the stream, never a truncated copy.
    /// </summary>
    public async ValueTask<SingleSegmentRecord?> TryArchiveSingleSegmentAsync(
        Stream source, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(source);

        var segmentBuffer = RentBuffer();
        try
        {
            var length = 0;
            int read;
            while (length < _policy.MaximumSegmentBytes &&
                   (read = await source.ReadAsync(
                       segmentBuffer.AsMemory(length, _policy.MaximumSegmentBytes - length), cancellationToken)
                       .ConfigureAwait(false)) > 0)
            {
                length += read;
            }

            // Anything left beyond the segment bound means "does not fit".
            var probe = new byte[1];
            if (await source.ReadAsync(probe, cancellationToken).ConfigureAwait(false) > 0)
            {
                return null;
            }

            var plaintext = segmentBuffer.AsMemory(0, length);
            var contentId = ContentHasher.Hash(plaintext.Span);
            // An alternate stream is not in the plan, which counts each
            // file's main content.
            // An alternate stream is not in the plan, so it has no share of
            // the count.
            var file = new FileInFlight(tally: null);
            var objectId = await AppendSegmentRecordAsync(contentId, plaintext, planned: false, file, cancellationToken)
                .ConfigureAwait(false);
            await AwaitClaimantsAsync(file, cancellationToken).ConfigureAwait(false);
            return new SingleSegmentRecord(objectId, contentId, (ulong)length);
        }
        finally
        {
            ReturnBuffer(segmentBuffer);
        }
    }

    /// <summary>
    /// Seals the open blob, if any, and waits for every queued upload to be
    /// acknowledged (specification 05 §5: job completion seals).
    /// </summary>
    /// <param name="cancellationToken">Cancels the seal.</param>
    /// <returns>A task that completes when every blob is durable.</returns>
    /// <remarks>
    /// This is the drain barrier ADR-0029 §2 requires. Publication step 6 may
    /// not name a blob in an index delta until that blob is durable, so "every
    /// upload acknowledged" has to be a point in time — and this is it.
    /// </remarks>
    public async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        await _appending.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_writer is not null)
            {
                await SealAndQueueAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _appending.Release();
        }

        await DrainUploadsAsync().ConfigureAwait(false);
    }

    private async ValueTask DrainUploadsAsync()
    {
        _uploads.Writer.TryComplete();
        try
        {
            await Task.WhenAll(_uploadWorkers).ConfigureAwait(false);
        }
        catch
        {
            // Task.WhenAll surfaces one exception; the rest are on the tasks.
            // Rethrowing the first is right here — an upload failure fails the
            // job, and the others are the same story told twice.
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="exception"/> is what a blob upload failed
    /// with. It surfaces through whichever capture next hands the session a
    /// blob, and is the store's failure, never that file's (ADR-0046
    /// Amendment 3).
    /// </summary>
    public bool IsUploadFailure(Exception exception) => _uploadFailures.ContainsKey(exception);

    private async Task UploadWorkerAsync()
    {
        try
        {
            await foreach (var sealedBlob in _uploads.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await UploadAsync(sealedBlob).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _uploadFailures.TryAdd(exception, 0);

            // A dead worker must not leave the producer parked. Without this the
            // failing worker simply stops reading: once every worker has gone the
            // same way and the bounded channel is full, SealAndQueueAsync blocks
            // in WriteAsync for ever, because nothing left alive will ever
            // complete the channel it is waiting on.
            //
            // Completing without an error is deliberate. Completing *with* one
            // makes every healthy sibling throw ChannelClosedException wrapping
            // it, and then the drain reports whichever wrapper it reaches first
            // instead of the upload that actually broke. The cause stays on this
            // task, which is where DrainUploadsAsync looks for it.
            _uploads.Writer.TryComplete();
            throw;
        }
    }

    private async ValueTask UploadAsync(SealedBlob sealedBlob)
    {
        await using (sealedBlob.ConfigureAwait(false))
        {
            // The sealed bytes on disk and the checkpoint gone, before anything
            // can put them (05 §6).
            sealedBlob.EnsureDurable();

            var storeBlobKey = _storeKeyDeriver.Derive(sealedBlob.BlobId);
            var storeKey = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, storeBlobKey);

            // 08 §3.1: no blob is uploaded before an unretired intent naming
            // it is durable. With several uploads in flight this is enforced
            // per blob rather than per job — which is what ADR-0029 §2 requires
            // and why the intent scope had to become safe for concurrent use.
            if (_intentScope is not null)
            {
                await _intentScope.EnsureCoveredAsync(sealedBlob.BlobId, CancellationToken.None).ConfigureAwait(false);
            }

            var put = await _store.PutAsync(
                storeKey, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, CancellationToken.None)
                .ConfigureAwait(false);

            if (put.Outcome == PutOutcome.PreconditionFailed)
            {
                throw new IOException(Strings.FormatPreparedSegment_StoreRefusedBlobWithFailed(storeKey));
            }

            // 05 §5.1: the only re-put a writer may treat as success is a
            // byte-identical one. This blob's identifier was freshly
            // allocated, so an existing object under its key means the
            // sequence state regressed and another run's bytes are there;
            // an index delta published over them would commit a snapshot
            // that cannot be restored.
            if (put.Outcome == PutOutcome.AlreadyExists &&
                !await SealedBlobReadback.MatchesAsync(_store, storeKey, sealedBlob, CancellationToken.None).ConfigureAwait(false))
            {
                throw new IOException(Strings.FormatBlobUpload_StoreHeldDifferentBytesUnder(storeKey));
            }

            // ADR-0022 §Decision 7 case 4 is now satisfied — the blob is
            // durable and a durable intent names it — so its counter has its
            // accounting object and owes no void delta to any later run.
            // Without a scope the case never becomes true, and the counter's
            // fate stays with the caller who chose to upload uncovered.
            if (_intentScope is not null)
            {
                _counters.MarkAccounted(sealedBlob.BlobCounter);
            }

            EngineDiagnostics.BlobsSealed.Add(1, new KeyValuePair<string, object?>("class", "data"));
            EngineDiagnostics.BlobFillFraction.Record(
                sealedBlob.Length / (double)_policy.BlobWriteProfile.TargetSizeBytes);

            var recordTables = Spill();
            var archived = new ArchivedBlob(
                sealedBlob.BlobId,
                storeBlobKey,
                storeKey,
                sealedBlob.Digest,
                sealedBlob.MerkleRoot,
                sealedBlob.RecordTable.Count,
                sealedBlob.Length,
                recordTables.Append(sealedBlob.RecordTable));

            // The blob is durable, so its records can leave memory for the
            // spool; a later duplicate finds them there.
            _written.Retire(sealedBlob.RecordTable, recordTables.WrittenSetPath);

            lock (_blobGate)
            {
                // Order here is incidental (ADR-0029 §1): the index entry list
                // is built from these and validated on content, not sequence.
                _blobs.Add(archived);
            }

            BackedUp.BlobAcknowledged(sealedBlob.BlobId);
        }
    }

    /// <summary>
    /// Appends one segment serially — the sparse and single-segment paths,
    /// which produce at most one segment at a time and so have nothing to
    /// overlap. It runs the same stages as the pipeline, in the same order,
    /// without the staging.
    /// </summary>
    private async ValueTask<ObjectId> AppendSegmentRecordAsync(
        ContentId contentId,
        ReadOnlyMemory<byte> plaintext,
        bool planned,
        FileInFlight file,
        CancellationToken cancellationToken)
    {
        var objectId = _objectIdDeriver.Derive(ObjectType.SegmentRecord, contentId);
        var plannedLength = planned ? plaintext.Length : 0;

        // Segment reuse by object identifier (specification 09 §6;
        // NFR-PERF-010): equal content derives an equal identifier, and an
        // identifier the index already locates — or this session already
        // claimed — needs no new record. Keyed on the object id so the test
        // survives a catalogue rebuild.
        var pending = false;
        if (await MayReuseSegmentAsync(objectId, cancellationToken).ConfigureAwait(false) ||
            !_written.TryClaim(objectId, out pending))
        {
            if (pending)
            {
                file.Await(objectId);
            }

            BackedUp.SegmentReused(file.Tally, objectId, plannedLength, ClaimantPending(objectId));
            EngineDiagnostics.ArchiveSegments.Add(1, new KeyValuePair<string, object?>("reused", "true"));
            return objectId;
        }

        var codec = RentCodec();
        byte[]? compressed = null;
        var payload = plaintext;
        var profile = CompressionProfile.None;

        try
        {
            if (codec is not null)
            {
                var destination = RentBuffer(file.InFlight);
                if (codec.TryCompressForStorage(
                        plaintext.Span, _policy.Compression.ThresholdPermille, destination, out var written))
                {
                    compressed = destination;
                    payload = destination.AsMemory(0, written);
                    profile = CompressionProfile.ZstdV1;
                }
                else
                {
                    ReturnBuffer(destination);
                }
            }

            ReturnCodec(codec);
            codec = null;

            await AppendToBlobAsync(objectId, profile, plaintext.Length, payload, file.Tally, plannedLength, cancellationToken)
                .ConfigureAwait(false);
            return objectId;
        }
        catch
        {
            ReleaseClaim(objectId);
            throw;
        }
        finally
        {
            ReturnCodec(codec);
            if (compressed is not null)
            {
                ReturnBuffer(compressed);
            }
        }
    }

    /// <summary>
    /// Lets go of a claim its file will never append, and counts what was
    /// waiting on it where the file ended (ADR-0229 §5).
    /// </summary>
    private void ReleaseClaim(ObjectId objectId)
    {
        if (_written.Release(objectId))
        {
            BackedUp.ClaimReleased(objectId);
        }
    }

    /// <summary>
    /// Waits for each segment the file reused while another file had it
    /// claimed and not yet appended (ADR-0229 §5). It waits once the file's
    /// own appends are done, never inside one, so two files cannot wait on
    /// each other.
    /// </summary>
    /// <exception cref="ClaimantFailedException">A claimant let the segment go unwritten.</exception>
    private async ValueTask AwaitClaimantsAsync(FileInFlight file, CancellationToken cancellationToken)
    {
        if (file.Awaited is not { } awaited)
        {
            return;
        }

        foreach (var objectId in awaited)
        {
            if (!await _written.WhenSettledAsync(objectId).WaitAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new ClaimantFailedException(objectId);
            }
        }
    }

    /// <summary>
    /// Appends one segment's record to the open data blob, under
    /// <see cref="_appending"/>: the blob that cannot take it is sealed first,
    /// one is opened if none is, and the blob is sealed once it is full.
    /// </summary>
    /// <param name="objectId">The segment's object.</param>
    /// <param name="profile">How <paramref name="payload"/> is compressed.</param>
    /// <param name="plaintextLength">The segment's length.</param>
    /// <param name="payload">What the record carries.</param>
    /// <param name="tally">The file's share of the progress count, if the plan counts it.</param>
    /// <param name="countedLength">What progress counts the record as.</param>
    /// <param name="cancellationToken">Cancels the wait, the append and a seal.</param>
    private async ValueTask AppendToBlobAsync(
        ObjectId objectId,
        CompressionProfile profile,
        int plaintextLength,
        ReadOnlyMemory<byte> payload,
        FileTally? tally,
        long countedLength,
        CancellationToken cancellationToken)
    {
        try
        {
            await _appending.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ReleaseClaim(objectId);
            throw;
        }

        try
        {
            if (_writer is not null && !_writer.CanAppend(payload.Length))
            {
                await SealAndQueueAsync(cancellationToken).ConfigureAwait(false);
            }

            _writer ??= OpenWriter();

            await _writer.AppendRecordAsync(
                ObjectType.SegmentRecord,
                objectId,
                profile,
                (ulong)plaintextLength,
                payload,
                cancellationToken).ConfigureAwait(false);

            _written.MarkAppended(objectId);
            BackedUp.RecordAppended(tally, objectId, countedLength);
            EngineDiagnostics.ArchiveSegments.Add(1, new KeyValuePair<string, object?>("reused", "false"));
            EngineDiagnostics.ArchiveBytesStored.Add(payload.Length);

            if (_writer.ShouldSeal)
            {
                await SealAndQueueAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Released only while still a claim: a record appended before a
            // seal failed stays written.
            ReleaseClaim(objectId);
            throw;
        }
        finally
        {
            _appending.Release();
        }
    }

    /// <summary>
    /// Opens the blob to append to: the spool an interrupted run left behind
    /// if it can be resumed, otherwise a new blob.
    /// </summary>
    private BlobWriter OpenWriter()
    {
        var writer = OpenAnyWriter();

        // One buffer for every record of the session: its writers are
        // appended to one at a time, under _appending, and a record a segment
        // long is a large object the collector takes back only in a full
        // collection.
        writer.RecordBuffer = _recordBuffer;
        return writer;
    }

    private BlobWriter OpenAnyWriter()
    {
        BackedUp.BlobOpened();

        // Once per session, and only when a blob is actually wanted — a
        // session that archives nothing leaves the spool for the next one
        // rather than discarding work it never looked at.
        if (!_resumeAttempted)
        {
            _resumeAttempted = true;
            var resumed = TryResumeSpool();
            if (resumed is not null)
            {
                return resumed;
            }
        }

        var containerVersion = FormatVersions.ContainerVersion(_repositoryFormatVersion, dataClass: true);
        var sealingShares = SealingSharesFor(containerVersion);

        return _sealingPublicKey is null
            ? BlobWriter.Create(
                _repositoryId,
                _writerId,
                _generation,
                BlobClass.Data,
                _classKey,
                _counters.AllocateNext(),
                _policy.EncryptionProfile,
                _policy.BlobWriteProfile,
                _spoolDirectory,
                pinned: _pinned,
                logger: _logger,
                formatVersion: containerVersion,
                padRecords: FormatVersions.HasPaddedRecords(_repositoryFormatVersion))
            : BlobWriter.CreateSealed(
                _repositoryId,
                _writerId,
                _generation,
                _classKey,
                _sealingPublicKey,
                _counters.AllocateNext(),
                _policy.EncryptionProfile,
                _policy.BlobWriteProfile,
                _spoolDirectory,
                pinned: _pinned,
                logger: _logger,
                formatVersion: containerVersion,
                padRecords: FormatVersions.HasPaddedRecords(_repositoryFormatVersion),
                sealingShares: sealingShares);
    }

    /// <summary>
    /// The session's pool of sealing shares, opened on first use, or
    /// <see langword="null"/> where no record makes an agreement of its own:
    /// a format-2 data blob seals one key, in its envelope, and a stamp-12
    /// one seals its records' keys under one agreement its writer makes
    /// (05 §2.2; ADR-0235).
    /// </summary>
    private SealingSharePool? SealingSharesFor(ushort containerVersion) =>
        _sealingPublicKey is null
        || !FormatVersions.HasRelocatableRecords(containerVersion)
        || FormatVersions.HasBlobSealingAgreements(containerVersion)
            ? null
            : _sealingShares ??= new SealingSharePool(_sealingPublicKey, SealingShareDepth);

    /// <summary>
    /// Resumes the spool an interrupted run left, or <see langword="null"/>
    /// when there is nothing safely resumable (specification 05 §6.3;
    /// FR-ARCH-011, NFR-SEC-003).
    /// </summary>
    private BlobWriter? TryResumeSpool()
    {
        var result = BlobWriter.TryResume(
            _spoolDirectory,
            _repositoryId,
            _writerId,
            _generation,
            BlobClass.Data,
            _classKey,
            _policy.EncryptionProfile,
            _policy.BlobWriteProfile,
            _pinned,
            FormatVersions.ContainerVersion(_repositoryFormatVersion, dataClass: true),
            _logger,
            // A format-3 data blob seals a key into every record it appends,
            // so a resumed writer needs the public key to go on doing that;
            // a format-2 one carries its one key in the envelope and ignores
            // this (05 §2.2).
            _sealingPublicKey ?? default(ReadOnlySpan<byte>),
            FormatVersions.HasPaddedRecords(_repositoryFormatVersion),
            SealingSharesFor(FormatVersions.ContainerVersion(_repositoryFormatVersion, dataClass: true)));

        if (result is not ResumeResult.Resumed resumed)
        {
            // NoSpool, or MustRestart having already deleted the spool and its
            // sidecar. Either way the caller creates a new blob, which draws a
            // fresh salt and so reuses no ordinal (05 §6.2).
            return null;
        }

        var writer = resumed.Writer;

        // The blob arrives holding records this session did not write. Its
        // segments have to enter the dedup set, or the session appends a
        // second copy of a segment the blob already carries — the same
        // content at a second ordinal, which would inflate the blob and
        // publish two records where the manifest references one.
        foreach (var entry in writer.Entries)
        {
            _written.AddResumed(entry.ObjectId);
        }

        // Nothing else needs rebuilding: the index entries for these records
        // are derived from the sealed blob's own record table at seal time,
        // which the resumed writer holds in full, and the blob's counter and
        // salt come from its envelope rather than the allocator.
        return writer;
    }

    private async ValueTask SealAndQueueAsync(CancellationToken cancellationToken)
    {
        // Sealed, and left for its upload to force to disk: the flush of a
        // whole blob is not this loop's to wait for (ADR-0029 Amendment 9).
        var sealedBlob = await _writer!.SealDeferringFlushAsync(cancellationToken).ConfigureAwait(false);
        BackedUp.BlobSealed(sealedBlob.BlobId);

        await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;

        // Hand it over and carry on. If a worker has already failed the channel
        // is complete, and the write fails here rather than losing the blob
        // silently.
        try
        {
            if (!_uploads.Writer.TryWrite(sealedBlob))
            {
                await _uploads.Writer.WriteAsync(sealedBlob, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ChannelClosedException)
        {
            await sealedBlob.DisposeAsync().ConfigureAwait(false);

            // The queue is closed because a worker died. Draining reports what
            // actually went wrong; a bare ChannelClosedException would name the
            // plumbing that noticed rather than the upload that failed.
            await DrainUploadsAsync().ConfigureAwait(false);
            throw;
        }
        catch
        {
            // Cancelled while it waited for room: the queue never took it, so
            // nothing else will let it go, and it holds its spool open.
            await sealedBlob.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Whether <paramref name="hole"/> may follow a hole that ended at <paramref name="previousEnd"/>: the scanner's contract.</summary>
    private static bool HoleFollows(SparseExtent hole, ulong previousEnd, long logicalLength) =>
        hole.Length != 0 && hole.Offset >= previousEnd && hole.Offset + hole.Length <= (ulong)logicalLength;

    /// <summary>A sparse file archived dense after all, read again from its start.</summary>
    private ValueTask<ArchiveResult> ArchiveDenseFromStartAsync(
        Stream source, FileTally? tally, bool inFlight, CancellationToken cancellationToken)
    {
        source.Seek(0, SeekOrigin.Begin);
        return ArchiveFileAsync(source, priorVersion: null, tally, inFlight, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // Workers first. A producer that threw reaches disposal with workers
        // parked on the channel or mid-put, and everything torn down below —
        // the class key, the derivers — is still in use until they stop, so
        // an upload finishing after disposal returned would be work escaping
        // the lifetime that owned it. Their own failures stay here: the
        // exception that ended the session is already propagating, and a
        // secondary upload failure must not replace it. What they uploaded is
        // intent-covered either way (04 §5.1 row 4).
        _uploads.Writer.TryComplete();
        try
        {
            await Task.WhenAll(_uploadWorkers).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Secondary to the failure that brought the session here.
        }

        // Blobs still queued when every worker died were never read. Each
        // holds its spool open and keeps its checkpoint until it is made
        // durable, so it is let go here, spool and checkpoint with it: nothing
        // uploaded it, and the next session would otherwise find a checkpoint
        // over a file this one still holds.
        while (_uploads.Reader.TryRead(out var unread))
        {
            await unread.DisposeAsync().ConfigureAwait(false);
        }

        if (_writer is not null)
        {
            // A blob still open here means the session did not finish:
            // FlushAsync seals the open blob, so reaching disposal with one
            // is the interrupted case (04 §5.1 row 3, "partial spool, nothing
            // uploaded"). Abandon rather than dispose — the spool and its
            // sidecar stay on disk for the next session to resume (05 §6.3)
            // instead of being deleted along with the work they hold. A
            // partial spool is still never uploaded.
            await _writer.AbandonAsync().ConfigureAwait(false);
            _writer = null;
        }

        // After the writer: it takes from the pool until it is abandoned.
        _sealingShares?.Dispose();
        _sealingShares = null;

        CryptographicOperations.ZeroMemory(_classKey);

        // The segment buffers held file plaintext. They are zeroed here, once,
        // rather than on every return — see ReturnBuffer.
        while (_buffers.TryTake(out var buffer))
        {
            CryptographicOperations.ZeroMemory(buffer);
        }

        while (_smallBuffers.TryTake(out var buffer))
        {
            CryptographicOperations.ZeroMemory(buffer);
        }

        _objectIdDeriver.Dispose();
        _storeKeyDeriver.Dispose();
        _appending.Dispose();

        // Each holds a native compressor context, so they are disposed rather
        // than dropped. The bag is only reachable here once every prepared
        // segment has been drained, which is what returns them to it.
        while (_codecs.TryTake(out var codec))
        {
            codec.Dispose();
        }

        // Last, after the workers that append to them have stopped. Closing
        // each deletes it: the written set first, so that a crash between the
        // two leaves a spill, which the next session recognises as abandoned.
        _written.Dispose();
        _capturedFiles?.Dispose();
        _capturedFolders?.Dispose();
        _hints?.Dispose();
        _recordTables?.Dispose();
    }

    /// <summary>
    /// A read-only view of the next <c>length</c> bytes of an underlying
    /// stream — how one data run of a sparse file is presented to a
    /// segment reader without copying.
    /// </summary>
    private sealed class BoundedReadStream(Stream inner, long length) : Stream
    {
        private readonly long _length = length;
        private long _remaining = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _length - _remaining;
            set => throw new NotSupportedException();
        }

        public override int Read(Span<byte> buffer)
        {
            if (_remaining == 0)
            {
                return 0;
            }

            var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining == 0)
            {
                return 0;
            }

            var read = await inner.ReadAsync(
                buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
