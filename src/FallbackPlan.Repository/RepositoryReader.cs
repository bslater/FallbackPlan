using Bodu;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Repository.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>The outcome of restoring one file version.</summary>
public sealed record RestoreResult
{
    internal RestoreResult(bool success, long length, IReadOnlyList<byte>? wholeFileHash, string? failureDetail)
    {
        Success = success;
        Length = length;
        WholeFileHash = wholeFileHash;
        FailureDetail = failureDetail;
    }

    /// <summary>Whether every segment restored and verified.</summary>
    public bool Success { get; }

    /// <summary>The restored length on success.</summary>
    public long Length { get; }

    /// <summary>SHA-256 over the restored plaintext, on success.</summary>
    public IReadOnlyList<byte>? WholeFileHash { get; }

    /// <summary>What failed, when restore refused.</summary>
    public string? FailureDetail { get; }

    /// <summary>
    /// How many of the file's bytes were taken up from the part an earlier
    /// run had assembled, and not read again (ADR-0129, ADR-0130): where the
    /// file was resumed. Zero for a file assembled whole.
    /// </summary>
    public long Resumed { get; init; }
}

/// <summary>
/// One blob the load could not open, and why — reported, never silent
/// (specification 00 §3's posture applied per blob rather than per load).
/// </summary>
/// <param name="Key">The blob's store key.</param>
/// <param name="Reason">Why it was not opened.</param>
/// <param name="Archived">
/// Whether its store holds it only in an archival tier, which serves nothing
/// until it is rehydrated (ADR-0104): not damage, and not a passing fault.
/// </param>
public sealed record SkippedBlob(ObjectKey Key, string Reason, bool Archived = false);

/// <summary>
/// The read side of the slice, built on footers alone (specification 05 §4,
/// 07 §10's premise; FR-ARCH-006, FR-MAN-007): list the blob namespace, open
/// each blob through its locator and recovery footer, index records by object
/// identifier, and restore file versions from logical segment references —
/// with no index objects and no catalogue anywhere in the path.
/// </summary>
/// <remarks>
/// Restore never emits a partial file (specification 04 §7; FR-RST-005): the
/// output spools privately and reaches the caller's destination only after
/// every segment has decrypted, decompressed, and content-verified.
/// </remarks>
public sealed class RepositoryReader : IDisposable
{
    private readonly RepositoryId _repositoryId;
    private readonly RepositoryKeySet _keys;
    private readonly IObjectStore _store;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly SealedContentKeyOpener? _sealedContentKeyOpener;
    private readonly List<BlobReader> _blobReaders = [];
    private readonly List<SkippedBlob> _skipped = [];
    private readonly Dictionary<ObjectId, (BlobReader Reader, RecordTableEntry Entry)> _records = [];
    private readonly ILogger _logger;
    private readonly int _footersInFlight = ListingReadAhead.DefaultInFlight;

    // Several reads at once (ADR-0230 §4): what the reader holds for the
    // run — the framings, the blobs located, the runs held ahead, the
    // locations remembered — is taken and added to under this lock, and the
    // fetches, opens and verification that fill it run outside it.
    private readonly Lock _gate = new();

    // The location source is asked one question at a time, since a
    // catalogue answers through its one connection, and under a lock of its
    // own: a read served from what the reader holds does not wait while
    // another's question is answered (ADR-0231 §1).
    private readonly Lock _asking = new();

    // A record this store will not serve is read around to another copy
    // one record at a time: what is learned of each copy is kept across
    // awaits, and the path is taken only where this store has failed.
    private readonly SemaphoreSlim _aroundGate = new(1, 1);

    private long _recordsRead;
    private int _prefetchedRuns;
    private long _prefetchedBytes;
    private int _locationFallbacks;
    private long _recordSharesFoundAhead;
    private long _recordKeysFoundHeldAhead;

    // The fast read (NFR-PERF-009). Opening a blob costs three ranged reads
    // before a byte of payload, so a path that opens every blob it reads from
    // cannot reach the budget however well it coalesces. A location source —
    // the catalogue — answers the offset, the stored length and the profiles,
    // and the blob's framing is one 88-byte envelope read held for the run.
    private readonly Dictionary<ObjectKey, BlobReader> _framing = [];

    // A blob read before its envelope is (ADR-0166, ADR-0167): at format 3
    // its records need nothing the envelope holds that the reader does not
    // already have, so the envelope is fetched only when a record will not
    // read as format 3.
    private readonly Dictionary<ObjectKey, BlobReader> _assumed = [];
    private readonly Dictionary<BlobId, (ObjectKey Key, long Length)?> _located = [];
    private readonly Dictionary<ObjectKey, List<BlobRun>> _prefetched = [];
    private readonly Queue<(ObjectKey Key, BlobRun Run)> _prefetchOrder = new();
    private long _held;

    // What the envelopes this reader has framed say of the repository
    // (ADR-0168). Nothing before a blob's envelope tells a format-2 blob
    // from a format-3 one, so a prefetch takes an unframed blob's envelope
    // with it until a framed one has shown format 3, and again for good once
    // any has shown an older format.
    private bool _framedRelocatable;
    private bool _framedOlder;
    private Func<ObjectId, ResolvedLocation?>? _locations;

    // What the location source answered, for the reads that follow the read
    // ahead that asked: each answer is a catalogue query, and a restore's
    // steps ask for the same record up to three times (ADR-0227). Enough for
    // a restore's read ahead at its budget over small records, a manifest
    // and its segments, with room to spare: about two megabytes held.
    private const int RememberedLocationCapacity = 8_192;
    private readonly RememberedLocations _remembered = new(RememberedLocationCapacity);
    private StoreBlobKeyDeriver? _storeKeyDeriver;

    private PrefetchPolicy _prefetch = PrefetchPolicy.Default;

    // The other copies (FR-RST-007), consulted only once this store's copy
    // of a record will not serve. Each copy is opened at most once, and what
    // is learned about a blob there is kept for the run as it is here.
    private IReadOnlyList<CopySource>? _otherCopies;
    private string? _ownName;
    private readonly Dictionary<int, Task<IObjectStore?>> _openedCopies = [];
    private readonly Dictionary<(int Copy, string Key), (ObjectKey Key, long Length)?> _copyLocated = [];
    private readonly Dictionary<(int Copy, ObjectKey Key), BlobReader> _copyFraming = [];
    private readonly Dictionary<(int Copy, ObjectKey Key), (BlobReader? Reader, string Refusal)> _copyFooters = [];
    private readonly List<RecordReadAround> _readAround = [];
    private readonly Dictionary<ObjectId, RecordReadAround> _readAroundById = [];
    private readonly List<CopyRefusal> _refusals = [];

    // What each other copy gave the run (ADR-0075 Amendment 4): every byte
    // its store served, and the blobs it served a record from.
    private readonly Dictionary<int, ReadMeter> _meteredCopies = [];
    private readonly Dictionary<int, HashSet<ObjectKey>> _servedFrom = [];

    /// <summary>Creates a reader; call <see cref="LoadBlobsAsync(CancellationToken)"/> (or the targeted overload) before reading.</summary>
    public RepositoryReader(
        RepositoryId repositoryId, RepositoryKeySet keys, IObjectStore store, ILogger? logger = null)
        : this(repositoryId, keys, store, readAuthority: null, logger)
    {
    }

    /// <summary>
    /// Creates a reader holding a restore grant (ADR-0042 §5): sealed v2
    /// data blobs' content keys open under
    /// <paramref name="readAuthority"/>'s derived scalar. Without one, a
    /// sealed blob's structure still loads and its record reads answer
    /// <see cref="RecordReadOutcome.ContentSealed"/>. The scalar is copied
    /// and zeroed on dispose; the authority stays the caller's to dispose.
    /// </summary>
    public RepositoryReader(
        RepositoryId repositoryId,
        RepositoryKeySet keys,
        IObjectStore store,
        RepositoryReadAuthority? readAuthority,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(store);

        _repositoryId = repositoryId;
        _keys = keys;
        _store = store;
        _logger = logger ?? NullLogger.Instance;
        _objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);

        if (readAuthority is not null)
        {
            // The opener copies the scalar and zeroes it on dispose, so the
            // authority stays the caller's and this reader holds no second
            // copy of its own.
            _sealedContentKeyOpener = new SealedContentKeyOpener(readAuthority.SealingPrivateKey, repositoryId);
        }
    }

    /// <summary>
    /// How many blobs a load opens at once (ADR-0242). Each open is three
    /// reads, one after another, to the store, and every retention pass,
    /// whole restore and check opens every blob; a targeted load asks each
    /// blob's metadata first (Amendment 7). Blobs are admitted one at a time
    /// in the order the store lists them, or the order they were named,
    /// whatever this is.
    /// </summary>
    public int FootersInFlight
    {
        get => _footersInFlight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _footersInFlight = value;
        }
    }

    /// <summary>Every record-table entry across the loaded blobs.</summary>
    public IEnumerable<RecordTableEntry> AllRecords => _blobReaders.SelectMany(reader => reader.RecordTable);

    /// <summary>
    /// Each loaded blob with the records its footer declares — the sweep
    /// side's view (architecture 07 §3): a blob is deletable only when every
    /// record it holds is unreachable, and a record duplicated across blobs
    /// conservatively keeps each blob holding it. Skipped blobs are absent
    /// here and must never be swept — see <see cref="SkippedBlobs"/>.
    /// </summary>
    public IEnumerable<(ObjectKey StoreKey, BlobId BlobId, IReadOnlyList<RecordTableEntry> Records)> Blobs =>
        _blobReaders.Select(reader => (reader.StoreKey, reader.Envelope.BlobId, reader.RecordTable));

    /// <summary>
    /// The blobs the last load could not open, each with the refusal's own
    /// message. A skipped blob's records read as absent — every downstream
    /// caller already refuses a missing record loudly — and never as wrong
    /// bytes; naming the damage exhaustively is <c>verify</c>'s job.
    /// </summary>
    public IReadOnlyList<SkippedBlob> SkippedBlobs
    {
        get
        {
            lock (_gate)
            {
                return [.. _skipped];
            }
        }
    }

    /// <summary>
    /// Lists the blob namespace and opens every blob through its recovery
    /// footer, indexing records by object identifier. Corruption is local
    /// (architecture 04 §7; NFR-REL-004): a blob that will not open is
    /// skipped and reported in <see cref="SkippedBlobs"/> rather than
    /// refusing the load — one torn orphan must not block every restore of
    /// every committed snapshot, which is the posture the recovery tool and
    /// the verify engine already hold.
    /// </summary>
    /// <returns>The number of blobs opened, skips excluded.</returns>
    public async ValueTask<int> LoadBlobsAsync(CancellationToken cancellationToken)
    {
        // Admitted in listing order whatever order the opens come back in:
        // a record two blobs hold is served by the first admitted.
        await foreach (var (reader, refused) in ListingReadAhead.FetchAsync(
            _store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, cancellationToken),
            OpenListedAsync,
            FootersInFlight,
            opened => opened.Reader?.Dispose(),
            cancellationToken).ConfigureAwait(false))
        {
            if (reader is null)
            {
                if (!refused!.Archived)
                {
                    Log.BlobSkipped(_logger, refused.Key, refused.Reason);
                }

                Skip(refused);
                continue;
            }

            Admit(reader);
        }

        int opened, skipped;
        lock (_gate)
        {
            opened = _blobReaders.Count;
            skipped = _skipped.Count;
        }

        Log.BlobsLoaded(_logger, opened, _repositoryId, skipped);

        return opened;
    }

    private async Task<(BlobReader? Reader, SkippedBlob? Skipped)> OpenListedAsync(
        ObjectEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return (await BlobReader.OpenAsync(
                _store,
                entry.Key,
                entry.Length,
                _repositoryId,
                _keys.DeriveClassKey,
                _objectIdDeriver,
                cancellationToken,
                _sealedContentKeyOpener,
                _logger).ConfigureAwait(false), null);
        }
        catch (BlobFormatException exception)
        {
            // Damage, scoped to the blob it is in. An IOException is not
            // caught here on purpose: a transient store fault is not a
            // damage finding, and treating it as one would silently narrow
            // the loaded world on a flaky connection.
            return (null, new SkippedBlob(entry.Key, exception.Message));
        }
        catch (StoreObjectArchivedException exception)
        {
            // Neither damage nor a passing fault: the store serves nothing of
            // it until a person rehydrates it, so it is skipped as what it
            // is, and the rest is loaded.
            return (null, new SkippedBlob(entry.Key, exception.Message, Archived: true));
        }
    }

    /// <summary>
    /// Opens only the named blobs — the targeted load (ADR-0041). The full
    /// load reads every blob footer in the store, which over a remote
    /// retrieval session would download footers for blobs the restore never
    /// touches; a caller that already knows the blob set a plan needs (the
    /// plan probe computes exactly that) hands it here instead. Skips and
    /// duplicate handling are identical to the full load; a named blob that
    /// is absent lands in <see cref="SkippedBlobs"/>, and its records read as
    /// missing downstream — loudly, as always. It opens as many at once as
    /// the full load does, and admits and skips them in the order named
    /// (ADR-0242 Amendment 7).
    /// </summary>
    /// <returns>The number of blobs opened, skips excluded.</returns>
    public async ValueTask<int> LoadBlobsAsync(
        IReadOnlyCollection<ObjectKey> blobStoreKeys, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(blobStoreKeys);

        // Admitted in the order named whatever order the opens come back in,
        // as the full load admits in listing order. Each key goes to the
        // window as an entry of no listed length: a named blob's length is
        // learnt from its metadata, and the opens are held to the count.
        var opened = 0;
        await foreach (var (reader, skipped) in ListingReadAhead.FetchAsync(
            blobStoreKeys.Select(key => new ObjectEntry(key, 0, key.Value)).ToAsyncEnumerable(),
            OpenNamedAsync,
            FootersInFlight,
            named => named.Reader?.Dispose(),
            cancellationToken).ConfigureAwait(false))
        {
            if (reader is null)
            {
                Skip(skipped!);
                continue;
            }

            Admit(reader);
            opened++;
        }

        return opened;
    }

    private async Task<(BlobReader? Reader, SkippedBlob? Skipped)> OpenNamedAsync(
        ObjectEntry named, CancellationToken cancellationToken)
    {
        var metadata = await _store.GetMetadataAsync(named.Key, cancellationToken).ConfigureAwait(false);
        if (metadata.Metadata is not { } found)
        {
            return (null, new SkippedBlob(named.Key, Strings.RepositoryReader_BlobNotHeld));
        }

        if (found.Archived)
        {
            return (null, new SkippedBlob(named.Key, Strings.RepositoryReader_BlobArchived, Archived: true));
        }

        return await OpenListedAsync(named with { Length = found.Length }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records a blob that will not be read.</summary>
    private void Skip(SkippedBlob skipped)
    {
        lock (_gate)
        {
            _skipped.Add(skipped);
        }
    }

    /// <summary>
    /// Keeps an opened blob and indexes its records. A blob opened to fall
    /// back to is kept unless another read opened it first, and the one not
    /// kept is disposed.
    /// </summary>
    private void Admit(BlobReader reader, bool unlessOpened = false)
    {
        lock (_gate)
        {
            if (unlessOpened && _blobReaders.Any(open => open.StoreKey == reader.StoreKey))
            {
                reader.Dispose();
                return;
            }

            _blobReaders.Add(reader);
            foreach (var record in reader.RecordTable)
            {
                // First writer wins; duplicates across blobs are legitimate
                // (the same segment archived twice) and interchangeable.
                _records.TryAdd(record.ObjectId, (reader, record));
            }
        }
    }

    /// <summary>
    /// Locates the blob and table entry serving <paramref name="objectId"/> —
    /// the targetable shape forensic recovery needs: one named object without
    /// a whole-repository scan (NFR-PERF-015's direction).
    /// </summary>
    public bool TryLocateRecord(ObjectId objectId, out ObjectKey blobStoreKey, out RecordTableEntry entry)
    {
        if (Loaded(objectId) is { } located)
        {
            blobStoreKey = located.Reader.StoreKey;
            entry = located.Entry;
            return true;
        }

        blobStoreKey = default;
        entry = default;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="plaintext"/> is the segment
    /// <paramref name="reference"/> names: as long as it says, and deriving
    /// its object identifier under this repository's content-ID key, the
    /// proof every record read from a store is held to (04 §6 step 7).
    /// </summary>
    public bool Proves(SegmentReference reference, ReadOnlySpan<byte> plaintext) =>
        RestorePart.Proves(_objectIdDeriver, reference, plaintext);

    /// <summary>
    /// Reads and verifies one segment by object identifier — the full
    /// specification 04 §6 sequence including step 7. Given other copies
    /// (<see cref="UseOtherCopies"/>), a record this store will not serve is
    /// read from the first copy that will, through the same sequence.
    /// </summary>
    public async ValueTask<RecordReadResult> ReadSegmentAsync(ObjectId objectId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _recordsRead);

        if (_otherCopies is null)
        {
            return (await ReadOwnAsync(objectId, cancellationToken).ConfigureAwait(false)).Read;
        }

        OwnRead own;
        try
        {
            own = await ReadOwnAsync(objectId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await ReadAroundAsync(objectId, own: null, exception, cancellationToken).ConfigureAwait(false);
        }

        return IsAnswer(own.Read.Outcome)
            ? own.Read
            : await ReadAroundAsync(objectId, own, unreadable: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The plaintext of the reference run <paramref name="runId"/>, read and
    /// verified as any record is, or null when it does not read: what a
    /// version's runs are read through (ADR-0202).
    /// </summary>
    /// <remarks>
    /// The null is written out rather than left to a conversion: an array
    /// converts to <see cref="ReadOnlyMemory{T}"/>, the null literal with it,
    /// and a run that did not read would arrive as an empty one.
    /// </remarks>
    public async ValueTask<ReadOnlyMemory<byte>?> ReadReferenceRunAsync(ObjectId runId, CancellationToken cancellationToken)
    {
        var read = await ReadSegmentAsync(runId, cancellationToken).ConfigureAwait(false);
        return read.Outcome == RecordReadOutcome.Ok && read.Plaintext is { } plaintext
            ? new ReadOnlyMemory<byte>(plaintext)
            : default(ReadOnlyMemory<byte>?);
    }

    /// <summary>
    /// What this store says about a record, and what the fast read said on
    /// the way when the footer then had to answer instead.
    /// </summary>
    private readonly record struct OwnRead(RecordReadResult Read, RecordReadResult? Fast);

    private async ValueTask<OwnRead> ReadOwnAsync(ObjectId objectId, CancellationToken cancellationToken)
    {
        RecordReadResult? fast = null;
        BlobId? notHeld = null;
        if (_locations is not null && Locate(objectId) is { } location)
        {
            fast = await ReadFromLocationAsync(location, objectId, cancellationToken).ConfigureAwait(false);
            if (fast is { } read && read.Outcome == RecordReadOutcome.Ok)
            {
                return new OwnRead(read, fast);
            }

            // A location cache is never authoritative, so a fast read that
            // fails is a question rather than an answer: fall back to the
            // footer, which is the path built to say what is wrong with a
            // blob (architecture 04 §7; NFR-REL-004). Damage is still
            // diagnosed by the reader that knows how to describe it, and a
            // stale offset costs one wasted read rather than a lost file.
            Interlocked.Increment(ref _locationFallbacks);
            if (!await OpenForFallbackAsync(location, cancellationToken).ConfigureAwait(false))
            {
                notHeld = location.BlobId;
            }
        }

        if (Loaded(objectId) is { } located)
        {
            try
            {
                return new OwnRead(
                    await located.Reader.ReadRecordAsync(located.Entry, cancellationToken).ConfigureAwait(false), fast);
            }
            catch (BlobFormatException)
            {
                if (!await ForgetIfGoneAsync(
                        located.Reader.Envelope.BlobId, located.Reader.StoreKey, cancellationToken).ConfigureAwait(false))
                {
                    throw;
                }

                notHeld = located.Reader.Envelope.BlobId;
            }
        }

        return new OwnRead(
            notHeld is { } gone
                ? RecordReadResult.Failure(
                    RecordReadOutcome.NotHeld,
                    Strings.FormatRepositoryReader_RecordBlobGone(gone, objectId))
                : RecordReadResult.Failure(
                    RecordReadOutcome.FormatViolation,
                    Strings.FormatRepositoryReader_RecordNotLoaded(objectId)),
            fast);
    }

    /// <summary>The loaded blob and table entry carrying <paramref name="objectId"/>, if a loaded footer lists it.</summary>
    private (BlobReader Reader, RecordTableEntry Entry)? Loaded(ObjectId objectId)
    {
        lock (_gate)
        {
            return _records.TryGetValue(objectId, out var located) ? located : null;
        }
    }

    /// <summary>
    /// Whether a record read is the answer whichever copy is asked: a record
    /// that verified, or one no copy could open for a reason that is not the
    /// copy's — content sealed to a key this reader does not hold, or a
    /// profile it does not implement.
    /// </summary>
    private static bool IsAnswer(RecordReadOutcome outcome) =>
        outcome is RecordReadOutcome.Ok or RecordReadOutcome.ContentSealed or RecordReadOutcome.UnsupportedProfile;

    /// <summary>
    /// Other copies of this repository's blobs, to read a record from when
    /// this reader's own store will not serve it (FR-RST-007): a record that
    /// fails its checks, a blob the store holds but will not read, or one it
    /// does not hold. Each copy is tried in order and opened only once every
    /// earlier one has failed, and what it serves passes the same checks as
    /// a record from the own store. What was passed over, and why, is kept in
    /// <see cref="Refusals"/>; what was served elsewhere, in
    /// <see cref="ReadAround"/>.
    /// </summary>
    /// <param name="ownName">
    /// How this reader's own store is named to a person, or null when it is
    /// not one copy but a way of reading them — a direct-ship set's store
    /// answers each blob from the first of its destinations holding it, and
    /// every one of those is among <paramref name="others"/>, so a damaged
    /// one is named when it is tried in its own right.
    /// </param>
    /// <param name="others">The copies, in the order to try them.</param>
    public void UseOtherCopies(string? ownName, IReadOnlyList<CopySource> others)
    {
        ThrowHelper.ThrowIfNull(others);
        _ownName = ownName;
        _otherCopies = others;
    }

    /// <summary>Every record served by another copy than the one first asked, in the order they were read.</summary>
    public IReadOnlyList<RecordReadAround> ReadAround
    {
        get
        {
            lock (_gate)
            {
                return [.. _readAround];
            }
        }
    }

    /// <summary>
    /// Each other copy that served this reader a record, in the order a run
    /// asks them, with how many blobs it served records from and every byte
    /// its store gave the reader (ADR-0075 Amendment 4). A copy asked and
    /// passed over served nothing, and is not named.
    /// </summary>
    public IReadOnlyList<CopyRead> CopiesRead
    {
        get
        {
            lock (_gate)
            {
                return [.. _servedFrom
                    .OrderBy(served => served.Key)
                    .Select(served => new CopyRead(
                        _otherCopies![served.Key].Name, served.Value.Count, _meteredCopies[served.Key].BytesRead))];
            }
        }
    }

    /// <summary>
    /// Every copy that did not serve a record it was asked for, in order —
    /// the own store's included when it has a name. A
    /// <see cref="CopyFault.Damaged"/> refusal is a finding about that copy;
    /// the others are not.
    /// </summary>
    public IReadOnlyList<CopyRefusal> Refusals
    {
        get
        {
            lock (_gate)
            {
                return [.. _refusals];
            }
        }
    }

    /// <summary>How <paramref name="objectId"/> was read around, if it was.</summary>
    public bool TryGetReadAround(ObjectId objectId, [MaybeNullWhen(false)] out RecordReadAround readAround)
    {
        lock (_gate)
        {
            return _readAroundById.TryGetValue(objectId, out readAround);
        }
    }

    /// <summary>
    /// Where a record is, in terms any copy can use: its span within its
    /// blob, the blob's identity, and the blob's store key where one is known.
    /// </summary>
    private readonly record struct RecordWhere(
        RecordSpan Span, BlobId? BlobId, StoreBlobKey? StoreBlobKey, ObjectKey? OwnKey);

    /// <summary>Where <paramref name="objectId"/> is, from the location source or the loaded footers; null when neither knows.</summary>
    private RecordWhere? Where(ObjectId objectId)
    {
        Func<ObjectId, ResolvedLocation?>? source;
        lock (_gate)
        {
            source = _locations;
        }

        ResolvedLocation? location = null;
        if (source is not null)
        {
            lock (_asking)
            {
                location = source(objectId);
            }
        }

        lock (_gate)
        {
            if (location is not null)
            {
                return new RecordWhere(
                    new RecordSpan(
                        objectId,
                        location.PhysicalOffset,
                        location.StoredLength,
                        location.CompressionProfileValue,
                        location.EncryptionProfileValue),
                    location.BlobId,
                    location.StoreBlobKey,
                    _located.TryGetValue(location.BlobId, out var blob) ? blob?.Key : null);
            }

            return _records.TryGetValue(objectId, out var loaded)
                ? new RecordWhere(RecordSpan.From(loaded.Entry), loaded.Reader.Envelope.BlobId, null, loaded.Reader.StoreKey)
                : null;
        }
    }

    /// <summary>
    /// Reads a record this store would not serve from the first other copy
    /// that will, recording what each copy passed over said.
    /// </summary>
    private async ValueTask<RecordReadResult> ReadAroundAsync(
        ObjectId objectId, OwnRead? own, Exception? unreadable, CancellationToken cancellationToken)
    {
        await _aroundGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadAroundOneAtATimeAsync(objectId, own, unreadable, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _aroundGate.Release();
        }
    }

    private async ValueTask<RecordReadResult> ReadAroundOneAtATimeAsync(
        ObjectId objectId, OwnRead? own, Exception? unreadable, CancellationToken cancellationToken)
    {
        var where = Where(objectId);
        var passedOver = new List<CopyRefusal>();
        if (_ownName is not null)
        {
            passedOver.Add(OwnRefusal(objectId, where, own, unreadable));
        }

        if (where is { } located)
        {
            for (var index = 0; index < _otherCopies!.Count; index++)
            {
                var (answer, refusal) = await ReadCopyAsync(index, objectId, located, cancellationToken)
                    .ConfigureAwait(false);
                if (answer is null)
                {
                    passedOver.Add(refusal!);
                    continue;
                }

                lock (_gate)
                {
                    _refusals.AddRange(passedOver);
                    if (answer.Outcome == RecordReadOutcome.Ok)
                    {
                        var around = new RecordReadAround(objectId, _otherCopies[index].Name, passedOver);
                        _readAround.Add(around);
                        _readAroundById.TryAdd(objectId, around);
                    }
                }

                return answer;
            }
        }

        lock (_gate)
        {
            _refusals.AddRange(passedOver);
        }

        // With nothing else to try, the answer is the own store's, as it was.
        var tried = passedOver.Skip(_ownName is null ? 0 : 1).ToList();
        if (tried.Count == 0)
        {
            if (unreadable is not null)
            {
                ExceptionDispatchInfo.Capture(unreadable).Throw();
            }

            return own!.Value.Read;
        }

        var named = _ownName is null ? string.Empty : $"{_ownName}: ";
        var suffix = " " + Strings.FormatRepositoryReader_NoOtherCopy(
            string.Join("; ", tried.Select(refusal => $"{refusal.Source}: {refusal.Detail.TrimEnd('.')}")));
        if (unreadable is not null)
        {
            throw new IOException(named + unreadable.Message + suffix, unreadable);
        }

        var read = own!.Value.Read;
        return RecordReadResult.Failure(read.Outcome, named + read.Detail + suffix);
    }

    /// <summary>What this store's failure to serve a record says about this store.</summary>
    private CopyRefusal OwnRefusal(ObjectId objectId, RecordWhere? where, OwnRead? own, Exception? unreadable)
    {
        var name = _ownName!;
        var key = where?.OwnKey;
        if (unreadable is not null)
        {
            return new CopyRefusal(name, key?.Value, CopyFault.Unreadable, unreadable.Message);
        }

        var read = own!.Value.Read;
        if (key is not { } held || read.Outcome == RecordReadOutcome.NotHeld)
        {
            return new CopyRefusal(name, null, CopyFault.NotHeld, Strings.RepositoryReader_CopyLacksBlob);
        }

        // The footer read is the one that knows what is wrong with a blob; a
        // footer that would not open says the blob is damaged, and a sound
        // footer that does not list the record says the location was wrong,
        // which is no fault of this copy's.
        lock (_gate)
        {
            if (!_records.ContainsKey(objectId))
            {
                if (_skipped.FirstOrDefault(skipped => skipped.Key == held) is { } refused)
                {
                    return new CopyRefusal(
                        name, held.Value, CopyFault.Damaged, own.Value.Fast?.Detail ?? refused.Reason);
                }

                if (_blobReaders.Any(open => open.StoreKey == held))
                {
                    return new CopyRefusal(name, held.Value, CopyFault.NotHeld, Strings.RepositoryReader_CopyBlobUnlisted);
                }
            }
        }

        return new CopyRefusal(name, held.Value, CopyFault.Damaged, read.Detail ?? read.Outcome.ToString());
    }

    /// <summary>Opens another copy's store behind a meter of what it gives the run.</summary>
    private async Task<IObjectStore?> OpenMeteredAsync(int index, CancellationToken cancellationToken)
    {
        if (await _otherCopies![index].OpenAsync(cancellationToken).ConfigureAwait(false) is not { } store)
        {
            return null;
        }

        var meter = new ReadMeter();
        lock (_gate)
        {
            _meteredCopies[index] = meter;
        }

        return meter.Metered(store);
    }

    /// <summary>Notes the blob a copy answered for a record from.</summary>
    private RecordReadResult Served(int index, ObjectKey blob, RecordReadResult answer)
    {
        lock (_gate)
        {
            if (!_servedFrom.TryGetValue(index, out var blobs))
            {
                _servedFrom[index] = blobs = [];
            }

            blobs.Add(blob);
        }

        return answer;
    }

    /// <summary>
    /// Reads one record at one other copy: at its location, then — as at the
    /// own store — through the blob's footer when the location read fails,
    /// so a location that was wrong is never taken for damage there.
    /// </summary>
    /// <returns>The copy's answer, or why it gave none.</returns>
    private async ValueTask<(RecordReadResult? Answer, CopyRefusal? Refusal)> ReadCopyAsync(
        int index, ObjectId objectId, RecordWhere where, CancellationToken cancellationToken)
    {
        var name = _otherCopies![index].Name;
        IObjectStore? store;
        try
        {
            if (!_openedCopies.TryGetValue(index, out var opening))
            {
                opening = OpenMeteredAsync(index, cancellationToken);
                _openedCopies[index] = opening;
            }

            store = await opening.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, new CopyRefusal(name, null, CopyFault.Unreachable, exception.Message));
        }

        if (store is null)
        {
            return (null, new CopyRefusal(name, null, CopyFault.Unreachable, Strings.RepositoryReader_CopyUnreachable));
        }

        (ObjectKey Key, long Length)? blob = null;
        try
        {
            blob = await LocateAtCopyAsync(index, store, where, cancellationToken).ConfigureAwait(false);
            if (blob is not { } held)
            {
                return (null, NotHeldAt(name));
            }

            RecordReadResult atLocation;
            try
            {
                if (!_copyFraming.TryGetValue((index, held.Key), out var framing))
                {
                    framing = await BlobReader.OpenFramingAsync(
                        store, held.Key, held.Length, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                        cancellationToken, _sealedContentKeyOpener, _logger).ConfigureAwait(false);
                    _copyFraming[(index, held.Key)] = framing;
                }

                atLocation = await framing.ReadRecordAsync(where.Span, cancellationToken).ConfigureAwait(false);
            }
            catch (BlobFormatException exception)
            {
                atLocation = RecordReadResult.Failure(RecordReadOutcome.FormatViolation, exception.Message);
            }

            if (IsAnswer(atLocation.Outcome))
            {
                return (Served(index, held.Key, atLocation), null);
            }

            if (!_copyFooters.TryGetValue((index, held.Key), out var footer))
            {
                try
                {
                    footer = (await BlobReader.OpenAsync(
                        store, held.Key, held.Length, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                        cancellationToken, _sealedContentKeyOpener, _logger).ConfigureAwait(false), string.Empty);
                }
                catch (BlobFormatException exception)
                {
                    // Not kept: a footer that will not read because its blob
                    // has gone says nothing about the blob if it comes back.
                    if (await GoneFromCopyAsync(store, held.Key, cancellationToken).ConfigureAwait(false))
                    {
                        return (null, NotHeldAt(name));
                    }

                    footer = (null, exception.Message);
                }

                _copyFooters[(index, held.Key)] = footer;
            }

            if (footer.Reader is null)
            {
                return (null, new CopyRefusal(
                    name, held.Key.Value, CopyFault.Damaged, atLocation.Detail ?? footer.Refusal));
            }

            var listed = footer.Reader.RecordTable.Where(entry => entry.ObjectId == objectId).ToList();
            if (listed.Count == 0)
            {
                return (null, new CopyRefusal(name, held.Key.Value, CopyFault.NotHeld, Strings.RepositoryReader_CopyBlobUnlisted));
            }

            RecordReadResult fromFooter;
            try
            {
                fromFooter = await footer.Reader.ReadRecordAsync(listed[0], cancellationToken).ConfigureAwait(false);
            }
            catch (BlobFormatException)
            {
                if (!await GoneFromCopyAsync(store, held.Key, cancellationToken).ConfigureAwait(false))
                {
                    throw;
                }

                return (null, NotHeldAt(name));
            }

            return IsAnswer(fromFooter.Outcome)
                ? (Served(index, held.Key, fromFooter), null)
                : (null, new CopyRefusal(
                    name, held.Key.Value, CopyFault.Damaged, fromFooter.Detail ?? fromFooter.Outcome.ToString()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, new CopyRefusal(name, blob?.Key.Value, CopyFault.Unreadable, exception.Message));
        }
    }

    /// <summary>
    /// Whether another copy has stopped holding a blob it held when this run
    /// located it there: its own retention converging while a restore reads
    /// around to it (ADR-0172 Amendment 1). Asked only where a read of the
    /// blob there failed as damage fails, which is the one thing the copy's
    /// store can tell apart.
    /// </summary>
    private static async ValueTask<bool> GoneFromCopyAsync(
        IObjectStore store, ObjectKey key, CancellationToken cancellationToken) =>
        !(await store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false)).Found;

    private static CopyRefusal NotHeldAt(string name) =>
        new(name, null, CopyFault.NotHeld, Strings.RepositoryReader_CopyLacksBlob);

    /// <summary>
    /// Where the record's blob is at one other copy, and how long — the own
    /// store's key when it holds the blob, else each class tried in turn, as
    /// <see cref="LocateBlobAsync"/> does here. Null when the copy holds
    /// neither.
    /// </summary>
    private async ValueTask<(ObjectKey Key, long Length)?> LocateAtCopyAsync(
        int index, IObjectStore store, RecordWhere where, CancellationToken cancellationToken)
    {
        ObjectKey[] candidates;
        if (where.OwnKey is { } known)
        {
            candidates = [known];
        }
        else
        {
            var blobKey = where.StoreBlobKey ?? StoreKeyOf(where.BlobId!.Value);
            candidates = [BlobStoreKeys.ForBlob(BlobClass.Data, blobKey), BlobStoreKeys.ForBlob(BlobClass.Metadata, blobKey)];
        }

        if (_copyLocated.TryGetValue((index, candidates[0].Value), out var remembered))
        {
            return remembered;
        }

        (ObjectKey Key, long Length)? found = null;
        foreach (var candidate in candidates)
        {
            var metadata = await store.GetMetadataAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (metadata.Metadata is { Length: > 0 } held)
            {
                found = (candidate, held.Length);
                break;
            }
        }

        _copyLocated[(index, candidates[0].Value)] = found;
        return found;
    }

    /// <summary>
    /// Where a blob actually is and how long it is, trying both classes —
    /// memoized, because every record in a blob asks the same question and
    /// the answer costs a metadata call. Null when the store holds neither.
    /// </summary>
    /// <remarks>
    /// A blob the store does not hold is remembered as that too, for the
    /// reader's life, as a copy's answer is. Nothing places a record in a
    /// blob before the blob is written, so one not held is gone and stays
    /// gone while this reader reads, and every later record it held is read
    /// around or failed as not held without asking again (ADR-0252).
    /// </remarks>
    private async ValueTask<(ObjectKey Key, long Length)?> LocateBlobAsync(
        ResolvedLocation location, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_located.TryGetValue(location.BlobId, out var known))
            {
                return known;
            }
        }

        var blobKey = location.StoreBlobKey ?? StoreKeyOf(location.BlobId);

        (ObjectKey Key, long Length)? located = null;
        foreach (var blobClass in new[] { BlobClass.Data, BlobClass.Metadata })
        {
            var storeKey = BlobStoreKeys.ForBlob(blobClass, blobKey);
            var metadata = await _store.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false);
            if (metadata.Metadata is { Length: > 0 } found)
            {
                located = (storeKey, found.Length);
                break;
            }
        }

        lock (_gate)
        {
            _located[location.BlobId] = located;
        }

        return located;
    }

    /// <summary>The store blob key a blob identifier derives, the deriver made the first time one is asked for.</summary>
    private StoreBlobKey StoreKeyOf(BlobId blobId)
    {
        lock (_gate)
        {
            _storeKeyDeriver ??= new StoreBlobKeyDeriver(_keys.KeyIdKey);
            return _storeKeyDeriver.Derive(blobId);
        }
    }

    /// <summary>
    /// Opens the blob a failed fast read named, through its locator and
    /// footer, so the footer path can answer — the lazy half of the
    /// fallback. A reader using a location source loads nothing up front,
    /// so without this there would be nothing to fall back <em>to</em>.
    /// </summary>
    /// <returns>Whether the store holds the blob, whatever its footer said.</returns>
    private async ValueTask<bool> OpenForFallbackAsync(ResolvedLocation location, CancellationToken cancellationToken)
    {
        if (await LocateBlobAsync(location, cancellationToken).ConfigureAwait(false) is not { } blob)
        {
            return false;
        }

        lock (_gate)
        {
            if (_blobReaders.Any(open => open.StoreKey == blob.Key))
            {
                return true;
            }
        }

        BlobReader reader;
        try
        {
            reader = await BlobReader.OpenAsync(
                _store, blob.Key, blob.Length, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                cancellationToken, _sealedContentKeyOpener, _logger).ConfigureAwait(false);
        }
        catch (BlobFormatException exception)
        {
            if (await ForgetIfGoneAsync(location.BlobId, blob.Key, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            // Damage, scoped to the blob it is in — the same posture the
            // full load takes, so a fallback cannot turn one torn blob
            // into a failed restore of everything else.
            Log.BlobSkipped(_logger, blob.Key, exception.Message);
            Skip(new SkippedBlob(blob.Key, exception.Message));
            return true;
        }

        Admit(reader, unlessOpened: true);
        return true;
    }

    /// <summary>
    /// Reads a record straight from where a location source says it is: from
    /// a prefetched run when one covers it, otherwise one ranged read, plus
    /// one envelope read the first time a blob is touched that the record
    /// will not read without (ADR-0166). Answers null when the blob's framing
    /// cannot be opened at all, which the caller treats as a miss rather than
    /// as damage — the footer path decides that.
    /// </summary>
    private async ValueTask<RecordReadResult?> ReadFromLocationAsync(
        ResolvedLocation location, ObjectId objectId, CancellationToken cancellationToken)
    {
        if (await LocateBlobAsync(location, cancellationToken).ConfigureAwait(false) is not { } blob)
        {
            return null;
        }

        var span = new RecordSpan(
            objectId,
            location.PhysicalOffset,
            location.StoredLength,
            location.CompressionProfileValue,
            location.EncryptionProfileValue);
        var offset = (long)location.PhysicalOffset;

        // Clamped exactly as the prefetch clamped it, so the last record in
        // a blob is not asked for bytes past its end and then declared
        // uncovered.
        var length = Math.Min(blob.Length - offset, RecordFraming.MaxRecordLength(location.StoredLength));
        var held = RunCovering(blob.Key, offset, length);

        if (AssumedFraming(blob, location) is { } assumed)
        {
            // Fetched at the longest framing any container uses, so a blob
            // that turns out older is framed again from these same bytes
            // rather than fetched a second time.
            held ??= await FetchAsync(blob.Key, offset, length, cancellationToken).ConfigureAwait(false);
            if (held is { } fetched
                && await ReadAssumedAsync(assumed, span, fetched, cancellationToken).ConfigureAwait(false) is
                    { Outcome: RecordReadOutcome.Ok } read)
            {
                return read;
            }
        }

        var framing = await EnsureFramingAsync(blob.Key, blob.Length, cancellationToken).ConfigureAwait(false);
        if (framing is null)
        {
            return null;
        }

        try
        {
            return await framing.ReadRecordAsync(span, held, cancellationToken).ConfigureAwait(false);
        }
        catch (BlobFormatException)
        {
            if (!await ForgetIfGoneAsync(location.BlobId, blob.Key, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }

            return null;
        }
    }

    /// <summary>
    /// Remembers a blob as one its store does not hold once it no longer
    /// holds it, and answers whether it did.
    /// </summary>
    /// <remarks>
    /// What a reader learns about a blob it keeps for the run, and a blob can
    /// go during one: the collector sweeping what an expired snapshot alone
    /// reached (ADR-0172). A read of a blob that
    /// has gone fails as one that will not frame, which is how damage fails,
    /// so only the store can say which it was. Once gone, the blob is one the
    /// store does not hold: the next record it held is read around or failed
    /// as that, without asking again (ADR-0252), and never filed as damage.
    /// Its framing and footer are kept, since a copy holds the same bytes at
    /// the same offsets.
    /// </remarks>
    private async ValueTask<bool> ForgetIfGoneAsync(
        BlobId blobId, ObjectKey storeKey, CancellationToken cancellationToken)
    {
        if ((await _store.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false)).Found)
        {
            return false;
        }

        lock (_gate)
        {
            _located[blobId] = null;
        }

        return true;
    }

    /// <summary>
    /// The framing a blob's record is first read under when its envelope is
    /// not in hand (ADR-0166, ADR-0167), or null where the envelope's own is
    /// wanted: a blob already framed, one whose envelope a held run covers, a
    /// data blob read by a reader that holds no grant to open a record's
    /// share with, and a metadata blob whose key generation the location
    /// does not carry.
    /// </summary>
    private BlobReader? AssumedFraming((ObjectKey Key, long Length) blob, ResolvedLocation location)
    {
        lock (_gate)
        {
            return AssumedFramingHeld(blob, location);
        }
    }

    private BlobReader? AssumedFramingHeld((ObjectKey Key, long Length) blob, ResolvedLocation location)
    {
        if (_framing.ContainsKey(blob.Key)
            || RunCoveringHeld(blob.Key, 0, BlobReader.EnvelopeReadLength(blob.Length)) is not null)
        {
            return null;
        }

        if (_assumed.TryGetValue(blob.Key, out var assumed))
        {
            return assumed;
        }

        if (!ReadsBeforeItsEnvelope(blob.Key, location))
        {
            return null;
        }

        assumed = BlobStoreKeys.ClassOf(blob.Key) == BlobClass.Data
            ? BlobReader.AssumingRelocatableData(
                _store, blob.Key, blob.Length, _repositoryId, _objectIdDeriver, location.BlobId,
                _sealedContentKeyOpener!)
            : BlobReader.AssumingRelocatableMetadata(
                _store, blob.Key, blob.Length, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                location.BlobId, location.BlobKeyGeneration!.Value);
        _assumed[blob.Key] = assumed;
        return assumed;
    }

    /// <summary>
    /// Whether this reader has what a record of the blob needs to be read as
    /// format 3 frames it: a grant to open a data record's share, or the key
    /// generation a metadata record's key derives at (ADR-0166, ADR-0167).
    /// </summary>
    private bool ReadsBeforeItsEnvelope(ObjectKey storeKey, ResolvedLocation location) =>
        BlobStoreKeys.ClassOf(storeKey) switch
        {
            BlobClass.Data => _sealedContentKeyOpener is not null,
            BlobClass.Metadata => location.BlobKeyGeneration is not null,
            _ => false,
        };

    /// <summary>
    /// A record read as format 3 frames it. Anything short of a record that
    /// verified is not an answer here, only a reason to read the envelope —
    /// including a length the guess ran past the blob's end with.
    /// </summary>
    private static async ValueTask<RecordReadResult?> ReadAssumedAsync(
        BlobReader assumed, RecordSpan span, BlobRun held, CancellationToken cancellationToken)
    {
        try
        {
            return await assumed.ReadRecordAsync(span, held, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }
    }

    /// <summary>One ranged read of a record's bytes, or null where the store would not serve them.</summary>
    private async ValueTask<BlobRun?> FetchAsync(ObjectKey storeKey, long offset, long length, CancellationToken cancellationToken)
    {
        try
        {
            return new BlobRun(
                offset, await BlobReader.ReadRangeAsync(_store, storeKey, offset, length, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// This blob's framing, opened once and held for the run: from a
    /// prefetched run that reaches offset 0 — the envelope folded into a read
    /// that was happening anyway — or from one 88-byte read of its own.
    /// </summary>
    private async ValueTask<BlobReader?> EnsureFramingAsync(
        ObjectKey storeKey, long blobLength, CancellationToken cancellationToken)
    {
        var envelopeLength = BlobReader.EnvelopeReadLength(blobLength);
        BlobReader? framing;
        BlobRun? head;
        lock (_gate)
        {
            if (_framing.TryGetValue(storeKey, out framing))
            {
                return framing;
            }

            head = RunCoveringHeld(storeKey, 0, envelopeLength);
        }

        try
        {
            framing = head is { } run
                && run.TrySlice(0, envelopeLength, out var envelope)
                ? BlobReader.OpenFramingFrom(
                    _store, storeKey, blobLength, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                    envelope, _sealedContentKeyOpener, _logger)
                : await BlobReader.OpenFramingAsync(
                    _store, storeKey, blobLength, _repositoryId, _keys.DeriveClassKey, _objectIdDeriver,
                    cancellationToken, _sealedContentKeyOpener, _logger).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }

        lock (_gate)
        {
            // Another read framed it while this one was reading the envelope.
            if (_framing.TryGetValue(storeKey, out var first))
            {
                framing.Dispose();
                return first;
            }

            _framing[storeKey] = framing;
            if (FormatVersions.HasRelocatableRecords(framing.Envelope.FormatVersion))
            {
                _framedRelocatable = true;
            }
            else
            {
                _framedOlder = true;
            }
        }

        return framing;
    }

    /// <summary>
    /// A prefetched run holding the whole of <paramref name="length"/> bytes
    /// at <paramref name="offset"/>, if one does. The length matters: a run
    /// that holds a record's first byte and not its last cannot serve it, and
    /// answering with one would turn a coalesced read into a truncated
    /// record — a damage finding about the blob, invented by the prefetch.
    /// </summary>
    /// <remarks>
    /// A run taken stays whole for the read that took it: the budget lets go
    /// of a run by forgetting it, never by reusing its bytes.
    /// </remarks>
    private BlobRun? RunCovering(ObjectKey storeKey, long offset, long length)
    {
        lock (_gate)
        {
            return RunCoveringHeld(storeKey, offset, length);
        }
    }

    private BlobRun? RunCoveringHeld(ObjectKey storeKey, long offset, long length)
    {
        if (!_prefetched.TryGetValue(storeKey, out var runs))
        {
            return null;
        }

        foreach (var run in runs)
        {
            if (offset >= run.Offset && offset + length <= run.End)
            {
                return run;
            }
        }

        return null;
    }

    /// <summary>
    /// Fetches, in as few ranged reads as the bounds allow, the records
    /// <paramref name="objectIds"/> names — the coalescing term of
    /// NFR-PERF-009. Records in one blob are grouped, sorted by offset and
    /// merged into runs under <see cref="PrefetchPolicy.CoalesceWindowBytes"/>
    /// and <see cref="PrefetchPolicy.MaximumBridgeBytes"/>. Where the blob's
    /// records may want its envelope, a run whose first record is close
    /// enough to the start reaches down to offset 0 and takes the envelope
    /// with it, which is the difference between paying two reads per blob
    /// and one. Where they will not — the reader can read them before their
    /// envelope, and the envelopes it has framed show format 3 and nothing
    /// older — the run starts at its first record (ADR-0168).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Runs are kept, not scoped to the call: a snapshot's files are
    /// prefetched one at a time and consecutive files share the blob they
    /// were written into, so a run released with its file would be fetched
    /// again by the next one — which is one read per (file, blob) pair rather
    /// than one per blob, and no budget at all. They are evicted oldest-first
    /// once <see cref="PrefetchPolicy.BudgetBytes"/> is reached, so what is
    /// held is bounded by configuration (NFR-PERF-001) rather than by the
    /// size of the plan.
    /// </para>
    /// <para>
    /// An optimisation that cannot fail a read: a record no run covers, a
    /// blob the store will not answer for, a run over the budget — each
    /// simply reads as it did before. Nothing is verified differently for
    /// having arrived in a bigger read. Without a location source there is
    /// nothing to prefetch from and this does nothing at all.
    /// </para>
    /// </remarks>
    /// <returns>How many bytes this call fetched.</returns>
    public async ValueTask<long> PrefetchAsync(
        IReadOnlyCollection<ObjectId> objectIds, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(objectIds);

        if (_locations is null)
        {
            return 0;
        }

        var fetched = 0L;

        // First-seen order, not the dictionary's: when a prefetch is larger
        // than the budget the runs taken are the ones wanted first, and the
        // rest read one at a time — which is only the right half to keep if
        // the order is the caller's.
        var wanted = new Dictionary<ObjectKey, (long BlobLength, bool ReadsBeforeItsEnvelope, List<(long Start, long End)> Spans)>();
        var order = new List<ObjectKey>();
        foreach (var objectId in objectIds.Distinct())
        {
            if (Locate(objectId) is not { } location)
            {
                continue;
            }

            if (await LocateBlobAsync(location, cancellationToken).ConfigureAwait(false) is not { } blob)
            {
                continue;
            }

            // Sized against the longest framing any container uses, because
            // the exact one is in the envelope this run may be about to
            // fetch. Over-fetching by at most 92 bytes a record beats a read
            // to find out.
            var start = (long)location.PhysicalOffset;
            var end = Math.Min(blob.Length, start + RecordFraming.MaxRecordLength(location.StoredLength));

            // Already in hand from an earlier file's prefetch, which is the
            // whole reason the runs outlive the call.
            if (RunCovering(blob.Key, start, end - start) is not null)
            {
                continue;
            }

            if (!wanted.TryGetValue(blob.Key, out var entry))
            {
                entry = (blob.Length, ReadsBeforeItsEnvelope(blob.Key, location), []);
                wanted[blob.Key] = entry;
                order.Add(blob.Key);
            }

            entry.Spans.Add((start, end));
        }

        foreach (var storeKey in order)
        {
            var (blobLength, readsBeforeItsEnvelope, spans) = wanted[storeKey];
            bool wantsEnvelope;
            lock (_gate)
            {
                wantsEnvelope = !_framing.ContainsKey(storeKey)
                    && (!readsBeforeItsEnvelope || !_framedRelocatable || _framedOlder);
            }

            foreach (var run in PlanRuns(spans, blobLength, wantsEnvelope, _prefetch))
            {
                // One call never fetches more than the budget, so a caller
                // that asks for more than can be held gets the front of what
                // it asked for rather than a buffer that evicts itself.
                if (run.End - run.Start > _prefetch.BudgetBytes || fetched >= _prefetch.BudgetBytes)
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = await BlobReader.ReadRangeAsync(
                        _store, storeKey, run.Start, run.End - run.Start, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is BlobFormatException or IOException)
                {
                    // A prefetch that cannot be served is not a finding: the
                    // records read one at a time and the footer path still
                    // has the last word on whether this blob is damaged.
                    continue;
                }

                Hold(storeKey, new BlobRun(run.Start, bytes));
                Interlocked.Increment(ref _prefetchedRuns);
                Interlocked.Add(ref _prefetchedBytes, bytes.Length);
                fetched += bytes.Length;
            }
        }

        await OpenRecordKeysAheadAsync(objectIds, cancellationToken).ConfigureAwait(false);
        return fetched;
    }

    /// <summary>
    /// Opens together the keys of the format-3 data records
    /// <paramref name="objectIds"/> names whose bytes a held run covers, for
    /// the reads that follow (ADR-0228). Each is an X25519 agreement that
    /// would otherwise be made at its read, one at a time.
    /// </summary>
    /// <remarks>
    /// A record is taken to carry a share where its blob's envelope says
    /// format 3 or later, or, with no envelope in hand, where every envelope
    /// this reader has framed did. Its share is opened by the construction
    /// the envelope's stamp names, or with none in hand by either, from one
    /// agreement. A guess that is wrong costs an agreement that does not
    /// open, never a key: the opener holds only what opened, and gives it
    /// only to a read of the same share in a container of the construction
    /// that opened it. A record whose key is held already is neither located
    /// nor sliced: a file's own prefetch, on the restore's serial loop, comes
    /// after the read ahead that opened its keys (ADR-0228 Amendment 1).
    /// </remarks>
    private async ValueTask OpenRecordKeysAheadAsync(
        IReadOnlyCollection<ObjectId> objectIds, CancellationToken cancellationToken)
    {
        if (_sealedContentKeyOpener is null || _locations is null)
        {
            return;
        }

        List<(ReadOnlyMemory<byte> Share, ObjectId ObjectId, ushort? ContainerVersion)>? shares = null;
        foreach (var objectId in objectIds.Distinct())
        {
            // Asked first, by object: a key held for it is not opened again
            // whatever share it came from, so its share is not looked for.
            if (_sealedContentKeyOpener.HoldsKeyAhead(objectId))
            {
                Interlocked.Increment(ref _recordKeysFoundHeldAhead);
                continue;
            }

            if (Locate(objectId) is not { } location
                || await LocateBlobAsync(location, cancellationToken).ConfigureAwait(false) is not { } blob
                || BlobStoreKeys.ClassOf(blob.Key) != BlobClass.Data
                || !CarriesRecordShares(blob.Key, out var containerVersion))
            {
                continue;
            }

            var shareAt = (long)location.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset;
            if (RunCovering(blob.Key, shareAt, SealedRecordKey.SealedLength) is { } run
                && run.TrySlice(shareAt, SealedRecordKey.SealedLength, out var share))
            {
                (shares ??= []).Add((share, objectId, containerVersion));
                Interlocked.Increment(ref _recordSharesFoundAhead);
            }
        }

        if (shares is not null)
        {
            _sealedContentKeyOpener.OpenRecordKeysAhead(shares);
        }
    }

    /// <summary>
    /// Whether a blob's records carry shares, and its stamp where its
    /// envelope is in hand.
    /// </summary>
    private bool CarriesRecordShares(ObjectKey storeKey, out ushort? containerVersion)
    {
        lock (_gate)
        {
            if (_framing.TryGetValue(storeKey, out var framing))
            {
                containerVersion = framing.Envelope.FormatVersion;
                return FormatVersions.HasRelocatableRecords(framing.Envelope.FormatVersion);
            }

            containerVersion = null;
            return _framedRelocatable && !_framedOlder;
        }
    }

    /// <summary>
    /// Keeps one run, evicting the oldest until the budget is met, unless a
    /// run another read fetched meanwhile already holds its bytes.
    /// </summary>
    private void Hold(ObjectKey storeKey, BlobRun run)
    {
        lock (_gate)
        {
            if (RunCoveringHeld(storeKey, run.Offset, run.Bytes.Length) is null)
            {
                HoldHeld(storeKey, run);
            }
        }
    }

    private void HoldHeld(ObjectKey storeKey, BlobRun run)
    {
        if (!_prefetched.TryGetValue(storeKey, out var runs))
        {
            runs = [];
            _prefetched[storeKey] = runs;
        }

        runs.Add(run);
        _prefetchOrder.Enqueue((storeKey, run));
        _held += run.Bytes.Length;

        while (_held > _prefetch.BudgetBytes && _prefetchOrder.Count > 1)
        {
            var (oldestKey, oldest) = _prefetchOrder.Dequeue();
            if (_prefetched.TryGetValue(oldestKey, out var held))
            {
                held.Remove(oldest);
                if (held.Count == 0)
                {
                    _prefetched.Remove(oldestKey);
                }
            }

            _held -= oldest.Bytes.Length;
        }
    }

    /// <summary>
    /// The runs one blob's wanted spans become: sorted, merged while the gap
    /// is bridgeable and the result fits the window, and — when the blob's
    /// records may want its envelope — the first run extended down to
    /// offset 0 on the same two tests, so the envelope rides a read that was
    /// happening anyway.
    /// </summary>
    private static List<(long Start, long End)> PlanRuns(
        List<(long Start, long End)> spans, long blobLength, bool wantsEnvelope, PrefetchPolicy policy)
    {
        spans.Sort((left, right) => left.Start.CompareTo(right.Start));

        List<(long Start, long End)> runs = [];
        foreach (var span in spans)
        {
            if (runs.Count == 0)
            {
                runs.Add(span);
                continue;
            }

            var current = runs[^1];
            if (span.End <= current.End)
            {
                continue;
            }

            // A lone record over the window is still one run — there is no
            // smaller read that would serve it — but two records are never
            // merged into one that exceeds it.
            if (span.Start - current.End <= policy.MaximumBridgeBytes &&
                span.End - current.Start <= policy.CoalesceWindowBytes)
            {
                runs[^1] = (current.Start, span.End);
                continue;
            }

            runs.Add(span);
        }

        if (wantsEnvelope && runs.Count > 0)
        {
            var first = runs[0];
            var envelope = BlobReader.EnvelopeReadLength(blobLength);
            if (first.Start > 0 &&
                first.Start - envelope <= policy.MaximumBridgeBytes &&
                first.End <= policy.CoalesceWindowBytes)
            {
                runs[0] = (0, first.End);
            }
        }

        return runs;
    }

    /// <summary>
    /// The bounds a prefetch coalesces under. Set before restoring when the
    /// defaults do not suit; <see cref="PrefetchPolicy"/> says what each one
    /// is protecting.
    /// </summary>
    public void UsePrefetchPolicy(PrefetchPolicy policy)
    {
        ThrowHelper.ThrowIfNull(policy);
        _prefetch = policy;
    }

    /// <summary>
    /// Whether this reader answers from a location source, and so has
    /// anything to coalesce. A caller that reads ahead to give the prefetch
    /// something to group asks this first: without a source there is nothing
    /// to group, and reading ahead would only move work earlier.
    /// </summary>
    public bool ReadsFromLocations => _locations is not null;

    /// <summary>The bounds a prefetch is coalescing under.</summary>
    public PrefetchPolicy Prefetch => _prefetch;

    /// <summary>How many coalesced reads this reader has issued.</summary>
    public int PrefetchedRuns => Volatile.Read(ref _prefetchedRuns);

    /// <summary>How many bytes those reads fetched.</summary>
    public long PrefetchedBytes => Interlocked.Read(ref _prefetchedBytes);

    /// <summary>How many records this reader has been asked for.</summary>
    public long RecordsRead => Interlocked.Read(ref _recordsRead);

    /// <summary>How many format-3 data records were read with a key opened ahead of the read (ADR-0228).</summary>
    public long RecordKeysAnsweredAhead => _sealedContentKeyOpener?.KeysAnsweredAhead ?? 0;

    /// <summary>
    /// How many format-3 data records' shares a read ahead found in the bytes
    /// it held and handed the grant to open ahead of their reads (ADR-0228).
    /// </summary>
    public long RecordSharesFoundAhead => Interlocked.Read(ref _recordSharesFoundAhead);

    /// <summary>
    /// How many records a read ahead found a key already held for, asked by
    /// object, and so did not look for their shares (ADR-0228 Amendment 1).
    /// </summary>
    public long RecordKeysFoundHeldAhead => Interlocked.Read(ref _recordKeysFoundHeldAhead);

    /// <summary>
    /// How many X25519 key agreements this reader's grant made to open sealed
    /// keys: one a share sealed under an agreement of its own, and from
    /// format 12 one a data blob whose agreement it keeps (ADR-0235 Amendment 4).
    /// </summary>
    public long KeyAgreementsMade => _sealedContentKeyOpener?.AgreementsMade ?? 0;

    /// <summary>
    /// How many padded records the blobs this reader holds of its own store
    /// took out of their raw frames without the decoder (ADR-0224 Amendment
    /// 1). A record read around to another copy is not counted.
    /// </summary>
    public long RawFramesCopied
    {
        get
        {
            lock (_gate)
            {
                return _blobReaders.Sum(reader => reader.RawFramesCopied)
                    + _framing.Values.Sum(reader => reader.RawFramesCopied)
                    + _assumed.Values.Sum(reader => reader.RawFramesCopied);
            }
        }
    }

    /// <summary>
    /// Reads records straight from the locations <paramref name="resolver"/>
    /// answers, instead of from a loaded footer — the catalogue's
    /// <c>ResolveLocation</c> at every call site (NFR-PERF-009).
    /// </summary>
    /// <remarks>
    /// A reader given one need not load at all: loading is what the fast path
    /// exists to avoid, and a blob is opened through its footer only when a
    /// fast read fails. A caller that loads anyway keeps the footer path as
    /// its fallback, which is what the corruption cases rely on.
    /// </remarks>
    public void UseLocationSource(Func<ObjectId, ResolvedLocation?> resolver)
    {
        ThrowHelper.ThrowIfNull(resolver);
        lock (_gate)
        {
            _locations = resolver;
            _remembered.Forget();
        }
    }

    /// <summary>
    /// Where <paramref name="objectId"/> is, as remembered from the source's
    /// last answer or asked of it now; only an answer is remembered.
    /// </summary>
    private ResolvedLocation? Locate(ObjectId objectId)
    {
        Func<ObjectId, ResolvedLocation?> source;
        lock (_gate)
        {
            if (_remembered.TryRecall(objectId, out var known))
            {
                return known;
            }

            source = _locations!;
        }

        ResolvedLocation? location;
        lock (_asking)
        {
            location = source(objectId);
        }

        // An answer from a source since replaced is not remembered against
        // the one that replaced it.
        if (location is not null)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_locations, source))
                {
                    _remembered.Remember(objectId, location);
                }
            }
        }

        return location;
    }

    /// <summary>How many blobs have had their framing opened, one read each.</summary>
    public int FramedBlobs
    {
        get
        {
            lock (_gate)
            {
                return _framing.Count;
            }
        }
    }

    /// <summary>How many reads the location source could not satisfy and the footer path answered.</summary>
    public int LocationFallbacks => Volatile.Read(ref _locationFallbacks);

    /// <summary>
    /// Restores a file version from its logical segment references with no
    /// assembly check: every segment verifies individually, and the computed
    /// whole-file hash is returned for the <em>caller</em> to compare. Two
    /// same-length segments swapped pass every per-part check here — prefer
    /// the overload that takes the manifest's expected hash whenever the
    /// caller has one (architecture 08 §3).
    /// </summary>
    public ValueTask<RestoreResult> RestoreAsync(
        IReadOnlyList<SegmentReference> references,
        Stream destination,
        CancellationToken cancellationToken) =>
        RestoreAsync(references, destination, expectedContentHash: default, cancellationToken);

    /// <summary>
    /// Restores a file version from its logical segment references. Nothing
    /// reaches <paramref name="destination"/> unless every segment verifies —
    /// a failed record refuses the whole restore rather than emitting a
    /// partial file (FR-RST-005) — and, when
    /// <paramref name="expectedContentHash"/> is provided, unless the
    /// assembled whole-file hash matches it, which is the only check that
    /// catches verified segments assembled in the wrong order.
    /// </summary>
    public async ValueTask<RestoreResult> RestoreAsync(
        IReadOnlyList<SegmentReference> references,
        Stream destination,
        ReadOnlyMemory<byte> expectedContentHash,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(references);
        ThrowHelper.ThrowIfNull(destination);

        var spoolPath = Path.Combine(Path.GetTempPath(), $"fbp-restore-{Guid.NewGuid():n}.spool");

        try
        {
            using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var expectedOffset = 0L;

            // The whole reference list is in hand before the loop, so the
            // records that sit next to each other in one blob are fetched
            // together rather than one read at a time (NFR-PERF-009).
            await PrefetchAsync(
                [.. references.Select(reference => reference.ObjectId)], cancellationToken).ConfigureAwait(false);

            var spool = new FileStream(spoolPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 64 * 1024, useAsync: true);
            await using (spool.ConfigureAwait(false))
            {
                foreach (var reference in references)
                {
                    if (reference.LogicalOffset != expectedOffset)
                    {
                        return new RestoreResult(false, 0, null,
                            Strings.FormatRepositoryReader_SegmentsNotContiguous(expectedOffset, reference.LogicalOffset));
                    }

                    var result = await ReadSegmentAsync(reference.ObjectId, cancellationToken).ConfigureAwait(false);

                    if (result.Outcome != RecordReadOutcome.Ok)
                    {
                        // Refuse the whole file; nothing was written to the
                        // caller's destination.
                        return new RestoreResult(false, 0, null,
                            Strings.FormatSegment_Unread(reference.LogicalOffset, result.Outcome, result.Detail));
                    }

                    if (result.Plaintext!.LongLength != reference.LogicalLength)
                    {
                        return new RestoreResult(false, 0, null,
                            Strings.FormatSegment_WrongLength(reference.LogicalOffset, result.Plaintext.Length, reference.LogicalLength));
                    }

                    await spool.WriteAsync(result.Plaintext, cancellationToken).ConfigureAwait(false);
                    wholeFile.AppendData(result.Plaintext);
                    expectedOffset += reference.LogicalLength;
                }

                var hash = new byte[32];
                wholeFile.GetHashAndReset(hash);

                // The assembly check, before a byte reaches the caller: every
                // segment passed its own verification, so a mismatch here can
                // only mean verified content assembled into the wrong file.
                if (!expectedContentHash.IsEmpty && !expectedContentHash.Span.SequenceEqual(hash))
                {
                    return new RestoreResult(false, 0, null,
                        Strings.RepositoryReader_AssemblyMismatch);
                }

                // Every segment verified: only now does anything reach the
                // caller's destination.
                spool.Position = 0;
                await spool.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);

                return new RestoreResult(true, expectedOffset, hash, null);
            }
        }
        finally
        {
            if (File.Exists(spoolPath))
            {
                File.Delete(spoolPath);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var reader in _blobReaders)
        {
            reader.Dispose();
        }

        foreach (var reader in _framing.Values)
        {
            reader.Dispose();
        }

        foreach (var reader in _assumed.Values)
        {
            reader.Dispose();
        }

        foreach (var reader in _copyFraming.Values)
        {
            reader.Dispose();
        }

        foreach (var (reader, _) in _copyFooters.Values)
        {
            reader?.Dispose();
        }

        _storeKeyDeriver?.Dispose();
        _objectIdDeriver.Dispose();
        _sealedContentKeyOpener?.Dispose();
        _aroundGate.Dispose();
    }
}
