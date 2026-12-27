using System.Runtime.CompilerServices;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Resources;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>What a forensic scan is asked to recover — a scan MUST accept a target (specification 07 §10).</summary>
public abstract record ForensicTarget
{
    private ForensicTarget()
    {
    }

    /// <summary>The whole repository.</summary>
    public sealed record Everything : ForensicTarget;

    /// <summary>A named set of object identifiers.</summary>
    public sealed record Objects(IReadOnlySet<ObjectId> Ids) : ForensicTarget;

    /// <summary>One snapshot by its 16-byte identity.</summary>
    public sealed record Snapshot(ReadOnlyMemory<byte> SnapshotId) : ForensicTarget;

    /// <summary>
    /// One path of one snapshot, a file or a folder and everything beneath
    /// it: the folders from the snapshot's root to it are read, and nothing
    /// beside them (architecture 02 §8.2). Its separator is <c>/</c>, and an
    /// empty path is the whole snapshot.
    /// </summary>
    public sealed record SnapshotPath(ReadOnlyMemory<byte> SnapshotId, string Path) : ForensicTarget;
}

/// <summary>The outcome of a forensic rebuild — a report, never a repair (07 §10).</summary>
public sealed record ForensicReport(
    int MetadataBlobsScanned,
    int DataBlobsScanned,
    int RecordsIndexed,
    bool TargetSatisfied,
    IReadOnlyList<DamageFinding> Findings)
{
    /// <summary>
    /// Whether the repository holds what the target names: the snapshot, and
    /// the path within it. A target that is not there needs nothing, and is
    /// not satisfied for that.
    /// </summary>
    public bool TargetFound { get; init; } = true;

    /// <summary>
    /// How many findings the rebuild met and recorded in the catalogue.
    /// <see cref="Findings"/> holds the first of them, up to
    /// <see cref="ForensicRebuilder.FindingsHeld"/>.
    /// </summary>
    public long FindingsRecorded
    {
        get => _findingsRecorded ?? Findings.Count;
        init => _findingsRecorded = value;
    }

    private readonly long? _findingsRecorded;

    /// <summary>
    /// Whether this rebuild resumed one cut short in the same catalogue for
    /// the same target, from its last checkpoint (ADR-0209). Its counts are
    /// the whole rebuild's; <see cref="Findings"/> holds those this run met.
    /// </summary>
    public bool Resumed { get; init; }
}

/// <summary>
/// Rebuilds the index-free way (specification 07 §10; E2/E3; FR-MAN-009,
/// FR-MAN-010, FR-MAN-014; NFR-PERF-015): every recovery footer is
/// self-contained, snapshots enumerate from a bounded prefix, and the scan
/// is <b>targeted</b> — metadata blobs first (the small class, and where the
/// graph lives), then data blobs only until the target's dependency set is
/// located. Rebuild reports and never repairs: the scan issues no put and no
/// delete, and conflicting mappings are retained as findings.
/// </summary>
public sealed class ForensicRebuilder : IDisposable
{
    private readonly IObjectStore _store;
    private readonly RepositoryId _repositoryId;
    private readonly RepositoryWriteCredential _credential;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly StoreBlobKeyDeriver _storeKeyDeriver;

    // The walk reads each metadata record from where the scan found it, with
    // the framing of its blob: the keys and the decompressor its envelope
    // implies, which the scan kept as the footer it authenticated was read
    // with (ADR-0214). Framing a blob reads nothing. A walk holds the
    // framings it used last, and lets go of them all as it ends: the scan's
    // numbers name its blobs, and no other scan's.
    private HeldFramings<BlobReader>? _framings;

    // The run the walk read last and the blob the scan numbered it in. Any
    // record of that blob it covers is read from it until the walk reads
    // another (ADR-0210): a folder's file manifests, and a subfolder's
    // records that the capture wrote between them.
    private (long Blob, BlobRun Run)? _held;

    private readonly int _footersInFlight = 8;
    private readonly int _framingsHeld = 16;
    private readonly int _locationsPerCommit = 65_536;
    private readonly int _versionsPerCommit = 65_536;
    private readonly int _findingsHeld = 1_000;
    private readonly int _footersPerCheckpoint = 64;
    private readonly long _pageCacheBytes = 32 * 1024 * 1024;

    /// <summary>
    /// How many blobs' footers the scan reads at once (architecture 02 §8.2:
    /// parallel and bounded). Each is a round trip or more to the store, and
    /// each holds its record table until it is applied, which can be 16 MiB,
    /// so the bound is what keeps the scan's memory to a configured limit
    /// (NFR-PERF-001). Footers are applied one at a time in the order the
    /// store lists them, whatever this is.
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

    /// <summary>
    /// How many findings the report holds, the first the rebuild meets. Every
    /// finding is recorded in the catalogue as it is met and the report counts
    /// them all, so a repository damaged throughout costs a rebuild no more
    /// memory than this many (NFR-PERF-001).
    /// </summary>
    public int FindingsHeld
    {
        get => _findingsHeld;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _findingsHeld = value;
        }
    }

    /// <summary>
    /// How many footers the scan applies between checkpoints, at each of
    /// which what it applied is made durable in the catalogue and how far it
    /// has got in its own file (ADR-0209). A rebuild cut short resumes from
    /// the last, so it applies again at most this many.
    /// </summary>
    public int FootersPerCheckpoint
    {
        get => _footersPerCheckpoint;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _footersPerCheckpoint = value;
        }
    }

    /// <summary>
    /// How many rows the scan writes to its own file between commits, so
    /// that a transaction there stays bounded. A test sets it low to see
    /// what a scan cut short between checkpoints had committed.
    /// </summary>
    internal int ScanWritesPerCommit { get; init; } = 262_144;

    /// <summary>
    /// How many locations the rebuild writes into the catalogue to a
    /// transaction once its scan has read every footer it will (ADR-0216),
    /// so that the catalogue's log stays bounded. A test sets it low to cut
    /// a rebuild short partway through them.
    /// </summary>
    internal int LocationsPerCommit
    {
        get => _locationsPerCommit;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _locationsPerCommit = value;
        }
    }

    /// <summary>Told, as each commit of locations ends, how many the rebuild has written.</summary>
    internal Action<long>? LocationsCommitted { get; init; }

    /// <summary>
    /// How many file versions' rows, and then how many of what they need as
    /// the walk kept it, the rebuild writes into the catalogue to a
    /// transaction once its scan has read every footer it will (ADR-0218).
    /// A test sets it low to cut a rebuild short partway through them.
    /// </summary>
    internal int VersionsPerCommit
    {
        get => _versionsPerCommit;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _versionsPerCommit = value;
        }
    }

    /// <summary>Told, as each commit of file versions' rows ends, how many the rebuild has written.</summary>
    internal Action<long>? VersionsCommitted { get; init; }

    /// <summary>What the last rebuild's scan cached, read from its connection as it began.</summary>
    internal long? ScanPageCacheBytes { get; private set; }

    /// <summary>
    /// How much of its file each of the rebuild's two SQLite connections, the
    /// catalogue's and the scan's, may cache while the rebuild runs
    /// (ADR-0213). A rebuild inserts at random places in tables that grow
    /// with the repository, and a page the cache holds is one it need not
    /// read again; the bound is what keeps that memory to a configured limit
    /// (NFR-PERF-001). The catalogue caches what it did before once the
    /// rebuild ends. Nothing leaves each connection's own.
    /// </summary>
    public long PageCacheBytes
    {
        get => _pageCacheBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _pageCacheBytes = value;
        }
    }

    /// <summary>
    /// The most one run of a folder's file manifests reads, and so the most
    /// the walk holds of them at once (ADR-0210, NFR-PERF-001). A manifest
    /// larger than this is read alone, and at nothing every record is: a
    /// test that cuts a walk at one of its reads needs a read a record.
    /// </summary>
    internal int ManifestRunBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// How many blobs' framings the walk holds, each a few keys and a
    /// decompressor's context, so that what it holds is bounded and not the
    /// repository's blobs (NFR-PERF-001).
    /// </summary>
    internal int FramingsHeld
    {
        get => _framingsHeld;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _framingsHeld = value;
        }
    }

    /// <summary>How many blobs the walks of this rebuilder have framed.</summary>
    internal long FramingsOpened => _framings?.Opened ?? 0;

    /// <summary>How many blobs' framings the rebuilder holds now: none but while it walks.</summary>
    internal int FramingsInHand => _framings?.Count ?? 0;

    /// <summary>How many file versions' manifests the walks of this rebuilder have read and recorded.</summary>
    internal long VersionsRead { get; private set; }

    /// <summary>Creates a rebuilder over the write credential — footers and keys are all a scan needs (FR-MAN-007).</summary>
    public ForensicRebuilder(IObjectStore store, RepositoryId repositoryId, RepositoryWriteCredential credential)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);

        _store = store;
        _repositoryId = repositoryId;
        _credential = credential;
        _objectIdDeriver = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
        _storeKeyDeriver = new StoreBlobKeyDeriver(credential.KeyIdKey.ToArray());
    }

    // The reader asks for a blob's STRUCTURE class, which is the metadata
    // plane for every blob — a sealed data blob's footer derives from the
    // metadata key too (ADR-0042 §2). There is no data key to hand out.
    private byte[] DeriveClassKey(BlobClass blobClass, KeyGeneration generation) =>
        blobClass == BlobClass.Metadata
            ? _credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException(Strings.ForensicRebuilder_RepositoryHoldsNoData);

    /// <summary>Runs the scan into <paramref name="target"/>.</summary>
    public async ValueTask<ForensicReport> RebuildAsync(
        Catalogue target,
        ForensicTarget scope,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(target);
        ThrowHelper.ThrowIfNull(scope);

        // Where each metadata record is, what the walk needs and the scan has
        // not yet found, and how far the scan has got are this rebuild's own:
        // the catalogue it runs into may locate objects in blobs the store
        // has since lost. They are kept in a file beside the catalogue rather
        // than in memory, because at scale M they are tens of millions of
        // objects (NFR-PERF-001), and so that a rebuild cut short resumes
        // from its last checkpoint (ADR-0209).
        using var cached = _pageCacheBytes > 0 ? target.CachePages(_pageCacheBytes) : null;
        using var scan = ForensicScan.Begin(target, ScopeOf(scope), _footersPerCheckpoint, ScanWritesPerCommit, _pageCacheBytes);
        ScanPageCacheBytes = scan.PageCacheBytes;
        var counted = scan.Counted;
        var findings = new HeldFindings(_findingsHeld, counted.FindingsMet);

        // Phase 1: metadata blobs — the bounded class carrying the whole
        // graph. Always scanned in full; it is small by construction.
        if (scan.At == ForensicScan.Stage.MetadataFooters)
        {
            var listed = ListedAsync(ObjectPrefix.Parse("blobs/meta/"), scan.ResumeAfter, passOver: null, cancellationToken);
            await foreach (var footer in ReadAheadAsync(listed, cancellationToken).ConfigureAwait(false))
            {
                var records = Apply(target, scan, footer, findings, reader =>
                {
                    var envelope = new byte[reader.Envelope.EnvelopeLength];
                    reader.Envelope.WriteTo(envelope);
                    scan.NoteFound(reader.Envelope.BlobId, footer.Entry.Length, envelope, reader.RecordTable);
                });
                counted = counted with
                {
                    MetadataBlobs = counted.MetadataBlobs + 1,
                    RecordsIndexed = counted.RecordsIndexed + records,
                    FindingsMet = findings.Recorded,
                };
                scan.FooterApplied(footer.Entry.ResumeToken, counted);
            }
        }

        // Resolve the target's needed object identifiers from the graph. A
        // walk cut short resumes at the folders it had not committed.
        bool found;
        long needed;
        if (scan.At >= ForensicScan.Stage.Hints)
        {
            found = scan.TargetFound;
            needed = scan.Needed();
        }
        else
        {
            scan.BeginWalk(counted);
            findings.SettleAll();
            _framings ??= new HeldFramings<BlobReader>(_framingsHeld);
            try
            {
                found = await ResolveTargetAsync(target, scan, scope, findings, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ReleaseFramings();
            }

            needed = scan.EndWalk(found, counted with { FindingsMet = findings.Recorded });
            counted = scan.Counted;
        }

        // Phase 2a: the blobs the placement hints name (06 §10, ADR-0240). A
        // targeted rebuild that still needs data objects reads where the
        // backups that created them put them, and those blobs' footers
        // before any other: the listing's order is the store keys', which
        // say nothing of what a blob holds. A hint is never evidence. Each
        // footer is applied as the listing would apply it and strikes only
        // what its own authenticated table holds, and a blob a hint named
        // that is gone or will not read is the listing's to meet. A whole
        // rebuild reads every footer, so it reads no hint.
        var targeted = scope is not ForensicTarget.Everything;
        if (scan.At == ForensicScan.Stage.Hints)
        {
            if (targeted && needed > 0)
            {
                await NoteHintedBlobsAsync(scan, cancellationToken).ConfigureAwait(false);
            }

            scan.BeginHintedFooters(counted);
        }

        if (scan.At == ForensicScan.Stage.HintedFooters)
        {
            if (targeted && needed > 0)
            {
                await foreach (var footer in ReadAheadAsync(HintedAsync(scan, scan.ResumeAfter, cancellationToken), cancellationToken).ConfigureAwait(false))
                {
                    if (footer.Reader is null)
                    {
                        continue;
                    }

                    var records = Apply(target, scan, footer, findings, reader =>
                        needed -= scan.StrikeNeeded(reader.RecordTable.Select(record => record.ObjectId)));
                    scan.HintedRead(footer.Entry.Key);
                    counted = counted with
                    {
                        DataBlobs = counted.DataBlobs + 1,
                        RecordsIndexed = counted.RecordsIndexed + records,
                        FindingsMet = findings.Recorded,
                    };
                    scan.FooterApplied(footer.Entry.ResumeToken, counted);

                    if (needed == 0)
                    {
                        break;
                    }
                }
            }

            scan.BeginDataFooters(counted);
        }

        // Phase 2b: data blobs — ordered scanning that stops the moment the
        // target's dependency set is located (07 §10's targeting rule;
        // restore becomes possible without waiting for the full repository).
        // A targeted rebuild's footers each strike only their own records
        // from what is needed, so it stops at the footer that satisfies it,
        // and what a footer costs does not grow with what the scan has found.
        // A blob whose footer a hint led the scan to is not read again.
        if (scan.At == ForensicScan.Stage.DataFooters && (scope is ForensicTarget.Everything || needed > 0))
        {
            var listed = ListedAsync(
                ObjectPrefix.Parse("blobs/data/"), scan.ResumeAfter, targeted ? scan.WasHintedRead : null, cancellationToken);
            await foreach (var footer in ReadAheadAsync(listed, cancellationToken).ConfigureAwait(false))
            {
                var records = Apply(target, scan, footer, findings, reader =>
                {
                    if (needed > 0 && scope is not ForensicTarget.Everything)
                    {
                        needed -= scan.StrikeNeeded(reader.RecordTable.Select(record => record.ObjectId));
                    }
                });
                counted = counted with
                {
                    DataBlobs = counted.DataBlobs + 1,
                    RecordsIndexed = counted.RecordsIndexed + records,
                    FindingsMet = findings.Recorded,
                };
                scan.FooterApplied(footer.Entry.ResumeToken, counted);

                if (scope is not ForensicTarget.Everything && needed == 0)
                {
                    break;
                }
            }
        }

        // A whole rebuild reads every data footer whatever it still needs, so
        // it strikes what they located from what is needed once, after the
        // last, rather than as it reads each (ADR-0217).
        if (scope is ForensicTarget.Everything && scan.At == ForensicScan.Stage.DataFooters)
        {
            needed = scan.StrikeLocated();
        }

        // Phase 3: what the footers located, kept in the scan's file as each
        // was read, written into the catalogue in key order now that every
        // footer the scan will read is read (ADR-0216). Inserted as the
        // footers came, each location landed on a page of its own once the
        // catalogue outgrew its cache; in key order each page is filled
        // once. A rebuild cut short from here resumes here.
        scan.BeginLocations(counted);

        // Anything still needed after the scan is genuinely missing (01 §5:
        // a missing referenced object is a damage finding, never an inferred
        // invalid reference). A rebuild cut short while it reported them, or
        // after, reports them all again, and the catalogue holds each once.
        foreach (var missing in scan.EachNeeded())
        {
            var finding = new DamageFinding(
                DamageKind.MissingBlob,
                Strings.FormatForensicRebuilder_ObjectMissing(missing));
            findings.Add(finding);
            target.RecordFinding(finding, missing);
        }

        scan.NoteWritten(target.WriteForensicLedger(scan.StagedDeltas()));
        target.WriteForensicLocations(scan, _locationsPerCommit, LocationsCommitted);
        target.WriteForensicVersions(scan, _versionsPerCommit, VersionsCommitted);
        target.WriteForensicContents(scan.StagedContents(), _versionsPerCommit, committed: null);

        target.SetSource("forensic-rebuild");
        scan.Complete();

        return new ForensicReport(
            checked((int)counted.MetadataBlobs), checked((int)counted.DataBlobs), checked((int)counted.RecordsIndexed), found && needed == 0, findings.Held)
        {
            TargetFound = found,
            FindingsRecorded = findings.Recorded,
            Resumed = scan.Resumed,
        };
    }

    /// <summary>
    /// What a scan is for, as its file records it, so that only a rebuild for
    /// the same target resumes it.
    /// </summary>
    private static string ScopeOf(ForensicTarget scope) => scope switch
    {
        ForensicTarget.Everything => "everything",
        ForensicTarget.Snapshot snapshot => "snapshot " + Convert.ToHexStringLower(snapshot.SnapshotId.Span),
        ForensicTarget.SnapshotPath path => "path " + Convert.ToHexStringLower(path.SnapshotId.Span) + " " + path.Path,
        ForensicTarget.Objects objects => "objects " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            [.. objects.Ids.Select(id => id.ToArray()).Order(Comparer<byte[]>.Create((x, y) => x.AsSpan().SequenceCompareTo(y))).SelectMany(id => id)])),
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>The first findings a rebuild meets, up to a bound, and how many it met.</summary>
    private sealed class HeldFindings(int bound, long alreadyMet)
    {
        private readonly List<DamageFinding> _held = [];

        public IReadOnlyList<DamageFinding> Held => _held;

        public long Recorded { get; private set; } = alreadyMet;

        /// <summary>
        /// How many of <see cref="Recorded"/> a resumed walk would not meet
        /// again: those met before the walk, and those met in a tree it has
        /// walked whole.
        /// </summary>
        public long Settled { get; private set; } = alreadyMet;

        public void SettleAll() => Settled = Recorded;

        public void Settle(long count) => Settled += count;

        public void Add(DamageFinding finding)
        {
            Recorded++;
            if (_held.Count < bound)
            {
                _held.Add(finding);
            }
        }
    }

    /// <summary>A blob's footer as read, or why it could not be.</summary>
    private sealed record OpenedFooter(ObjectEntry Entry, BlobReader? Reader, BlobFormatException? Damage);

    /// <summary>
    /// The blobs under <paramref name="prefix"/>, in the order the store
    /// lists them, but for those <paramref name="passOver"/> says are read.
    /// </summary>
    private async IAsyncEnumerable<ObjectEntry> ListedAsync(
        ObjectPrefix prefix,
        string? resumeAfter,
        Func<ObjectKey, bool>? passOver,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in _store.ListAsync(prefix, new ListOptions { ResumeAfter = resumeAfter }, cancellationToken).ConfigureAwait(false))
        {
            if (passOver is null || !passOver(entry.Key))
            {
                yield return entry;
            }
        }
    }

    /// <summary>The data blobs the hints named, in key order, after <paramref name="resumeAfter"/>.</summary>
    private static async IAsyncEnumerable<ObjectEntry> HintedAsync(
        ForensicScan scan, string? resumeAfter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var entry in scan.EachHinted(resumeAfter))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>
    /// The footers of <paramref name="entries"/>, in their order, with up to
    /// <see cref="FootersInFlight"/> being read at once. A consumer that
    /// stops early leaves those it had not taken read and dropped, never
    /// applied.
    /// </summary>
    private async IAsyncEnumerable<OpenedFooter> ReadAheadAsync(
        IAsyncEnumerable<ObjectEntry> entries, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<Task<OpenedFooter>>();
        try
        {
            await foreach (var entry in entries.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue(OpenFooterAsync(entry, ahead.Token));
                if (pending.Count == FootersInFlight)
                {
                    yield return await pending.Dequeue().ConfigureAwait(false);
                }
            }

            while (pending.Count > 0)
            {
                yield return await pending.Dequeue().ConfigureAwait(false);
            }
        }
        finally
        {
            await ahead.CancelAsync().ConfigureAwait(false);
            var dropped = pending.ToArray();
            await ((Task)Task.WhenAll(dropped)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach (var footer in dropped)
            {
                if (footer.IsCompletedSuccessfully)
                {
                    footer.Result.Reader?.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Notes, for each placement hint part in the store, the blobs it names
    /// as holding something the rebuild still needs (06 §10, ADR-0240). Every
    /// part is read, whatever snapshot wrote it: a part names only what its
    /// own publication created, so what one snapshot holds can be named by
    /// any part, and a rebuild that knows no index knows no order to read
    /// them in. A part that will not read, authenticate or parse, or whose
    /// body disagrees with its key, is passed over, and is never a finding.
    /// </summary>
    private async ValueTask NoteHintedBlobsAsync(ForensicScan scan, CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<Task<PlacementHint?>>();
        try
        {
            await foreach (var entry in _store.ListAsync(MetadataStoreKeys.PlacementHintsPrefix, ListOptions.Default, cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue(ReadPlacementHintAsync(entry, ahead.Token));
                if (pending.Count == FootersInFlight)
                {
                    Note(await pending.Dequeue().ConfigureAwait(false));
                }
            }

            while (pending.Count > 0)
            {
                Note(await pending.Dequeue().ConfigureAwait(false));
            }
        }
        finally
        {
            await ahead.CancelAsync().ConfigureAwait(false);
            await ((Task)Task.WhenAll(pending)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        void Note(PlacementHint? hint)
        {
            if (hint is null)
            {
                return;
            }

            PlacedBlob? last = null;
            foreach (var placement in hint.Placements)
            {
                if (!ReferenceEquals(placement.Blob, last) && scan.IsNeeded(placement.ObjectId))
                {
                    scan.NoteHinted(
                        BlobStoreKeys.ForBlob(BlobClass.Data, _storeKeyDeriver.Derive(placement.Blob.BlobId)),
                        placement.Blob.Length);
                    last = placement.Blob;
                }
            }
        }
    }

    /// <summary>
    /// One placement hint part, opened and checked against the key it was
    /// listed under, or null when it is not one this rebuild can believe.
    /// </summary>
    private async Task<PlacementHint?> ReadPlacementHintAsync(ObjectEntry entry, CancellationToken cancellationToken)
    {
        // A standalone metadata object is never larger than this, so a part
        // that claims more is passed over before its bytes are held.
        if (entry.Length > FormatLimits.MaxMetadataObjectSize)
        {
            return null;
        }

        byte[] bytes;
        using (var read = await _store.OpenReadAsync(entry.Key, range: null, cancellationToken).ConfigureAwait(false))
        {
            if (read.Outcome != OpenReadOutcome.Found)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        try
        {
            var record = StandaloneRecordFraming.Parse(bytes);
            if (record.Header.ObjectType != ObjectType.PlacementHint)
            {
                return null;
            }

            var metadataKey = DeriveClassKey(BlobClass.Metadata, record.KeyGeneration);
            PlacementHint hint;
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, _repositoryId, metadataKey, out var plaintext))
                {
                    return null;
                }

                hint = PlacementHintCodec.Decode(plaintext);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }

            // The store key is not covered by the AEAD, so the publication
            // and part it promises are claims only the body authenticates.
            return string.Equals(
                MetadataStoreKeys.PlacementHint(hint.PublicationId.Span, hint.Part).Value, entry.Key.Value, StringComparison.Ordinal)
                ? hint
                : null;
        }
        catch (Exception exception) when (exception is FormatException or ManifestValidationException)
        {
            return null;
        }
    }

    private async Task<OpenedFooter> OpenFooterAsync(ObjectEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            var reader = await BlobReader.OpenAsync(
                _store, entry.Key, entry.Length, _repositoryId, DeriveClassKey, _objectIdDeriver, cancellationToken)
                .ConfigureAwait(false);
            return new OpenedFooter(entry, reader, null);
        }
        catch (BlobFormatException exception)
        {
            return new OpenedFooter(entry, null, exception);
        }
    }

    /// <summary>
    /// Records one blob's footer into <paramref name="target"/>, keeps what
    /// it locates in <paramref name="scan"/> until the scan ends (ADR-0216),
    /// hands its reader to <paramref name="found"/>, and answers how many
    /// records it holds.
    /// </summary>
    private int Apply(
        Catalogue target,
        ForensicScan scan,
        OpenedFooter footer,
        HeldFindings findings,
        Action<BlobReader> found)
    {
        var (entry, reader, damage) = footer;
        if (reader is null)
        {
            // A damaged container is a finding, scoped to the blob — the
            // scan continues; corruption is local (04 §7).
            var finding = new DamageFinding(DamageKind.CorruptRecord, Strings.FormatForensicRebuilder_BlobUnreadable(entry.Key, damage!.Message));
            findings.Add(finding);
            target.RecordFinding(finding);
            return 0;
        }

        using (reader)
        {
            target.RecordBlob(
                reader.Envelope.BlobId,
                _storeKeyDeriver.Derive(reader.Envelope.BlobId),
                reader.Envelope.BlobClass,
                reader.Envelope.KeyGeneration,
                reader.RecordTable.Count,
                entry.Length,
                digest: default);

            // Forensic provenance: the envelope's writer and counter, and no
            // index generation — deterministic, footer-derived, and below any
            // entry a format-4 writer published (07 §10 reports; precedence
            // still decides).
            //
            // One delta for the whole blob, not one per record. The
            // catalogue's delta ledger is UNIQUE (writer_id, sequence) and
            // every record of a blob shares the blob's counter, so a delta
            // per record would be taken for a re-application of the first
            // and every record after it would be dropped — a rebuild that
            // reported a complete index holding one record per blob.
            scan.StageLocations(
                DeltaId.FromBytes(System.Security.Cryptography.SHA256.HashData(
                    reader.Envelope.BlobId.ToArray()).AsSpan(0, 16)),
                new IndexDelta
                {
                    WriterId = reader.Envelope.WriterId,
                    Sequence = reader.Envelope.BlobCounter,
                    Generation = reader.Envelope.KeyGeneration.Value,
                    Entries =
                    [
                        .. reader.RecordTable.Select(record => new IndexEntry(
                            record.ObjectId,
                            reader.Envelope.BlobId,
                            record.PhysicalOffset,
                            record.StoredLength,
                            record.CompressionProfileValue,
                            record.EncryptionProfileValue,
                            IndexEntryType.Insertion)),
                    ],
                });

            found(reader);
            return reader.RecordTable.Count;
        }
    }

    /// <summary>
    /// Resolves the object identifiers the target needs, walking snapshots →
    /// trees → file versions → segments through the metadata records the scan
    /// found.
    /// </summary>
    /// <returns>
    /// Whether the repository holds the snapshot and the path the target
    /// names. The identifiers are noted in <paramref name="catalogue"/>.
    /// </returns>
    private async ValueTask<bool> ResolveTargetAsync(
        Catalogue catalogue,
        ForensicScan scan,
        ForensicTarget scope,
        HeldFindings findings,
        CancellationToken cancellationToken)
    {
        if (scope is ForensicTarget.Objects objects)
        {
            scan.NoteNeeded(objects.Ids);
            return true;
        }

        ReadOnlyMemory<byte>? wanted = null;
        PathTarget? confined = null;
        if (scope is ForensicTarget.Snapshot snapshot)
        {
            wanted = snapshot.SnapshotId;
        }
        else if (scope is ForensicTarget.SnapshotPath target)
        {
            wanted = target.SnapshotId;
            confined = new PathTarget(target.Path);
        }

        var matched = false;
        var snapshots = ObjectPrefix.Parse("snapshots/");
        if (wanted is { } named)
        {
            // A snapshot is filed under a key ending in its identifier (01
            // §2), so the keys that name the target are read first, and the
            // rest only when none of them holds it: a key is never evidence
            // of what is under it (ADR-0243).
            await foreach (var (entry, content) in ListingReadAhead.ReadAsync(
                _store,
                _store.ListAsync(snapshots, ListOptions.Default, cancellationToken)
                    .Where(listed => MetadataStoreKeys.NamesSnapshot(listed.Key, named.Span)),
                ListingReadAhead.DefaultInFlight,
                cancellationToken).ConfigureAwait(false))
            {
                matched |= content is { } bytes
                    && await ProjectSnapshotAsync(entry.Key, bytes, wanted, catalogue, scan, confined, findings, cancellationToken)
                        .ConfigureAwait(false);
            }

            if (!matched)
            {
                await foreach (var (entry, content) in ListingReadAhead.ReadAsync(
                    _store,
                    _store.ListAsync(snapshots, ListOptions.Default, cancellationToken)
                        .Where(listed => !MetadataStoreKeys.NamesSnapshot(listed.Key, named.Span)),
                    ListingReadAhead.DefaultInFlight,
                    cancellationToken).ConfigureAwait(false))
                {
                    matched |= content is { } bytes
                        && await ProjectSnapshotAsync(entry.Key, bytes, wanted, catalogue, scan, confined, findings, cancellationToken)
                            .ConfigureAwait(false);
                }
            }
        }
        else
        {
            await foreach (var (entry, content) in ListingReadAhead.ReadAsync(
                _store, snapshots, ListingReadAhead.DefaultInFlight, cancellationToken).ConfigureAwait(false))
            {
                if (content is { } bytes)
                {
                    await ProjectSnapshotAsync(entry.Key, bytes, wanted, catalogue, scan, confined, findings, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        return wanted is null || (matched && (confined is null || confined.Reached));
    }

    /// <summary>
    /// Decodes the snapshot read from <paramref name="key"/> and, where it is
    /// the one <paramref name="wanted"/> names or none is named, projects it
    /// and walks its tree.
    /// </summary>
    /// <returns>Whether it was projected.</returns>
    private async ValueTask<bool> ProjectSnapshotAsync(
        ObjectKey key,
        byte[] bytes,
        ReadOnlyMemory<byte>? wanted,
        Catalogue catalogue,
        ForensicScan scan,
        PathTarget? confined,
        HeldFindings findings,
        CancellationToken cancellationToken)
    {

        DecodedSnapshot decoded;
        try
        {
            var record = StandaloneRecordFraming.Parse(bytes);
            var metadataKey = _credential.DeriveMetadataKey(record.KeyGeneration);
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, _repositoryId, metadataKey, out var plaintext))
                {
                    var finding = new DamageFinding(
                        DamageKind.CorruptRecord, Strings.FormatForensicRebuilder_SnapshotNotAuthenticated(key));
                    findings.Add(finding);
                    catalogue.RecordFinding(finding);
                    return false;
                }

                decoded = SnapshotManifestCodec.Decode(plaintext);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }
        }
        catch (FormatException exception)
        {
            var finding = new DamageFinding(
                DamageKind.CorruptRecord, Strings.FormatForensicRebuilder_SnapshotUnreadable(key, exception.Message));
            findings.Add(finding);
            catalogue.RecordFinding(finding);
            return false;
        }

        if (wanted is { } id && !decoded.Manifest.SnapshotId.Span.SequenceEqual(id.Span))
        {
            return false;
        }

        // Project the snapshot row — with the signature's verdict — so
        // the rebuilt catalogue answers `snapshots` (schema v2).
        int signatureState;
        using (var signer = RepositorySigner.Create(
            _credential, new KeyGeneration((uint)decoded.Manifest.PublicationGeneration)))
        {
            signatureState = signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span) ? 1 : 2;
        }

        var snapshotObjectId = _objectIdDeriver.Derive(ObjectType.SnapshotManifest, ContentHasher.Hash(
            SnapshotManifestCodec.Encode(decoded.Manifest, decoded.Signature.Span)));
        catalogue.RecordSnapshot(
            decoded.Manifest.SnapshotId.Span,
            decoded.Manifest.DeviceId.Span,
            decoded.Manifest.BackupSetId.Span,
            snapshotObjectId,
            decoded.Manifest.RootTree,
            decoded.Manifest.PublicationGeneration,
            decoded.Manifest.CaptureStatus,
            signatureState,
            decoded.Manifest.CaptureCompletedAt,
            decoded.Manifest.ConsistencyMethod,
            decoded.Manifest.ObservedClockSkewMs);

        // What the snapshot is made of besides its files, as the capture
        // records it, so damage to one of its own records can be traced
        // to it from a catalogue rebuilt from blobs alone (FR-VER-005).
        List<ObjectId> structure = [snapshotObjectId, decoded.Manifest.PolicyManifest];
        if (decoded.Manifest.ErrorManifest is { } errors)
        {
            structure.Add(errors);
        }

        // Walk root tree → subdirectories → file versions → segments
        // through the metadata records the scan found, projecting the
        // paths. Each folder, and the access time it states, goes in after
        // the row and the folders that reach it (ADR-0151, ADR-0153).
        // Each version the walk reads is a row and its contents, kept in
        // the scan until the end (ADR-0218); the folders and findings go
        // into one batch, which commits every few thousand versions.
        using (catalogue.Batch(committed: () => scan.WalkCommitted(findings.Settled)))
        {
            await WalkTreeAsync(decoded.Manifest.RootTree, prefix: string.Empty, findings, catalogue, scan, confined, cancellationToken)
                .ConfigureAwait(false);
        }

        catalogue.RecordSnapshotStructure(decoded.Manifest.SnapshotId.Span, structure);
        return true;
    }

    /// <summary>
    /// The path a walk is confined to, and whether the walk reached it. The
    /// folders leading to it are read, and everything at or beneath it.
    /// </summary>
    private sealed class PathTarget(string path)
    {
        private readonly string _path = path.Trim('/');

        public bool Reached { get; set; }

        /// <summary>Whether <paramref name="entry"/> is the target or lies beneath it.</summary>
        public bool Holds(string entry) =>
            _path.Length == 0
            || string.Equals(entry, _path, StringComparison.Ordinal)
            || entry.StartsWith(_path + "/", StringComparison.Ordinal);

        /// <summary>Whether <paramref name="folder"/> is a folder on the way to the target.</summary>
        public bool Leads(string folder) => _path.StartsWith(folder + "/", StringComparison.Ordinal);

        /// <summary>Notes the walk reaching <paramref name="entry"/>, if it is the target.</summary>
        public void Note(string entry)
        {
            if (string.Equals(entry, _path, StringComparison.Ordinal))
            {
                Reached = true;
            }
        }

        /// <summary>Whether the target is the root, which every walk reaches.</summary>
        public bool IsRoot => _path.Length == 0;
    }

    /// <summary>
    /// Walks the folder whose head tree is <paramref name="treeId"/>: reads its
    /// whole chain, records the folder, and then reads what it holds,
    /// descending into each subfolder.
    /// </summary>
    private async ValueTask WalkTreeAsync(
        ObjectId treeId,
        string prefix,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        PathTarget? target,
        CancellationToken cancellationToken)
    {
        if (target is { IsRoot: true })
        {
            target.Reached = true;
        }

        // A tree is named by its content, so one this rebuild has walked
        // whole holds nothing a second walk would find: its folder, its
        // versions and what they need are recorded, and so is any damage the
        // first walk met. A walk confined to a path reads only part of a
        // tree, so it neither skips one nor counts as having walked it.
        if (target is null && scan.IsWalked(treeId))
        {
            return;
        }

        // Noted as walked once everything beneath it is recorded, and so
        // committed with it, a tree a walk cut short had noted is one the
        // catalogue holds whole, and the findings met in it are not met
        // again (ADR-0209 Amendment 1).
        var metAtEntry = findings.Recorded;
        var settledAtEntry = findings.Settled;
        void Walked()
        {
            if (target is null)
            {
                scan.MarkWalked(treeId);
                findings.Settle(findings.Recorded - metAtEntry - (findings.Settled - settledAtEntry));
            }
        }

        // A sharded folder's entries span its chain, and all are its head's.
        // Each piece is recorded, and what it names walked, before the next
        // is read, so the walk holds a piece for each folder on its way down
        // and not a folder's whole chain (ADR-0207 Amendment 4). Each is
        // recorded before anything beneath it, so each folder the catalogue
        // holds is reached from the snapshot's row through folders it holds.
        ObjectId? next = treeId;
        var head = true;
        while (next is { } current)
        {
            if (!head)
            {
                // Named before it is read, so a continuation that will not
                // read is still traced to the snapshots holding its head
                // (ADR-0204).
                catalogue.RecordTreeContinuations([(treeId, current)]);
            }

            var plaintext = await ReadMetadataRecordAsync(current, scan, cancellationToken).ConfigureAwait(false);
            if (plaintext is null)
            {
                var finding = new DamageFinding(
                    DamageKind.MissingIndexObject, Strings.FormatForensicRebuilder_TreeMissing(current));
                findings.Add(finding);
                catalogue.RecordFinding(finding, current);
                break;
            }

            var piece = TreeManifestCodec.Decode(plaintext);
            if (piece.Metadata?.AccessedAt is { } accessedAt)
            {
                catalogue.RecordDirectoryAccessTimes([(current, accessedAt)]);
            }

            catalogue.RecordFolderPiece(treeId, piece.Entries.Select(entry =>
                new CatalogueFolderEntry(System.Text.Encoding.UTF8.GetString(entry.Name.Span), entry.EntryKind, entry.ObjectId)));
            head = false;
            next = piece.Continuation;
            await WalkEntriesAsync(piece, prefix, findings, catalogue, scan, target, cancellationToken).ConfigureAwait(false);
        }

        Walked();
    }

    /// <summary>
    /// Walks what one piece of a folder's chain names: records each file
    /// version, and then descends into each subfolder.
    /// </summary>
    private async ValueTask WalkEntriesAsync(
        TreeManifest piece,
        string prefix,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        PathTarget? target,
        CancellationToken cancellationToken)
    {
        // The versions of this piece the walk reads, where the scan found
        // each, and the subfolders it descends into.
        List<(ObjectId Version, ForensicScan.Found Where)> files = [];
        List<(ObjectId Tree, string Path)> folders = [];
        foreach (var entry in piece.Entries)
        {
            var path = PathOf(prefix, entry);

            // Confined to a path, the walk records this folder whole, a piece
            // at a time, and reads only what is on the way to the path or
            // beneath it.
            target?.Note(path);
            var directory = entry.EntryKind == EntryKind.DirectoryPlaceholder;
            if (target is not null && !target.Holds(path) && !(directory && target.Leads(path)))
            {
                continue;
            }

            // A subdirectory entry names its child tree manifest
            // (ADR-0026 §Decision 6) — the walk descends it.
            if (directory)
            {
                folders.Add((entry.ObjectId, path));
            }
            else if (scan.FoundIn(entry.ObjectId) is { } where)
            {
                // A version is named by its content, so one this rebuild has
                // recorded whole holds nothing a second read would find, in
                // whichever folder names it (ADR-0215).
                if (!where.Walked)
                {
                    files.Add((entry.ObjectId, where));
                }
            }
            else
            {
                await RecordVersionAsync(entry.ObjectId, where: null, manifestBytes: null, findings, catalogue, scan, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        await ReadVersionsAsync(files, findings, catalogue, scan, cancellationToken).ConfigureAwait(false);

        foreach (var (tree, path) in folders)
        {
            await WalkTreeAsync(tree, path, findings, catalogue, scan, target, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads and records the versions <paramref name="files"/> names, a blob
    /// at a time and in the order each blob holds them, so that those lying
    /// together are read in one run (ADR-0210, ADR-0214). A folder of a set
    /// that changes a few files between backups names its others' versions
    /// in the blobs of the snapshots that wrote them.
    /// </summary>
    private async ValueTask ReadVersionsAsync(
        List<(ObjectId Version, ForensicScan.Found Where)> files,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        CancellationToken cancellationToken)
    {
        files.Sort((x, y) => x.Where.Blob != y.Where.Blob
            ? x.Where.Blob.CompareTo(y.Where.Blob)
            : x.Where.Entry.PhysicalOffset.CompareTo(y.Where.Entry.PhysicalOffset));

        for (var index = 0; index < files.Count; index++)
        {
            var (version, where) = files[index];
            if (!Holds(where, scan))
            {
                await HoldRunAsync(files, index, scan, cancellationToken).ConfigureAwait(false);
            }

            var manifestBytes = await ReadFoundAsync(where, scan, cancellationToken).ConfigureAwait(false);
            await RecordVersionAsync(version, where, manifestBytes, findings, catalogue, scan, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether the held run covers the record the scan found at <paramref name="where"/>.</summary>
    private bool Holds(ForensicScan.Found where, ForensicScan scan) =>
        _held is { } held &&
        held.Blob == where.Blob &&
        held.Run.TrySlice((long)where.Entry.PhysicalOffset, Framing(where.Blob, scan).RecordLength(where.Entry), out _);

    /// <summary>
    /// Holds a run of the blob <paramref name="files"/>[<paramref name="from"/>]
    /// lies in: from that record to the end of the furthest after it in the
    /// same blob that ends within <see cref="ManifestRunBytes"/> of it.
    /// </summary>
    private async ValueTask HoldRunAsync(
        List<(ObjectId Version, ForensicScan.Found Where)> files, int from, ForensicScan scan, CancellationToken cancellationToken)
    {
        var blob = files[from].Where.Blob;
        var framing = Framing(blob, scan);
        var start = (long)files[from].Where.Entry.PhysicalOffset;
        var end = start + framing.RecordLength(files[from].Where.Entry);
        for (var next = from + 1; next < files.Count && files[next].Where.Blob == blob; next++)
        {
            var entry = files[next].Where.Entry;
            var through = (long)entry.PhysicalOffset + framing.RecordLength(entry);
            if (through - start > ManifestRunBytes)
            {
                break;
            }

            end = Math.Max(end, through);
        }

        _held = null;
        try
        {
            _held = (blob, new BlobRun(
                start, await BlobReader.ReadRangeAsync(_store, framing.StoreKey, start, end - start, cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            // A run that will not read leaves each record to be read alone,
            // which says what is wrong with it, if anything is.
        }
    }

    /// <summary>
    /// Records the version <paramref name="versionId"/> from its manifest,
    /// and needs what it names; a manifest that did not read is a finding.
    /// </summary>
    private async ValueTask RecordVersionAsync(
        ObjectId versionId,
        ForensicScan.Found? where,
        byte[]? manifestBytes,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        CancellationToken cancellationToken)
    {
        if (manifestBytes is null)
        {
            var finding = new DamageFinding(
                DamageKind.MissingIndexObject, Strings.FormatForensicRebuilder_VersionMissing(versionId));
            findings.Add(finding);
            catalogue.RecordFinding(finding, versionId);
            return;
        }

        VersionsRead++;
        var metAtEntry = findings.Recorded;
        var manifest = FileVersionManifestCodec.Decode(manifestBytes);
        // The version's row and what it needs wait in the scan, and are
        // written into the catalogue in key order once every footer is read
        // (ADR-0218); written as the walk met them, each landed on leaves of
        // the catalogue's own. The batch still commits as often as before.
        scan.StageVersion(
            versionId,
            manifest.LogicalLength,
            manifest.Metadata.ModifiedAt,
            hasAlternateStreams: manifest.Metadata.AlternateStreams.Count > 0,
            metadataDigest: FileVersionManifestCodec.MetadataDigest(manifest.Metadata, MetadataRules.FileFlagsOf(manifest.CaptureDiagnostics)));
        scan.StageContents(versionId, manifest.ContentObjects());
        catalogue.CountBatchedVersion();

        scan.NoteNeeded(manifest.SegmentReferences.Select(reference => reference.ObjectId)
            .Concat(manifest.Metadata.AlternateStreams.Select(stream => stream.ObjectId)));

        await WalkRunsAsync(versionId, manifest, findings, catalogue, scan, cancellationToken)
            .ConfigureAwait(false);

        // One that met a finding is met again in each folder that names it,
        // as a version that did not read is.
        if (findings.Recorded == metAtEntry && where is { } found)
        {
            scan.MarkVersionWalked(found);
        }
    }

    /// <summary>
    /// Reads a large file's runs, which are metadata as its manifest is, and
    /// needs every segment they name as it needs the manifest's own (ADR-0202).
    /// A run that will not read, or does not follow the one before it, is a
    /// finding against it.
    /// </summary>
    private async ValueTask WalkRunsAsync(
        ObjectId versionId,
        FileVersionManifest manifest,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var run in ReferenceRunReader.ReadAsync(
                manifest, (runId, token) => ReadRunAsync(runId, scan, token), cancellationToken).ConfigureAwait(false))
            {
                scan.StageContents(versionId, run.SegmentReferences.Select(reference => reference.ObjectId));
                scan.NoteNeeded(run.SegmentReferences.Select(reference => reference.ObjectId));
            }
        }
        catch (ReferenceRunMissingException lost)
        {
            var finding = new DamageFinding(DamageKind.MissingIndexObject, Strings.FormatForensicRebuilder_VersionUnread(versionId, lost.Message));
            findings.Add(finding);
            catalogue.RecordFinding(finding, lost.RunId);
        }
        catch (ManifestValidationException damaged)
        {
            var finding = new DamageFinding(DamageKind.CorruptRecord, Strings.FormatForensicRebuilder_VersionUnread(versionId, damaged.Message));
            findings.Add(finding);
            catalogue.RecordFinding(finding, versionId);
        }
    }

    private async ValueTask<ReadOnlyMemory<byte>?> ReadRunAsync(
        ObjectId runId, ForensicScan scan, CancellationToken cancellationToken) =>
        await ReadMetadataRecordAsync(runId, scan, cancellationToken).ConfigureAwait(false) is { } plaintext
            ? new ReadOnlyMemory<byte>(plaintext)
            : default(ReadOnlyMemory<byte>?);

    private static string PathOf(string prefix, TreeEntry entry)
    {
        var name = System.Text.Encoding.UTF8.GetString(entry.Name.Span);
        return prefix.Length == 0 ? name : prefix + "/" + name;
    }

    /// <summary>Reads the metadata record <paramref name="objectId"/> from where the scan found it.</summary>
    private async ValueTask<byte[]?> ReadMetadataRecordAsync(
        ObjectId objectId,
        ForensicScan scan,
        CancellationToken cancellationToken) =>
        scan.FoundIn(objectId) is { } where
            ? await ReadFoundAsync(where, scan, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// Reads the record the scan found at <paramref name="where"/>, from the
    /// held run when it covers the record and from a read of its own when
    /// not; checked the same either way, against the entry the footer's
    /// table holds for it.
    /// </summary>
    private async ValueTask<byte[]?> ReadFoundAsync(ForensicScan.Found where, ForensicScan scan, CancellationToken cancellationToken)
    {
        var run = _held is { } held && held.Blob == where.Blob ? held.Run : (BlobRun?)null;
        try
        {
            var read = await Framing(where.Blob, scan).ReadRecordAsync(where.Entry, run, cancellationToken).ConfigureAwait(false);
            return read.Outcome == RecordReadOutcome.Ok ? read.Plaintext : null;
        }
        catch (BlobFormatException)
        {
            // The store no longer holds the record where the scan found it:
            // the blob has gone, or is shorter than its footer said.
            return null;
        }
    }

    /// <summary>
    /// The framing of the blob the scan numbered <paramref name="blob"/>,
    /// framed from its envelope as the scan kept it unless it is held. It is
    /// taken again for each record read, since a version's reference runs
    /// may frame other blobs between two of a folder's records.
    /// </summary>
    private BlobReader Framing(long blob, ForensicScan scan) =>
        _framings!.Take(blob, number =>
        {
            // A blob the scan found a record in is one it kept the framing of.
            var framing = scan.FramingOf(number)!.Value;
            return BlobReader.OpenFramingFrom(
                _store,
                BlobStoreKeys.ForBlob(BlobClass.Metadata, _storeKeyDeriver.Derive(framing.BlobId)),
                framing.Length,
                _repositoryId,
                DeriveClassKey,
                _objectIdDeriver,
                framing.Envelope);
        });

    private void ReleaseFramings()
    {
        _framings?.Clear();
        _held = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ReleaseFramings();
        _objectIdDeriver.Dispose();
        _storeKeyDeriver.Dispose();
    }
}
