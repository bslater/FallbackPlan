using Bodu;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Repository.Resources;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Repository;

/// <summary>
/// One tree publication job: a scanner source and everything the snapshot
/// manifest needs. The rule <em>strings</em> ride here — the orchestrator
/// compiles them against the probed filesystem's case sensitivity and
/// refuses invalid rules before any byte is written (specification 06 §7.1:
/// writers MUST refuse), and the same strings land verbatim in the policy
/// manifest.
/// </summary>
public sealed record SnapshotJob
{
    /// <summary>The filesystem to capture from.</summary>
    public required IFileSystemSource Source { get; init; }

    /// <summary>
    /// The capture roots (ADR-0040). Exactly one root publishes the
    /// pre-multi-root shape — the tree's root is the folder itself, the
    /// label ignored. Several roots publish a synthetic root whose
    /// top-level entries are the roots, each named by its label; labels are
    /// then required, plain NFC components, and unique by raw bytes.
    /// </summary>
    public required IReadOnlyList<ScanRoot> Roots { get; init; }

    /// <summary>
    /// What takes the volume snapshots the walks read the roots through, and
    /// releases them after (ADR-0072 Amendment 1). Both walks read each root
    /// from where its capture says; everything that names a root names it
    /// where it is declared; and the snapshot records the weakest consistency
    /// method any root got. The default, <see cref="LiveCapture"/>, takes
    /// nothing: every root is read where it is declared and records 1.
    /// </summary>
    public IVolumeSnapshotProvider VolumeSnapshots { get; init; } = LiveCapture.Instance;

    /// <summary>Scanner switches; <see cref="ScanOptions.Rules"/> is ignored — rules come from the strings below.</summary>
    public ScanOptions ScanOptions { get; init; } = new();

    /// <summary>rules-v1 include rules (specification 06 §7.1).</summary>
    public IReadOnlyList<string> IncludeRules { get; init; } = [];

    /// <summary>rules-v1 exclude rules.</summary>
    public IReadOnlyList<string> ExcludeRules { get; init; } = [];

    /// <summary>
    /// The backup set's configured name, recorded in the policy manifest
    /// (ADR-0061) so an archive can re-declare the set that wrote it; null
    /// records nothing.
    /// </summary>
    public string? SetName { get; init; }

    /// <summary>The set's schedule text, recorded beside the name; null records nothing.</summary>
    public string? Schedule { get; init; }

    /// <summary>
    /// The set's own retention policy, recorded beside its shape
    /// (FR-DR-006); null records nothing. Never a destination's override,
    /// which names the destination (FR-DEST-006).
    /// </summary>
    public RecordedRetention? Retention { get; init; }

    /// <summary>The claiming device (snapshot key 2), 16 bytes.</summary>
    public required ReadOnlyMemory<byte> DeviceId { get; init; }

    /// <summary>The backup set (snapshot key 3), 16 bytes.</summary>
    public required ReadOnlyMemory<byte> BackupSetId { get; init; }

    /// <summary>The snapshot identity (snapshot key 1), 16 bytes.</summary>
    public required ReadOnlyMemory<byte> SnapshotId { get; init; }

    /// <summary>Parent snapshot identities, 16 bytes each.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> ParentSnapshots { get; init; } = [];

    /// <summary>
    /// The catalogue-known snapshot this job is incremental against; null
    /// for a full backup. An unchanged file — same identity, size, and
    /// modification time as this snapshot's version of the same path
    /// (NFR-PERF-003) — re-emits the prior file-version reference without
    /// its content ever being read; one that only moved gets a new manifest
    /// rewritten from the prior one, still without reading its content.
    /// </summary>
    public ReadOnlyMemory<byte>? PriorSnapshotId { get; init; }

    /// <summary>
    /// The folders, by their path in the snapshot, in which anything may have
    /// changed since <see cref="PriorSnapshotId"/>, or whose own metadata may
    /// have; the root is the empty string. Every other folder is taken as that
    /// snapshot held it, without being walked (ADR-0186). Null walks every
    /// folder.
    /// </summary>
    public IReadOnlyCollection<string>? ChangedFolders { get; init; }

    /// <summary>
    /// Whether the set leaves its online-only files to their cloud provider
    /// (ADR-0195): one new, or whose content changed, is not fetched, and is
    /// left out of the snapshot without a failure. One unchanged, only moved,
    /// or changed only in its metadata is taken as ever, since none of those
    /// is fetched.
    /// </summary>
    public bool LeaveOnlineOnly { get; init; }

    /// <summary>Wall-clock now, epoch milliseconds.</summary>
    public required ulong NowUnixMilliseconds { get; init; }

    /// <summary>
    /// Wall-clock reader for stamps taken while the job runs — capture
    /// completion, in particular. The engine takes no clock of its own
    /// (specification 00 §7), so without one every stamp is
    /// <see cref="NowUnixMilliseconds"/> and the snapshot asserts a
    /// zero-duration capture; retention reads capture times, so a caller
    /// that has a clock should supply it.
    /// </summary>
    public Func<ulong>? Clock { get; init; }

    /// <summary>
    /// How far the capturing machine's clock stood from a peer's, as last read
    /// before this capture began (specification 06 §6 key 14, NFR-TIME-002):
    /// the peer's clock minus this one's, in milliseconds. Null when there was
    /// no reading to record, which the manifest states by omitting the key —
    /// never by recording 0, which would claim a clock in step.
    /// </summary>
    public long? ObservedClockSkewMs { get; init; }

    /// <summary>The declared maximum job duration for intent covering.</summary>
    public required ulong DeclaredMaxDurationMs { get; init; }

    /// <summary>The intent's expiry generation.</summary>
    public required ulong ExpiryGeneration { get; init; }

    /// <summary>The writing client's version string.</summary>
    public required string ClientVersion { get; init; }

    /// <summary>
    /// The job's suspension point, when its scheduler preempts (ADR-0047 Amendment 1).
    /// The publication checks it between scan events — so a paused run parks
    /// between files, its walker, session and spool held exactly where they
    /// were, and resumes without re-scanning. Null runs unpausable.
    /// </summary>
    public IPauseGate? PauseGate { get; init; }
}

/// <summary>
/// One file version a tree snapshot's walk publishes, as it publishes it:
/// counted, and, for a version it created, written to the session's spool as
/// the catalogue's facts, and not kept (ADR-0201 Amendment 4).
/// <see cref="Reused"/> marks the NFR-PERF-003 short-circuit: the object
/// identifier names the prior snapshot's version and no content was read.
/// </summary>
/// <remarks>
/// <c>Inherited</c> carries the manifest a renamed file's version was
/// rewritten from, when its content was inherited rather than captured.
/// <c>Archive</c> is null in that case — nothing was archived — so the
/// inherited manifest is what states the version's real length to the
/// catalogue. <c>Streams</c> is the content of a captured version's
/// alternate streams; with the segments <c>Archive</c> or <c>Inherited</c>
/// already carries, it is what the catalogue traces damage back to the version
/// through. <c>Runs</c> is a captured version's reference runs, when it was
/// written in runs (ADR-0202): the segments are still <c>Archive</c>'s, and
/// the runs are needed too.
/// </remarks>
internal sealed record PublishedFileVersion(
    string RelativePath,
    ReadOnlyMemory<byte> NameBytes,
    ObjectId ObjectId,
    EntryKind EntryKind,
    ArchiveResult? Archive,
    ulong? ModifiedAt = null,
    ulong? IdentityDevice = null,
    ulong? IdentityFileId = null,
    bool Reused = false,
    FileVersionManifest? Inherited = null,
    bool HasAlternateStreams = false,
    ReadOnlyMemory<byte>? MetadataDigest = null,
    IReadOnlyList<ObjectId>? Streams = null,
    IReadOnlyList<ObjectId>? Runs = null);

/// <summary>
/// What a tree snapshot's walk has done so far: the files it has published a
/// version of, those taken unchanged, the bytes of those it archived and what
/// storing them took, and the last file it published.
/// </summary>
internal readonly record struct WalkProgress(int Files, int Reused, long Seen, long Stored, string? CurrentFile);

/// <summary>The published outcome of a tree snapshot.</summary>
public sealed record PublishedTreeSnapshot(
    ObjectId SnapshotObjectId,
    ObjectId RootTreeObjectId,
    ObjectId PolicyObjectId,
    ObjectId? ErrorManifestObjectId,
    IReadOnlyList<DeltaId> DeltaIds,
    ulong IntentSequence,
    IReadOnlyList<CaptureFailure> Failures,
    IReadOnlyList<ArchivedBlob> ContentBlobs,
    IReadOnlyList<ArchivedBlob> MetadataBlobs)
{
    /// <summary>How many folders the run took as its prior snapshot held them, without walking them (ADR-0186).</summary>
    public int FoldersReused { get; init; }

    /// <summary>
    /// How many files the run published a version of: those it archived,
    /// those it took unchanged, and those it restated from the manifest they
    /// had. The files of a folder it took as the snapshot before held it are
    /// that folder's, and are not counted here (<see cref="FoldersReused"/>).
    /// </summary>
    public int FileCount { get; init; }

    /// <summary>
    /// How many of them it took unchanged from the snapshot before, naming the
    /// version that snapshot holds without reading the file (NFR-PERF-003).
    /// </summary>
    public int FilesReused { get; init; }

    /// <summary>
    /// The logical bytes of the files it archived: those it read, whatever
    /// part of them it found already stored. A file taken unchanged or
    /// restated archives none.
    /// </summary>
    public long BytesArchived { get; init; }

    /// <summary>
    /// The online-only files the run did not fetch (ADR-0193), or null where
    /// it fetched every one it asked for.
    /// </summary>
    public NotFetchedFiles? NotFetched { get; init; }

    /// <summary>
    /// Whether every failure the run recorded is an online-only file it did
    /// not fetch whose version backed up before it kept (ADR-0193 Amendment
    /// 1), or a folder its provider holds whose listing did not come, which
    /// kept the tree backed up before it (Amendment 3): the snapshot holds a
    /// version of every file it names, some older than the file is, and
    /// misses none it was asked to keep. Never for a run that failed nothing,
    /// which is complete.
    /// </summary>
    /// <remarks>
    /// Each file or folder that kept what was backed up before records one
    /// failure, so the counts match only where nothing else failed.
    /// </remarks>
    public bool Behind => NotFetched is { } notFetched
        && notFetched.KeptEarlier + notFetched.FoldersKept is > 0 and var kept
        && kept == Failures.Count;

    /// <summary>
    /// How many online-only files the run left to their cloud provider, new or
    /// changed, as its set asks (ADR-0195): none is in the snapshot, and none
    /// is a failure.
    /// </summary>
    public int LeftOnlineOnly { get; init; }

    /// <summary>
    /// Why the run read roots live rather than through a volume snapshot,
    /// where it was told why (ADR-0072 Amendments 1 and 6): each reason once,
    /// in the order of the first root read live for it. Empty where every
    /// root was read through one, and where no provider gave a reason, as
    /// <see cref="LiveCapture"/> gives none.
    /// </summary>
    public IReadOnlyList<string> ReadLiveBecause { get; init; } = [];
}

/// <summary>
/// The online-only files a run did not fetch (ADR-0193, FR-SNP-014), and the
/// folders its provider holds whose listing did not come (Amendment 3).
/// </summary>
/// <param name="Files">How many files it did not fetch.</param>
/// <param name="KeptEarlier">
/// How many of them kept the version backed up before (ADR-0185 Amendment 3);
/// the rest are not in the run's snapshot at all.
/// </param>
/// <param name="Path">
/// What the provider failed first: the file whose fetch failed, after which
/// the run asked for no other file, or the folder whose listing failed.
/// </param>
/// <param name="Reason">The provider's words for that failure.</param>
/// <param name="Folders">How many folders it could not list (ADR-0185 Amendment 6).</param>
/// <param name="FoldersKept">
/// How many of them kept the tree backed up before; the rest are empty in
/// the run's snapshot.
/// </param>
/// <param name="Listing">Whether <paramref name="Path"/> is a folder whose listing failed, rather than a file whose fetch did.</param>
public sealed record NotFetchedFiles(
    int Files, int KeptEarlier, string Path, string Reason, int Folders = 0, int FoldersKept = 0, bool Listing = false)
{
    /// <summary>
    /// What a run behind kept of what it missed, in words (ADR-0193
    /// Amendments 1 and 3): the files that kept their version before, and the
    /// folders that kept their tree.
    /// </summary>
    public string KeptInWords => (KeptEarlier, FoldersKept) switch
    {
        ( > 0, > 0) => string.Create(
            CultureInfo.InvariantCulture,
            $"{KeptEarlier} online-only file(s) not downloaded keep the version backed up before, and {FoldersKept} online-only folder(s) not listed keep what was backed up before"),
        (_, > 0) => string.Create(
            CultureInfo.InvariantCulture,
            $"{FoldersKept} online-only folder(s) not listed keep what was backed up before"),
        _ => string.Create(
            CultureInfo.InvariantCulture,
            $"{KeptEarlier} online-only file(s) not downloaded keep the version backed up before"),
    };
}

/// <summary>
/// The multi-file publication path: the same canonical nine-step order as
/// the single-stream path, generalised over a scanner event stream. Trees
/// are written bottom-up — every child manifest is appended before the
/// manifest that references it (invariant I1), sharding at the 06 §9
/// continuation boundary — and the capture semantics follow ADR-0026:
/// special files as zero-content versions, alternate streams as
/// single-segment records, hardlink groups keyed per §Decision 1,
/// <c>capture_status</c> 2 exactly when a non-empty error manifest exists.
/// </summary>
public sealed partial class PublicationOrchestrator
{
    private static readonly AsyncLocal<int?> TreeShardBudgetInFlow = new();

    /// <summary>
    /// The budget each folder's tree is sharded to: the format's, unless the
    /// flow that sets it asks for a smaller one, so that a test's folders are
    /// written as chains without a hundred thousand entries in each.
    /// </summary>
    internal static int TreeShardBudget
    {
        get => TreeShardBudgetInFlow.Value ?? TreeChainWriter.DefaultShardBudget;
        set => TreeShardBudgetInFlow.Value = value;
    }

    /// <summary>Runs one tree publication end to end.</summary>
    public async ValueTask<PublishedTreeSnapshot> PublishAsync(SnapshotJob job, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(job);

        // The last step to COMPLETE, so a throw can name where the publication
        // got to — Preparing until the intent is actually durable, or a
        // failure in the pre-intent window would wear a step that never
        // happened. Held on the instance rather than threaded through: one
        // publication at a time runs against one of these — a set's archive
        // opens once, and the writer pool never gives two workers the same
        // set (ADR-0029 §1, ADR-0047).
        _lastStep = PublicationStep.Preparing;

        try
        {
            return await PublishCoreAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (Failed(failure, job))
        {
            // Unreachable: the filter records and then declines, so the
            // exception continues to the caller with its stack intact. A catch
            // that rethrew would work too, and would lose nothing but honesty
            // about what this is for.
            throw;
        }
    }

    private PublicationStep _lastStep;

    private void RecordStep(PublicationStep step, LogId snapshot)
    {
        _lastStep = step;
        Log.PublicationStep(_logger, step, snapshot);
    }

    private bool Failed(Exception failure, SnapshotJob job)
    {
        Log.PublicationFailed(_logger, LogId.Snapshot(job.SnapshotId), _lastStep, failure);
        return false;
    }

    private async ValueTask<PublishedTreeSnapshot> PublishCoreAsync(
        SnapshotJob job, CancellationToken cancellationToken)
    {
        var snapshotForLog = LogId.Snapshot(job.SnapshotId);

        using var activity = EngineDiagnostics.Activities.StartActivity("publish");
        var publicationStarted = Stopwatch.GetTimestamp();

        // Probe first: rule case-sensitivity is the filesystem's, and the
        // snapshot records what was actually observed. Several roots record
        // the conservative intersection, because source_filesystem is one
        // signed statement per snapshot (ADR-0040).
        var filesystem = job.Roots.Count == 1
            ? job.Source.Probe(job.Roots[0].Path)
            : SourceFilesystemIntersection.Intersect(
                [.. job.Roots.Select(root => job.Source.Probe(root.Path))]);

        if (!PathRuleSet.TryCreate(
                job.IncludeRules, job.ExcludeRules, caseSensitive: filesystem.CaseSensitive,
                out var rules, out var ruleDefects))
        {
            throw new ArgumentException(
                "The capture rules are invalid and a writer MUST refuse them (specification 06 §7.1): " +
                string.Join("; ", ruleDefects),
                nameof(job));
        }

        var options = job.ScanOptions with { Rules = rules };

        // One targeted reader serves both things this publication reads back:
        // a renamed file's prior manifest (architecture 06 §4.2) and the
        // verify-on-reuse confirmation (ADR-0006). Both want the same blob
        // cache, and neither exists without a catalogue to resolve a location.
        // Every catalogue call made while the pipeline is running goes
        // through one gate, because the pipeline is concurrent and a SQLite
        // connection is not (CatalogueGate).
        var gated = _catalogue is { } concurrentCatalogue ? new CatalogueGate(concurrentCatalogue) : null;

        using var reader = gated is not null
            ? new TargetedRecordReader(_store, _repositoryId, _keys, gated)
            : null;

        // Told what changed, the run takes every other folder as the prior
        // snapshot held it, for the count as for the capture (ADR-0186).
        using var reuse = await FolderReuse.ForAsync(job, gated, reader, _spoolDirectory, cancellationToken).ConfigureAwait(false);
        if (reuse is not null)
        {
            options = options with { Unchanged = reuse.IsUnchanged };
        }

        // Once a provider has failed in the run, to list a folder or to fetch
        // a file, neither walk asks it for anything more (ADR-0185
        // Amendment 7).
        var providers = new ProviderFailures();
        options = options with { ProviderFailedEarlier = () => providers.Any };

        var reporter = new PublicationProgress(_progress, job.SnapshotId);
        reporter.Enter(JobState.Scanning);

        // Both walks read each root through the volume snapshot taken of it
        // here, so the count and the capture read the same one (ADR-0072
        // Amendment 1). The probe above, the recorded shape, folder reuse and
        // every relative path keep the root where it is declared. What was
        // taken is released once the capture walk ends, and at the latest as
        // the publication does, however it ends.
        var volumeSnapshots = await TakeVolumeSnapshotsAsync(job, snapshotForLog, cancellationToken).ConfigureAwait(false);
        var heldSnapshots = new HeldVolumeSnapshots(volumeSnapshots, _logger, snapshotForLog);
        await using var releasedAtTheEnd = heldSnapshots.ConfigureAwait(false);

        // The plan, before any byte moves (FR-SVC-006): one counting walk
        // under the same compiled rules the capture judges by, so the total
        // and the capture cannot disagree about what is in scope. The walk
        // prunes exclusions; the include half is applied per leaf below,
        // mirroring the capture loop's own split — counting exclusions only
        // over-counted a set with include rules, and its meter finished at
        // a fraction of 100%. Leaves only — a scan failure yields no leaf
        // here and a failure there, so a client clamps rather than divides
        // by a lie. The walk reads no content and runs before the write
        // intent, so the declared job duration covers archiving, not
        // counting; the pause gate is honoured so a preemptor need not wait
        // for the count. The metadata matrix is switched off — rules don't
        // consult it, and every per-entry syscall skipped is counting time
        // saved.
        long plannedFiles = 0;
        long plannedBytes = 0;
        var countingOptions = options with
        {
            CaptureExtendedAttributes = false,
            CaptureAlternateStreams = false,
            CaptureSecurityDescriptors = false,
        };
        await foreach (var counted in MultiRootScan
            .ScanAsync(job.Source, volumeSnapshots.ScanRoots, countingOptions, cancellationToken).ConfigureAwait(false))
        {
            if (job.PauseGate is { } countingGate)
            {
                await countingGate.WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
            }

            if (counted is ScanEvent.Leaf leaf
                && (rules is null || rules.IsCaptured(leaf.Entry.RelativePath.Normalize(NormalizationForm.FormC))))
            {
                plannedFiles++;
                plannedBytes += leaf.Entry.Length;
                reporter.Counting(plannedFiles);
            }
            else if (counted is ScanEvent.UnlistedDirectory unlisted)
            {
                providers.Record(unlisted.Entry.RelativePath, unlisted.Detail.Detail, listing: true);
            }
        }

        reporter.PlanFixed(plannedFiles, plannedBytes);

        // Crash hygiene before any new spool is created: a spool without its
        // sidecar is unreachable by any resume and referenced by nothing
        // (05 §6.3), and this writer owns the directory exclusively.
        BlobWriter.SweepUnresumable(_spoolDirectory, _logger);

        using var journal = new JournalPublisher(_store, _repositoryId, _writerId, _credential, _sequence, _logger);
        // At format 4 every delta this publication writes, its voids too,
        // carries an index generation above the highest its catalogue holds
        // (07 §2.4); one with no catalogue publishes above its writer's own
        // last. Read once, before anything runs concurrently with it.
        ulong? highestIndexGenerationSeen = FormatVersions.HasIndexGenerations(_repositoryFormatVersion)
            ? _catalogue?.MaxIndexGeneration() ?? 0
            : null;
        using var indexPublisher = new IndexPublisher(
            _store, _repositoryId, _writerId, _credential, _sequence, _logger, highestIndexGenerationSeen);

        // A previous run's leftovers — crash or cancellation alike — get
        // their void deltas on this publication, not on a restart
        // (ADR-0029 §4); this set's exclusive hold on its own writer
        // sequence — not the lane, which is now a pool (ADR-0047) — makes
        // the live pending set safe to read here.
        foreach (var obligation in _sequence.OutstandingObligations)
        {
            await indexPublisher.PublishVoidDeltaAsync(_generation.Value, obligation, cancellationToken).ConfigureAwait(false);
        }

        // Step 1: the write intent, durable before any blob byte moves. It
        // names the backup's first blob numbers, and the scope numbers every
        // blob from what a durable record names (ADR-0092).
        using var scope = await ReservingIntentScope.OpenAsync(
            journal, _sequence, _writerId, job.BackupSetId, job.DeclaredMaxDurationMs, job.ExpiryGeneration,
            IntentPurpose.Backup, job.NowUnixMilliseconds, _generation.Value, cancellationToken).ConfigureAwait(false);
        var intentSequence = scope.IntentSequence;
        _observer?.AfterStep(PublicationStep.PublishIntent);

        // Recorded here and not again until after the capture loop: steps
        // 2–4 interleave below, so the intent stays the last step a
        // mid-capture failure can truthfully claim completed.
        RecordStep(PublicationStep.PublishIntent, snapshotForLog);

        var archiver = new FileArchiver(
            _policy, _repositoryId, _writerId, _generation, _keys, _store, scope, _spoolDirectory,
            _repositoryFormatVersion, scope, _logger);


        // The reuse decision, trust domain included (09 §5; FR-DED-002).
        // Without a catalogue there is no index to reuse from at all, so the
        // question never arises and the gate is absent rather than permissive.
        var trust = gated is not null
            ? new DedupTrustGate(_policy.DedupTrustDomain, _writerId, gated, reader!)
            : null;
        var dedup = trust is null ? null : (ReusePredicate)trust.MayReuseAsync;

        // The session first: the tree's metadata blobs, an entry in a record
        // table for every manifest, keep their tables in its spill.
        var session = archiver.OpenSession(dedup);
        var builder = new ManifestBuilder(
            _repositoryId, _writerId, _generation, _keys, _store, scope, _spoolDirectory,
            _policy.BlobWriteProfile, _repositoryFormatVersion, scope, dedup, _logger)
        {
            SpillTable = session.SpillRecordTable,
        };

        reporter.Track(session.BackedUp);
        await using (builder.ConfigureAwait(false))
        await using (session.ConfigureAwait(false))
        {
            using var grouper = new HardlinkGrouper(_keys.ContentIdKey);
            using var sourceKeys = new SourceIdentityKeyDeriver(_keys.ContentIdKey);

            // The durable half of rename detection (06 §11), and the gate on
            // ever touching it: a catalogue that still holds identities has
            // already answered, so the hints are consulted only in the window
            // a rebuild opens — where identity is gone and paths are not.
            var hintBound = job.PriorSnapshotId is { } priorForIdentity && _catalogue is { } identityCatalogue
                && !identityCatalogue.HasIdentities(priorForIdentity.Span)
                ? identityCatalogue.LookupSnapshotCaptureTime(priorForIdentity.Span)
                : null;

            using var walker = new TreeWalkPublisher(
                job, options, session, builder, grouper, gated, sourceKeys,
                hintBound is { } bound ? new HintSource(_store, _repositoryId, _keys, job.DeviceId, bound) : null,
                reader, _repositoryFormatVersion, _logger, reuse, providers,
                _catalogue is null ? null : session.CapturedFiles,
                _catalogue is null ? null : session.CapturedFolders,
                _catalogue is null ? null : session.NewAccessTimes());

            // Steps 2–4 interleave by design: the scan streams, and each
            // file's content is archived as its event arrives — memory is
            // bounded by tree depth, never by file count.
            //
            // The reported state follows that interleaving rather than
            // pretending it does not happen: a job announces the latest stage
            // it entered, and the counts carry what is actually going on.
            // A pipeline that announces `Scanning` and then says nothing for
            // ten hours is the failure the 10 section 3 state machine exists
            // to prevent.
            try
            {
                await foreach (var scanEvent in MultiRootScan
                    .ScanAsync(job.Source, volumeSnapshots.ScanRoots, options, cancellationToken).ConfigureAwait(false))
                {
                    // The suspension point (ADR-0047 Amendment 1): between events, never
                    // inside one, so a paused run parks at a file boundary with
                    // the walker's whole state held in place.
                    if (job.PauseGate is { } pauseGate)
                    {
                        // Asked to pause, the walk lets the files in flight finish
                        // and records them first, so it still parks at a file
                        // boundary (ADR-0229 §8).
                        if (pauseGate.IsPaused)
                        {
                            await walker.DrainAsync(cancellationToken).ConfigureAwait(false);
                        }

                        await pauseGate.WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await walker.ConsumeAsync(scanEvent, cancellationToken).ConfigureAwait(false);
                    reporter.Observe(JobState.Packing, walker.Progress, walker.Failures.Count);
                }

                await walker.DrainAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Nothing in flight outlives the session it archives into.
                await walker.SettleAsync().ConfigureAwait(false);
                throw;
            }

            // Nothing after the walk reads a root, so the volume snapshots
            // are not kept through the upload and the index.
            await heldSnapshots.DisposeAsync().ConfigureAwait(false);

            var rootTreeId = walker.RootTreeId
                ?? throw new InvalidOperationException(Strings.PublicationOrchestrator_ScanProducedNoRootDirectory);
            _observer?.AfterStep(PublicationStep.ScanSource);
            RecordStep(PublicationStep.ScanSource, snapshotForLog);

            reporter.Observe(JobState.Uploading, walker.Progress, walker.Failures.Count);
            await session.FlushAsync(cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.SegmentAndSeal);
            RecordStep(PublicationStep.SegmentAndSeal, snapshotForLog);
            reporter.Observe(JobState.Publishing, walker.Progress, walker.Failures.Count);

            // The error manifest exists exactly when something failed —
            // and capture_status follows it (ADR-0026 §Decision 3).
            ObjectId? errorId = null;
            if (walker.Failures.Count > 0)
            {
                errorId = await builder.AppendManifestAsync(
                    ObjectType.ErrorManifest,
                    ErrorManifestCodec.Encode(new ErrorManifest(walker.Failures)),
                    cancellationToken).ConfigureAwait(false);
            }

            var policy = new PolicyManifest
            {
                SegmentationProfile = _policy.SegmentationProfile.Value,
                SegmentSizeOrTarget = _policy.SegmentationProfile == Domain.Profiles.SegmentationProfile.CdcV1
                    ? (ulong)_policy.CdcParameters!.Value.TargetSize
                    : (ulong)_policy.SegmentSize.Bytes,
                CdcMinSize = _policy.CdcParameters is { } cdc ? (ulong)cdc.MinSize : null,
                CdcMaxSize = _policy.CdcParameters is { } cdcMax ? (ulong)cdcMax.MaxSize : null,
                CdcWindowSize = _policy.CdcParameters is not null ? (byte)CdcParameters.WindowSize : null,
                CompressionProfile = _policy.Compression.Profile.Value,
                CompressionThresholdPermille = _policy.Compression.ThresholdPermille,
                EncryptionProfile = _policy.EncryptionProfile.Value,
                BlobTargetSize = (ulong)_policy.BlobWriteProfile.TargetSizeBytes,
                BlobMaxSize = (ulong)_policy.BlobWriteProfile.MaximumSizeBytes,
                BlobMaxRecordCount = (uint)_policy.BlobWriteProfile.MaximumRecordCount,
                DedupTrustDomain = (byte)_policy.DedupTrustDomain,
                IncludeRules = job.IncludeRules,
                ExcludeRules = job.ExcludeRules,
                // The shape as configured (ADR-0061): the roots' paths and
                // labels, the set's name, schedule and own retention, so a
                // destination's archive can re-declare the set after the
                // configuration that wrote it is gone.
                Roots = [.. job.Roots.Select(root => new RecordedRoot(root.Path, root.Label))],
                SetName = job.SetName,
                Schedule = job.Schedule,
                Retention = job.Retention,
            };
            var policyId = await builder.AppendManifestAsync(
                ObjectType.PolicyManifest, PolicyManifestCodec.Encode(policy), cancellationToken).ConfigureAwait(false);

            var snapshot = new SnapshotManifest
            {
                SnapshotId = job.SnapshotId,
                DeviceId = job.DeviceId,
                BackupSetId = job.BackupSetId,
                CaptureStartedAt = job.NowUnixMilliseconds,
                CaptureCompletedAt = job.Clock?.Invoke() ?? job.NowUnixMilliseconds,
                RootTree = rootTreeId,
                ParentSnapshots = job.ParentSnapshots,
                PolicyManifest = policyId,
                ErrorManifest = errorId,
                ConsistencyMethod = (byte)volumeSnapshots.ConsistencyMethod,
                CaptureStatus = (byte)(errorId is null ? 1 : 2),
                SourceFilesystem = new SourceFilesystem(
                    filesystem.CaseSensitive,
                    filesystem.SupportsSparse,
                    filesystem.Name,
                    filesystem.MaxPathBytes,
                    filesystem.MaxComponentBytes,
                    filesystem.ReservedNames),
                PublicationGeneration = _generation.Value,
                ClientVersion = job.ClientVersion,
                ObservedClockSkewMs = job.ObservedClockSkewMs,
            };

            byte[] encodedSnapshot;
            using (var signer = RepositorySigner.Create(_credential, _generation))
            {
                encodedSnapshot = SnapshotManifestCodec.Encode(
                    snapshot, signer.Sign(SnapshotManifestCodec.EncodeForSigning(snapshot)));
            }

            var snapshotObjectId = await builder.AppendManifestAsync(
                ObjectType.SnapshotManifest, encodedSnapshot, cancellationToken).ConfigureAwait(false);

            await builder.FlushAsync(cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.UploadBlobs);
            RecordStep(PublicationStep.UploadBlobs, snapshotForLog);

            // Step 5: every put's acknowledgement was awaited as it happened.
            _observer?.AfterStep(PublicationStep.VerifyAcknowledgements);
            RecordStep(PublicationStep.VerifyAcknowledgements, snapshotForLog);

            // Step 6: index deltas referencing the now-durable blobs. The
            // blob digest's durable home (07 §2.2) is published beside the
            // blob it names, inside the signature, so a participant receiving
            // that blob can check the bytes against something the writer
            // signed rather than against a record kept on its machine.
            var deltas = await PublishIndexDeltasAsync(
                indexPublisher, session.Blobs.Concat(builder.Blobs), cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.PublishIndexDeltas);
            RecordStep(PublicationStep.PublishIndexDeltas, snapshotForLog);

            // Step 7: the snapshot's discoverable standalone copy — preceded
            // by the advisory source-identity hints, as one pack rather than
            // a request per version created (06 §11.5, ADR-0090), so a hint
            // the next publication wants is never published after the
            // snapshot that makes it findable.
            reporter.HintsOwed(walker.SourceIdentityCount);
            await builder.WriteOrderedSourceIdentityPacksAsync(
                job.DeviceId, job.SnapshotId, job.NowUnixMilliseconds, walker.SourceIdentities, intentSequence,
                reporter.HintsWritten, cancellationToken).ConfigureAwait(false);

            // The standalone copy rides under the intent's sequence,
            // hint-style (ADR-0022 §Decision 7) — see the single-stream path
            // for why a number of its own could never be accounted.
            await builder.WriteStandaloneSnapshotAsync(
                snapshot, encodedSnapshot, intentSequence, cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.PublishSnapshot);
            RecordStep(PublicationStep.PublishSnapshot, snapshotForLog);

            // Step 8: retirement — an event, not a heartbeat (08 §5). Once it
            // is durable it accounts for every number the intent named and
            // the backup never used, so no later run voids them (ADR-0092).
            await journal.PublishAsync(
                JournalRecordKind.IntentRetirement,
                new JournalPayload.IntentRetirement(intentSequence, IntentOutcome.Completed),
                job.NowUnixMilliseconds,
                _generation.Value,
                cancellationToken).ConfigureAwait(false);
            scope.Settle();
            _observer?.AfterStep(PublicationStep.RetireIntent);
            RecordStep(PublicationStep.RetireIntent, snapshotForLog);

            // Step 9: the local job is complete — and the live catalogue
            // learns what was published without re-reading the store
            // (architecture 02 §7). A cache write, never a correctness step.
            if (_catalogue is not null)
            {
                var projectionStarted = Stopwatch.GetTimestamp();
                ProjectIntoCatalogue(
                    job, snapshot, walker, session, builder, snapshotObjectId, rootTreeId, policyId, deltas, errorId);
                EngineDiagnostics.CatalogueProjectionDuration.Record(
                    Stopwatch.GetElapsedTime(projectionStarted).TotalSeconds);
            }

            EngineDiagnostics.PublicationDuration.Record(
                Stopwatch.GetElapsedTime(publicationStarted).TotalSeconds);
            _observer?.AfterStep(PublicationStep.Complete);
            RecordStep(PublicationStep.Complete, snapshotForLog);

            // Two records mark this moment and they answer different
            // questions. PublicationComplete, from the single-stream path
            // below, is the storage view — bytes, records, blobs. This is the
            // operator's: how many files, and how many did not make it. The
            // failure count appears nowhere else in the log, and it is the
            // number somebody actually wants at two in the morning.
            if (_logger.IsEnabled(LogLevel.Information))
            {
                Log.SnapshotPublished(
                    _logger, snapshotForLog, walker.FileCount, walker.Failures.Count, walker.BytesArchived);
            }

            return new PublishedTreeSnapshot(
                snapshotObjectId,
                rootTreeId,
                policyId,
                errorId,
                [.. deltas.Select(published => published.DeltaId)],
                intentSequence,
                walker.Failures,
                session.Blobs,
                builder.Blobs)
            {
                FoldersReused = walker.FoldersReused,
                FileCount = walker.FileCount,
                FilesReused = walker.FilesReused,
                BytesArchived = walker.BytesArchived,
                NotFetched = walker.NotFetched,
                LeftOnlineOnly = walker.LeftOnlineOnly,
                ReadLiveBecause = [.. volumeSnapshots.Roots.Select(capture => capture.LiveBecause).OfType<string>().Distinct(StringComparer.Ordinal)],
            };
        }
    }

    /// <summary>
    /// The volume snapshots the job's provider takes for its roots, or every
    /// root read live where the provider failed to answer for them: snapshot
    /// capture degrades as sparse detection does, to exactly the capture there
    /// would be without it (ADR-0072). A cancelled run is cancelled, not
    /// taken live.
    /// </summary>
    private async ValueTask<VolumeSnapshotSet> TakeVolumeSnapshotsAsync(
        SnapshotJob job, LogId snapshot, CancellationToken cancellationToken)
    {
        VolumeSnapshotSet taken;
        try
        {
            taken = await job.VolumeSnapshots.TakeAsync(job.Roots, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Log.VolumeSnapshotsNotTaken(_logger, snapshot, failure.Message, failure);
            return VolumeSnapshotSet.Live(job.Roots, failure.Message);
        }

        // A set answering for other roots than the job's would read one
        // folder under another's name: it is released and nothing of it used.
        if (!AnswersFor(taken, job.Roots))
        {
            const string OtherRoots = "the provider answered for other roots than the backup's";
            await new HeldVolumeSnapshots(taken, _logger, snapshot).DisposeAsync().ConfigureAwait(false);
            Log.VolumeSnapshotsNotTaken(_logger, snapshot, OtherRoots, exception: null);
            return VolumeSnapshotSet.Live(job.Roots, OtherRoots);
        }

        foreach (var capture in taken.Roots)
        {
            if (capture.LiveBecause is { } why)
            {
                Log.RootReadLive(_logger, snapshot, new LogPath(capture.Root.Path), why);
            }
        }

        return taken;

        static bool AnswersFor(VolumeSnapshotSet set, IReadOnlyList<ScanRoot> roots) =>
            set.Roots.Count == roots.Count
            && set.Roots.Zip(roots).All(pair =>
                string.Equals(pair.First.Root.Path, pair.Second.Path, StringComparison.Ordinal)
                && string.Equals(pair.First.Root.Label, pair.Second.Label, StringComparison.Ordinal));
    }

    /// <summary>
    /// A publication's hold on its volume snapshots, released once whichever
    /// way it ends. A release that fails is logged and fails nothing: what was
    /// read from a volume snapshot is already captured.
    /// </summary>
    private sealed class HeldVolumeSnapshots(VolumeSnapshotSet set, ILogger logger, LogId snapshot) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await set.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                Log.VolumeSnapshotsNotReleased(logger, snapshot, failure);
            }
        }
    }

    /// <summary>
    /// Projects one completed publication into the live catalogue: blobs,
    /// the applied deltas, the snapshot row with its capture time, every
    /// folder's entries under its tree, and each new file version with the
    /// identity and time the next incremental compares (NFR-PERF-003). A
    /// folder an earlier snapshot recorded is already held, and a reused
    /// version's row already exists (ADR-0151). What each
    /// new version needs and what the snapshot is made of are recorded too,
    /// which is what a damaged object is traced back through (FR-VER-005).
    /// </summary>
    private void ProjectIntoCatalogue(
        SnapshotJob job,
        SnapshotManifest manifest,
        TreeWalkPublisher walker,
        ArchiveSession session,
        ManifestBuilder builder,
        ObjectId snapshotObjectId,
        ObjectId rootTreeId,
        ObjectId policyId,
        IReadOnlyList<(DeltaId DeltaId, IndexDelta Delta)> deltas,
        ObjectId? errorId)
    {
        foreach (var blob in session.Blobs)
        {
            _catalogue!.RecordBlob(
                blob.BlobId, blob.StoreBlobKey, BlobClass.Data, _generation,
                blob.RecordCount, blob.Length, [.. blob.Digest]);
        }

        foreach (var blob in builder.Blobs)
        {
            _catalogue!.RecordBlob(
                blob.BlobId, blob.StoreBlobKey, BlobClass.Metadata, _generation,
                blob.RecordCount, blob.Length, [.. blob.Digest]);
        }

        foreach (var (deltaId, delta) in deltas)
        {
            _catalogue!.ApplyDelta(deltaId, delta);
        }

        // Signature state 1: this writer signed it in this process. The
        // capture time and the observed skew are the manifest's, as a rebuild
        // reads them — a row that said something else here would change when
        // the catalogue was next rebuilt.
        _catalogue!.RecordSnapshot(
            job.SnapshotId.Span, job.DeviceId.Span, job.BackupSetId.Span,
            snapshotObjectId, rootTreeId, _generation.Value,
            (byte)(errorId is null ? 1 : 2), signatureState: 1, capturedAt: manifest.CaptureCompletedAt,
            consistencyMethod: manifest.ConsistencyMethod, observedClockSkewMs: manifest.ObservedClockSkewMs);

        // Its own records and no tree: the catalogue reaches its trees from its
        // root, and a chain's continuations from its head (ADR-0204).
        ObjectId[] own = errorId is { } error ? [snapshotObjectId, policyId, error] : [snapshotObjectId, policyId];
        _catalogue.RecordSnapshotStructure(job.SnapshotId.Span, own);
        _catalogue.RecordTreeContinuations(walker.Continuations);

        // After the row that reaches them, so forgetting another snapshot
        // in between cannot let go of a folder this one holds, or of the
        // access time it states (ADR-0151, ADR-0153).
        // Read back from the session's spool, where the walk wrote each as it
        // closed it or took it as the snapshot before held it (ADR-0201
        // Amendment 5).
        _catalogue.RecordFolders(session.CapturedFolders.ReadAll());
        _catalogue.RecordDirectoryAccessTimes(walker.DirectoryAccessTimes);

        // Each version the snapshot created, read back from the session's
        // spool, where the walk wrote it as it published it (ADR-0201
        // Amendment 4). One taken unchanged was created by an earlier snapshot
        // and already has its rows.
        using (_catalogue.Batch())
        {
            session.CapturedFiles.ReadEach((file, contents) =>
            {
                _catalogue.RecordFileVersion(
                    file.ObjectId,
                    file.LogicalLength,
                    file.ModifiedAt,
                    file.IdentityDevice,
                    file.IdentityFileId,
                    file.HasAlternateStreams,
                    file.MetadataDigest);
                _catalogue.RecordVersionContents(file.ObjectId, contents);
                if (file.ContentsOf is { } rewrittenFrom)
                {
                    _catalogue.RecordVersionContentsOf(file.ObjectId, rewrittenFrom);
                }
            });
        }

        _catalogue.SetSource("live");
    }

    /// <summary>
    /// Consumes the scan event stream and turns it into the manifest graph:
    /// a frame per open directory, entries accumulating in the scanner's
    /// byte-sorted order, each directory's tree chain written at its
    /// <see cref="ScanEvent.LeaveDirectory"/> — children durable-appended
    /// before the parent that names them.
    /// </summary>
    private sealed class TreeWalkPublisher(
        SnapshotJob job,
        ScanOptions options,
        ArchiveSession session,
        ManifestBuilder builder,
        HardlinkGrouper grouper,
        CatalogueGate? catalogue,
        SourceIdentityKeyDeriver sourceKeys,
        HintSource? hints,
        TargetedRecordReader? manifests,
        ushort repositoryFormatVersion,
        ILogger logger,
        FolderReuse? reuse = null,
        ProviderFailures? providers = null,
        CapturedFileLog? captured = null,
        CapturedFolderLog? folders = null,
        SpooledList<(ObjectId TreeId, ulong AccessedAt)>? accessTimes = null) : IDisposable
    {
        internal static readonly byte[] EmptyHash = SHA256.HashData([]);

        private readonly Stack<Frame> _frames = new();
        private readonly List<(ObjectId Head, ObjectId Continuation)> _continuations = [];
        private readonly List<CaptureFailure> _failures = [];
        private bool _hinted;
        private FolderReuse? _treesBefore;
        private bool _treesBeforeRead;

        /// <summary>
        /// What a provider failed first in the run, a file's fetch or a
        /// folder's listing: from then on the run asks it for neither
        /// (ADR-0185 Decision 2 and Amendment 7), and the set's status names
        /// it (ADR-0193 Amendment 3).
        /// </summary>
        private readonly ProviderFailures _providers = providers ?? new();

        private int _notFetched;
        private int _keptEarlier;
        private int _foldersNotListed;
        private int _foldersKept;
        private int _leftOnlineOnly;
        private int _fileCount;

        // The planned file the walk is on, and its share of what the run has
        // backed up. The walk takes one file at a time, so one is enough.
        private FileTally? _file;
        private int _filesReused;
        private long _bytesArchived;
        private long _bytesStored;
        private string? _lastPublished;

        /// <summary>
        /// A folder the walk is in: its entries in the scanner's order, and,
        /// from the first entry whose access lists name an account, each
        /// entry's accounts beside them, so that each manifest of the
        /// folder's chain names its own entries' (ADR-0234 §1).
        /// </summary>
        private sealed record Frame(ScanEntry Directory, List<TreeEntry> Entries)
        {
            /// <summary>Each entry's accounts, by the entry's place in <see cref="Entries"/>; null until one names any.</summary>
            public List<IReadOnlyList<AccountName>?>? Accounts { get; private set; }

            public void Add(TreeEntry entry, IReadOnlyList<AccountName>? accounts = null)
            {
                if (accounts is not null && Accounts is null)
                {
                    Accounts = [.. Enumerable.Repeat<IReadOnlyList<AccountName>?>(null, Entries.Count)];
                }

                Entries.Add(entry);
                Accounts?.Add(accounts);
            }
        }

        /// <summary>
        /// What this machine named each number the walk has asked about, so
        /// that one walk gives a number one name, in every manifest of a chain
        /// and every folder of the snapshot (06 §9).
        /// </summary>
        private readonly Dictionary<(AccountNameKind Kind, uint Number), AccountName?> _accountNames = [];

        /// <summary>
        /// What this machine named each SID the walk has asked about, by its
        /// bytes, so that one walk gives a SID one name as it does a number.
        /// </summary>
        private readonly Dictionary<byte[], AccountName?> _sidNames = new(SidBytes.Instance);

        /// <summary>
        /// What capturing one leaf came to, which the walk records in walk
        /// order (ADR-0229 §3).
        /// </summary>
        private abstract record LeafOutcome(ScanEntry Entry);

        /// <summary>A version appended: the manifest with its parent, as written in runs, and the file's own archive.</summary>
        private sealed record LeafCaptured(
            ScanEntry Entry, ObjectId ObjectId, FileVersionManifest Manifest, FileVersionManifest Written, ArchiveResult? Archive)
            : LeafOutcome(Entry);

        /// <summary>A leaf that failed as its own, with what the error manifest says of it.</summary>
        private sealed record LeafFailed(ScanEntry Entry, CaptureFailureReason Reason, string Detail) : LeafOutcome(Entry);

        /// <summary>An online-only file its provider did not deliver (ADR-0185 Amendment 7).</summary>
        private sealed record LeafNotDelivered(ScanEntry Entry, CatalogueTreeEntry? Prior, string Reason) : LeafOutcome(Entry);

        /// <summary>
        /// A file in flight to be captured again, alone: it reused a segment
        /// another file claimed and then let go unwritten (ADR-0229 §5), or it
        /// grew past the small-file bound after it was scanned (§7).
        /// </summary>
        private sealed record LeafAgain(ScanEntry Entry, string Detail) : LeafOutcome(Entry);

        /// <summary>A small file in flight, with what the walk decided before it started and what it will record.</summary>
        private sealed record InFlightLeaf(
            ScanEntry Entry, CatalogueTreeEntry? Prior, ObjectId? Ancestor, FileTally Tally, Task<LeafOutcome> Outcome);

        // Small files in flight, in the order the scanner gave them; each is
        // recorded only once every file before it has been (ADR-0229 §1–§3).
        private readonly Queue<InFlightLeaf> _inFlight = new();

        public ObjectId? RootTreeId { get; private set; }

        /// <summary>How many files this walk published a version of.</summary>
        public int FileCount => _fileCount;

        /// <summary>How many of them it took unchanged from the snapshot before.</summary>
        public int FilesReused => _filesReused;

        /// <summary>The logical bytes of the files it archived.</summary>
        public long BytesArchived => _bytesArchived;

        /// <summary>What it has done so far, for the job's progress.</summary>
        public WalkProgress Progress =>
            new(_fileCount, _filesReused, _bytesArchived, _bytesStored, _lastPublished);

        public List<CaptureFailure> Failures => _failures;

        /// <summary>
        /// The online-only files this walk did not fetch, and the folders it
        /// could not list, or null where it missed none (ADR-0193 and its
        /// Amendment 3).
        /// </summary>
        public NotFetchedFiles? NotFetched =>
            _providers.First is { } first && _notFetched + _foldersNotListed > 0
                ? new NotFetchedFiles(
                    _notFetched, _keptEarlier, first.Path, first.Reason, _foldersNotListed, _foldersKept, first.Listing)
                : null;

        /// <summary>How many online-only files this walk left to their provider (ADR-0195).</summary>
        public int LeftOnlineOnly => _leftOnlineOnly;

        /// <summary>
        /// Each continuation this walk appended, under the head of its folder's
        /// chain (ADR-0204). A chain is written only past the shard budget, so
        /// these are few, and held here rather than in the spool.
        /// </summary>
        public IReadOnlyList<(ObjectId Head, ObjectId Continuation)> Continuations => _continuations;

        /// <summary>
        /// The access time each directory's head tree states, the root's
        /// included, where there is a catalogue to record them; a head that
        /// states none is absent.
        /// </summary>
        public IEnumerable<(ObjectId TreeId, ulong AccessedAt)> DirectoryAccessTimes => (IEnumerable<(ObjectId, ulong)>?)accessTimes ?? [];

        /// <summary>
        /// The 06 §11 hints this snapshot owes, published as its pack (06
        /// §11.5): one entry per file version it <em>created</em>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A version that was reused was created by an earlier snapshot and
        /// already has its hint, which still names it — re-publishing that is
        /// the whole per-snapshot cost this layout exists to remove. A rename
        /// does produce a new manifest, because a manifest states its own
        /// name, so a rename does get a hint.
        /// </para>
        /// <para>
        /// A source key claimed by two versions in one snapshot is dropped
        /// rather than resolved: that is a hardlink group's two names, and
        /// asserting either as the other's ancestor would be a coin toss a
        /// manifest keeps forever.
        /// </para>
        /// <para>
        /// They wait in the session's spool as the walk claims them (ADR-0201
        /// Amendment 5), and are read back in ascending order of source key,
        /// the order a hint pack holds them in.
        /// </para>
        /// </remarks>
        public IEnumerable<SourceIdentityPackEntry> SourceIdentities =>
            _hinted
                ? session.SourceIdentityHints.Ordered().Select(static hint =>
                    new SourceIdentityPackEntry { SourceKey = hint.SourceKey, ObjectId = hint.ObjectId })
                : [];

        /// <summary>How many hints this snapshot owes.</summary>
        public int SourceIdentityCount => _hinted ? session.SourceIdentityHints.Count : 0;

        /// <summary>
        /// A file's version, as the walk publishes it: counted, and, when it
        /// created the version, its catalogue facts written to the session's
        /// spool for the catalogue to read once the snapshot publishes
        /// (ADR-0201 Amendment 4). Nothing of it is kept.
        /// </summary>
        private void Published(PublishedFileVersion file)
        {
            _fileCount++;
            _lastPublished = file.RelativePath;
            if (file.Reused)
            {
                // Created by an earlier snapshot, whose catalogue rows it has.
                _filesReused++;
                return;
            }

            if (file.Archive is { } archive)
            {
                _bytesArchived += archive.LogicalLength;
                foreach (var blob in archive.Blobs)
                {
                    _bytesStored += blob.Length;
                }
            }

            // A renamed file archived nothing, so its content facts come from
            // the manifest it inherited. Recording zeroes there would leave
            // the next incremental unable to short-circuit a file that has not
            // changed since before it moved.
            var inherited = file.Inherited;
            captured?.Append(
                new CapturedFileFacts(
                    file.ObjectId,
                    (ulong)(file.Archive?.LogicalLength ?? (long?)inherited?.LogicalLength ?? 0),
                    file.ModifiedAt,
                    file.IdentityDevice,
                    file.IdentityFileId,
                    file.HasAlternateStreams,
                    file.MetadataDigest,

                    // An inherited manifest that lists runs names none of its
                    // segments, which only its runs do, and those were not
                    // read. They are the segments of the version it was
                    // rewritten from, unchanged.
                    inherited is { ReferenceRuns.Count: > 0, ParentVersion: { } rewrittenFrom } ? rewrittenFrom : null),

                // What the version needs, for damage to be traced back to it:
                // the segments it archived or inherited, the runs it was
                // written in, and its streams' content.
                inherited is not null
                    ? inherited.ContentObjects()
                    : (file.Archive?.SegmentReferences.Select(reference => reference.ObjectId) ?? [])
                        .Concat(file.Runs ?? [])
                        .Concat(file.Streams ?? []));
        }

        public async ValueTask ConsumeAsync(ScanEvent scanEvent, CancellationToken cancellationToken)
        {
            // Every event but a leaf changes what a file in flight would be
            // recorded into, or adds to what is recorded after it, so the
            // files in flight are recorded first (ADR-0229 §3).
            if (scanEvent is not ScanEvent.Leaf)
            {
                await DrainAsync(cancellationToken).ConfigureAwait(false);
            }

            switch (scanEvent)
            {
                case ScanEvent.EnterDirectory enter:
                    _frames.Push(new Frame(Kept(enter.Entry), []));
                    break;

                case ScanEvent.LeaveDirectory:
                    await CloseDirectoryAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case ScanEvent.Leaf leaf:
                    // The capture decision lives here, not in the scanner: a
                    // source describes what exists and never decides what
                    // happens to it (11 §2), so include rules are enforced
                    // once, for every source alike (06 §7.1). Exclusions were
                    // already pruned during the walk; this is the other half,
                    // which was validated and recorded but never applied.
                    if (!IsCaptured(leaf.Entry.RelativePath))
                    {
                        break;
                    }

                    // The plan counted this leaf at this length, so this is
                    // what it contributes to the bytes the run has backed up,
                    // however it is published or fails (ADR-0088). As a file
                    // it counts only if it was published.
                    var entry = Kept(leaf.Entry);
                    var prior = FindPriorVersion(entry);
                    if (await TryStartInFlightAsync(entry, prior, cancellationToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    await DrainAsync(cancellationToken).ConfigureAwait(false);
                    _file = session.BackedUp.BeginFile(leaf.Entry.Length);
                    var publishedBefore = _fileCount;
                    try
                    {
                        await PublishLeafAsync(entry, prior, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        session.BackedUp.EndFile(_file, published: _fileCount > publishedBefore);
                        _file = null;
                    }

                    break;

                case ScanEvent.Failure failure:
                    _failures.Add(ToCaptureFailure(failure.Detail));
                    break;

                case ScanEvent.UnchangedDirectory unchanged:
                    TakeAsHeldBefore(
                        reuse ?? throw new InvalidOperationException(Strings.FormatFrame_UnknownScanEvent(scanEvent.GetType().Name)),
                        unchanged.Entry);
                    break;

                case ScanEvent.UnlistedDirectory unlisted:
                    _providers.Record(unlisted.Entry.RelativePath, unlisted.Detail.Detail, listing: true);
                    await NotListedAsync(
                        unlisted.Entry,
                        unlisted.Detail with { Detail = Strings.FormatTreeWalkPublisher_OnlineOnlyFolderNotListed(unlisted.Detail.Detail) },
                        cancellationToken).ConfigureAwait(false);
                    break;

                case ScanEvent.UnaskedDirectory unasked:
                    // The walk asks for no listing once a provider has failed
                    // (ADR-0185 Amendment 7). The folder whose listing failed
                    // while the run counted is passed over too, and its
                    // failure is its own.
                    var first = _providers.First
                        ?? throw new InvalidOperationException(Strings.FormatFrame_UnknownScanEvent(scanEvent.GetType().Name));
                    var notAsked = !first.Listing
                        ? Strings.FormatTreeWalkPublisher_OnlineOnlyFolderNotListedSinceFetching(first.Path, first.Reason)
                        : first.Path == unasked.Entry.RelativePath
                            ? Strings.FormatTreeWalkPublisher_OnlineOnlyFolderNotListed(first.Reason)
                            : Strings.FormatTreeWalkPublisher_OnlineOnlyFolderNotListedSinceListing(first.Path, first.Reason);
                    await NotListedAsync(
                        unasked.Entry,
                        new ScanFailure(unasked.Entry.RelativePath, CaptureFailureReason.IoError, notAsked),
                        cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    throw new InvalidOperationException(Strings.FormatFrame_UnknownScanEvent(scanEvent.GetType().Name));
            }
        }

        /// <summary>
        /// A folder its provider holds that the run did not list keeps the
        /// tree the prior snapshot held for it, as a file not fetched keeps
        /// its version (ADR-0185 Amendment 6). A folder that snapshot does not
        /// hold is in this one as it was before: empty, with its failure.
        /// </summary>
        private async ValueTask NotListedAsync(ScanEntry entry, ScanFailure failure, CancellationToken cancellationToken)
        {
            _foldersNotListed++;
            if (await TreesBeforeAsync(cancellationToken).ConfigureAwait(false) is { } before
                && before.HeldBefore(entry.RelativePath))
            {
                _foldersKept++;
                TakeAsHeldBefore(before, entry);
                _failures.Add(ToCaptureFailure(
                    failure with { Detail = Strings.FormatTreeWalkPublisher_FolderBeforeStands(failure.Detail) }) with
                {
                    StandsIn = StandInsSaid,
                });
            }
            else
            {
                _frames.Push(new Frame(Kept(entry), []));
                _failures.Add(ToCaptureFailure(failure));
                await CloseDirectoryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether the include rules capture this path. NFC-normalised the way
        /// the scanner normalises its own rule subjects, so both halves of the
        /// dialect judge one spelling of the name.
        /// </summary>
        private bool IsCaptured(string relativePath) =>
            options.Rules is not { } rules || rules.IsCaptured(relativePath.Normalize(NormalizationForm.FormC));

        private async ValueTask CloseDirectoryAsync(CancellationToken cancellationToken)
        {
            var frame = _frames.Pop();
            var isRoot = _frames.Count == 0;

            // A directory that captured nothing and is not itself captured
            // leaves no manifest: the tree records what the snapshot holds,
            // not a skeleton of what it walked past. The cascade is natural —
            // an empty child dropped here never reaches its parent's entries,
            // so a subtree of nothing folds away bottom-up. The root always
            // publishes; an empty snapshot is still a snapshot.
            if (!isRoot && frame.Entries.Count == 0 && !IsCaptured(frame.Directory.RelativePath))
            {
                return;
            }

            var name = isRoot ? "/"u8.ToArray() : frame.Directory.NameBytes;
            var folderAccounts = AccountsOf(frame.Directory.Metadata);
            var metadata = MetadataToState(frame, name, folderAccounts);
            // The chain is written backwards, its head last, so whatever came
            // before the head is a continuation of it.
            List<ObjectId> chain = [];
            var headId = await TreeChainWriter.WriteAsync(
                builder, frame.Entries, name, frame.Directory.NameNormalisation, metadata,
                cancellationToken, TreeShardBudget, written: chain.Add,
                folderAccounts: folderAccounts, entryAccounts: frame.Accounts).ConfigureAwait(false);
            for (var link = 0; link < chain.Count - 1; link++)
            {
                _continuations.Add((headId, chain[link]));
            }

            if (metadata.AccessedAt is { } accessedAt)
            {
                accessTimes?.Add((headId, accessedAt));
            }

            folders?.Append(headId, frame.Entries.Select(static entry => new CatalogueFolderEntry(
                Encoding.UTF8.GetString(entry.Name.Span), entry.EntryKind, entry.ObjectId)));

            if (isRoot)
            {
                RootTreeId = headId;
            }
            else
            {
                _frames.Peek().Add(new TreeEntry(frame.Directory.NameBytes, headId, EntryKind.DirectoryPlaceholder));
            }
        }

        /// <summary>
        /// The metadata a directory's head states: the access time its prior
        /// tree stated when that is all that differs, and what the scan saw
        /// otherwise (NFR-PERF-003).
        /// </summary>
        /// <remarks>
        /// A backup reads every directory it walks, which moves the access time
        /// wherever reads do, and a tree's identity is its bytes. Stating the
        /// new time would write every directory, and every directory above
        /// it, anew on every backup for a change nothing made. A directory
        /// with anything else changed states the time it has now, as a new
        /// file version does.
        /// </remarks>
        private EntryMetadata MetadataToState(Frame frame, ReadOnlyMemory<byte> name, IReadOnlyList<AccountName>? folderAccounts)
        {
            var metadata = frame.Directory.Metadata;
            if (catalogue is null || job.PriorSnapshotId is not { } priorSnapshot ||
                catalogue.Read(c => c.LookupDirectory(priorSnapshot.Span, frame.Directory.RelativePath)) is not { } prior ||
                prior.AccessedAt == metadata.AccessedAt)
            {
                return metadata;
            }

            var kept = metadata with { AccessedAt = prior.AccessedAt };
            return TreeChainWriter.HeadIdOf(
                    builder, frame.Entries, name, frame.Directory.NameNormalisation, kept, TreeShardBudget,
                    folderAccounts, frame.Accounts) == prior.TreeId
                ? kept
                : metadata;
        }

        /// <summary>
        /// The accounts <paramref name="metadata"/>'s access lists name by
        /// number, and its security descriptor by a SID of the form
        /// <c>S-1-5-21-…</c>, as this machine names them, in key 6's order
        /// (ADR-0234 §2), or null where they name none or the repository's
        /// format keeps no names. One this machine does not name, or names in
        /// what key 6 cannot hold, is left out.
        /// </summary>
        private List<AccountName>? AccountsOf(EntryMetadata metadata)
        {
            if (!FormatVersions.HasAccountNames(repositoryFormatVersion))
            {
                return null;
            }

            List<AccountName>? named = null;
            foreach (var numbered in MetadataRules.NumberedAccountsOf(metadata))
            {
                if (!_accountNames.TryGetValue(numbered, out var account))
                {
                    _accountNames[numbered] = account =
                        job.Source.NameAccount(numbered.Kind, numbered.Number) is { } given && Holds(given)
                            ? AccountName.Posix(numbered.Kind, numbered.Number, given)
                            : null;
                }

                if (account is not null)
                {
                    (named ??= []).Add(account);
                }
            }

            foreach (var sid in MetadataRules.NameableSidsOf(metadata))
            {
                if (!_sidNames.TryGetValue(sid, out var account))
                {
                    // Taken by its kind and name alone, so the SID key 6 keeps
                    // is the one asked about.
                    _sidNames[sid] = account =
                        job.Source.NameAccount(sid) is { } given && Holds(given.Name)
                            ? AccountName.Windows(given.Kind, sid, given.Name)
                            : null;
                }

                if (account is not null)
                {
                    (named ??= []).Add(account);
                }
            }

            return named;
        }

        /// <summary>
        /// Whether key 6 holds <paramref name="name"/>: one of 1 to 512 bytes
        /// in UTF-8, which a string with half a surrogate pair has no form in.
        /// </summary>
        private static bool Holds(string name)
        {
            if (name.Length is 0 or > FormatLimits.MaxAccountNameBytes)
            {
                return false;
            }

            Span<byte> utf8 = stackalloc byte[3 * FormatLimits.MaxAccountNameBytes];
            return System.Text.Unicode.Utf8.FromUtf16(name, utf8, out _, out var written, replaceInvalidSequences: false)
                    == System.Buffers.OperationStatus.Done
                && written <= FormatLimits.MaxAccountNameBytes;
        }

        /// <summary>
        /// The entry as this repository's format writes it: from format 6
        /// with the flags its diagnostics name kept in its metadata, a
        /// folder's as well as a file's, and named no more (ADR-0180
        /// Amendment 3), and without the bits a cloud provider keeps on it
        /// (ADR-0185 Amendment 1). Every manifest, tree and digest below is
        /// made from what this returns.
        /// </summary>
        /// <summary>How many folders the run took as the prior snapshot held them, without walking them.</summary>
        public int FoldersReused => (reuse ?? _treesBefore)?.Reused ?? 0;

        /// <summary>
        /// Takes a folder the walk did not enter as the prior snapshot held
        /// it: its tree, and every tree below it, are this snapshot's too
        /// (ADR-0186). Its folders are recorded again with the walked ones,
        /// as a forget may let go of them before this snapshot's row reaches
        /// them (ADR-0151 §4).
        /// </summary>
        private void TakeAsHeldBefore(FolderReuse from, ScanEntry entry)
        {
            // Read back from the spool, where the run wrote it as it decided,
            // a folder at a time (ADR-0201 Amendment 8).
            var (headId, continuations, below) = from.Take(entry.RelativePath);
            _frames.Peek().Add(new TreeEntry(entry.NameBytes, headId, EntryKind.DirectoryPlaceholder));

            // Recorded after the run's row with the chains it wrote, so a
            // forget in between cannot leave a reused chain unreached.
            _continuations.AddRange(continuations);
            foreach (var (treeId, accessedAt, entries) in below)
            {
                folders?.Append(treeId, entries);
                if (accessedAt is { } time)
                {
                    accessTimes?.Add((treeId, time));
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _treesBefore?.Dispose();

            // A run that ended early settled these and recorded none.
            foreach (var leaf in _inFlight)
            {
                leaf.Entry.ContentHandle?.Dispose();
            }
        }

        /// <summary>
        /// The prior snapshot's folders, for one whose listing did not come:
        /// the run's own where it was told what changed, and otherwise read
        /// once, at the first such folder (ADR-0185 Amendment 6).
        /// </summary>
        private async ValueTask<FolderReuse?> TreesBeforeAsync(CancellationToken cancellationToken)
        {
            if (reuse is not null)
            {
                return reuse;
            }

            if (!_treesBeforeRead)
            {
                _treesBefore = await FolderReuse.ForWalkOfEverythingAsync(job, catalogue, manifests, session.SpoolDirectory, cancellationToken)
                    .ConfigureAwait(false);
                _treesBeforeRead = true;
            }

            return _treesBefore;
        }

        private ScanEntry Kept(ScanEntry entry)
        {
            var (metadata, diagnostics) = MetadataRules.KeepFileFlags(
                repositoryFormatVersion, MetadataRules.WithoutProviderBits(entry.Metadata), entry.Diagnostics);
            return ReferenceEquals(metadata, entry.Metadata) ? entry : entry with { Metadata = metadata, Diagnostics = diagnostics };
        }

        private async ValueTask PublishLeafAsync(
            ScanEntry entry, CatalogueTreeEntry? prior, CancellationToken cancellationToken)
        {
            // The prior version of THIS file, found by path where the path is
            // unchanged and by stable identity where it moved. Identity is
            // what makes a rename the same file rather than a delete plus a
            // create (architecture 06 §1) — both for the content
            // short-circuits below and for the ancestry the manifest records.
            var unchanged = ChangeDetection.IsContentUnchanged(entry, prior);
            var metadataDigest = FileVersionManifestCodec.MetadataDigest(entry.Metadata, MetadataRules.FileFlagsOf(entry.Diagnostics));

            // The NFR-PERF-003 short-circuit: nothing about the file changed
            // and it is still where it was — re-emit the prior version's
            // reference; the content is never opened.
            //
            // "Nothing changed" has to include the metadata, and that is not
            // implied by the three content signals: POSIX chmod moves ctime
            // and not mtime, so a file whose permissions were just tightened
            // presents an identical identity, size and mtime. Re-emitting the
            // prior version there silently republishes the old mode, owner and
            // extended attributes — a fidelity loss the surveyed changelog
            // records as a shipped fix, and one that only shows up at restore.
            if (unchanged &&
                ChangeDetection.IsMetadataUnchanged(metadataDigest, prior!) &&
                string.Equals(prior!.Path, entry.RelativePath, StringComparison.Ordinal))
            {
                EngineDiagnostics.ScanFiles.Add(1, new KeyValuePair<string, object?>("outcome", "reused"));
                Log.FileUnchanged(logger, new LogPath(entry.RelativePath));
                _frames.Peek().Add(new TreeEntry(entry.NameBytes, prior.ObjectId, EntryKind.File), AccountsOf(entry.Metadata));
                Published(new PublishedFileVersion(
                    entry.RelativePath, entry.NameBytes, prior.ObjectId, EntryKind.File, Archive: null,
                    prior.ModifiedAt, prior.IdentityDevice, prior.IdentityFileId, Reused: true,
                    HasAlternateStreams: prior.HasAlternateStreams));
                RestAlreadyStored();
                return;
            }

            // The same bytes, but not the same statement about them: the file
            // moved, or its metadata changed, or both. Its prior reference
            // cannot be re-emitted — a manifest states its own name (06 §4)
            // and its own metadata, so re-emitting would restore the file
            // under a name it no longer has, or with permissions it no longer
            // has. It needs a new manifest, but not a new read: the bytes are
            // unchanged and already durable, so the prior manifest is fetched
            // and rewritten with what actually changed.
            if (unchanged &&
                await ReadPriorManifestAsync(prior!.ObjectId, cancellationToken).ConfigureAwait(false) is { } inherited)
            {
                await PublishInheritedAsync(entry, prior, inherited, metadataDigest, cancellationToken)
                    .ConfigureAwait(false);
                RestAlreadyStored();
                return;
            }

            // A set that leaves its online-only files to their provider asks
            // it for none (ADR-0195). The file is not in this snapshot, and
            // is no failure: the set chose it.
            if (entry.OnlineOnly && job.LeaveOnlineOnly)
            {
                EngineDiagnostics.ScanFiles.Add(1, new KeyValuePair<string, object?>("outcome", "left"));
                Log.OnlineOnlyLeft(logger, new LogPath(entry.RelativePath));
                _leftOnlineOnly++;
                return;
            }

            // A provider that failed to deliver one file, or to list one
            // folder, is not asked for another file in this run: each would
            // wait out the same time-out (ADR-0185 Amendment 7).
            if (entry.OnlineOnly && _providers.First is { } first)
            {
                RecordNotFetched(entry, prior, first.Listing
                    ? Strings.FormatTreeWalkPublisher_OnlineOnlyNotFetchedSinceListing(first.Path, first.Reason)
                    : Strings.FormatTreeWalkPublisher_OnlineOnlyNotFetched(first.Path, first.Reason));
                return;
            }

            var ancestor = prior?.ObjectId
                ?? await FindPriorVersionByHintAsync(entry, cancellationToken).ConfigureAwait(false);
            var outcome = await CaptureLeafAsync(entry, prior, ancestor, _file, inFlight: false, cancellationToken)
                .ConfigureAwait(false);
            Record(outcome is LeafAgain again ? new LeafFailed(entry, CaptureFailureReason.IoError, again.Detail) : outcome);
        }

        /// <summary>
        /// Captures one leaf the walk did not short-circuit: reads and archives
        /// it, and appends its manifest. It changes nothing of the walk's; what
        /// the walk records of it is the outcome, which <see cref="Record"/>
        /// applies (ADR-0229 §3).
        /// </summary>
        private async ValueTask<LeafOutcome> CaptureLeafAsync(
            ScanEntry entry,
            CatalogueTreeEntry? prior,
            ObjectId? ancestor,
            FileTally? tally,
            bool inFlight,
            CancellationToken cancellationToken)
        {
            // The file's own archive, kept for the outcome and for the
            // failure a manifest too large to write gives.
            ArchiveResult? archive = null;
            try
            {
                FileVersionManifest manifest;
                switch (entry.Kind)
                {
                    case ScanEntryKind.File:
                        var content = await CaptureFileAsync(entry, tally, inFlight, cancellationToken).ConfigureAwait(false);
                        if (content.Failed is { } failed)
                        {
                            return failed;
                        }

                        (manifest, archive) = (content.Manifest!, content.Archive);
                        break;

                    case ScanEntryKind.Symlink:
                        manifest = ZeroContentVersion(entry, EntryKind.Symlink);
                        break;

                    case ScanEntryKind.Special:
                        manifest = ZeroContentVersion(entry, EntryKind.Special);
                        break;

                    default:
                        throw new InvalidOperationException(Strings.FormatFrame_EntryCannotLeaf(entry.Kind));
                }

                // The ancestor, when there is one, which the walk found before
                // the capture started. A file version whose parent is null
                // claims to be the first version of that file; saying so about
                // the fourth edit of a document, or about a file the user
                // merely renamed, is the history loss FR-MAN-003 exists to
                // prevent.
                var withParent = ancestor is { } parentVersion
                    ? manifest with { ParentVersion = parentVersion }
                    : manifest;

                var written = await WrittenInRunsAsync(withParent, cancellationToken).ConfigureAwait(false);
                var objectId = await builder.AppendManifestAsync(
                    ObjectType.FileVersionManifest, FileVersionManifestCodec.Encode(written), cancellationToken)
                    .ConfigureAwait(false);
                return new LeafCaptured(entry, objectId, withParent, written, archive);
            }
            catch (ManifestTooLargeException tooLarge)
            {
                // Enough segments and holes need a manifest larger than a
                // metadata object may be. That is the file's own state, as a
                // refusal is, and the snapshot goes on without it; what it
                // stored is referenced by nothing, so a collection takes it.
                return new LeafFailed(entry, CaptureFailureReason.TooLarge, Strings.FormatTreeWalkPublisher_ManifestTooLarge(
                    archive?.SegmentReferences.Count ?? 0, archive?.Holes.Count ?? 0, tooLarge.EncodedBytes));
            }
            catch (ClaimantFailedException claimantFailed)
            {
                return new LeafAgain(entry, claimantFailed.Message);
            }
            catch (SmallFileGrewException grew)
            {
                return new LeafAgain(entry, grew.Message);
            }
            catch (Exception exception) when (IsTheFilesOwn(exception))
            {
                // Gone or refused is the file's own state, not the provider
                // failing to deliver it.
                return entry.OnlineOnly && ClassifyFailure(exception) == CaptureFailureReason.IoError
                    ? new LeafNotDelivered(entry, prior, exception.Message)
                    : new LeafFailed(entry, ClassifyFailure(exception), exception.Message);
            }
        }

        /// <summary>
        /// Starts <paramref name="entry"/> in flight when it is a small file
        /// whose content changed (ADR-0229 §1), recording the oldest file in
        /// flight first when the window is full (§2). What the walk decides
        /// before a file starts, its prior version and its ancestor, is
        /// decided here, on the walk; everything else waits in the window.
        /// A file with alternate streams is captured alone: a stream that
        /// cannot be archived is recorded on the walk as it is met.
        /// </summary>
        /// <returns>Whether the file was started in flight.</returns>
        private async ValueTask<bool> TryStartInFlightAsync(
            ScanEntry entry, CatalogueTreeEntry? prior, CancellationToken cancellationToken)
        {
            var policy = session.Policy;
            if (policy.Concurrency < 2 ||
                entry.Kind != ScanEntryKind.File ||
                entry.OnlineOnly ||
                entry.AlternateStreamNames.Count > 0 ||
                entry.Length > policy.ShortestSegmentBytes ||
                ChangeDetection.IsContentUnchanged(entry, prior))
            {
                return false;
            }

            var ancestor = prior?.ObjectId
                ?? await FindPriorVersionByHintAsync(entry, cancellationToken).ConfigureAwait(false);
            if (_inFlight.Count >= policy.Concurrency)
            {
                await RecordOldestAsync(cancellationToken).ConfigureAwait(false);
            }

            // Read after the walk has moved on, so through a descriptor of its
            // own: the walk's closes as the scanner advances. Disposed once
            // the file is recorded.
            var detached = job.Source.Detach(entry);
            var tally = session.BackedUp.BeginFile(entry.Length);
            _inFlight.Enqueue(new InFlightLeaf(
                detached,
                prior,
                ancestor,
                tally,
                Task.Run(
                    () => CaptureLeafAsync(detached, prior, ancestor, tally, inFlight: true, cancellationToken).AsTask(),
                    CancellationToken.None)));
            return true;
        }

        /// <summary>Records every file in flight, in the order the scanner gave them.</summary>
        public async ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            while (_inFlight.Count > 0)
            {
                await RecordOldestAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Waits for every file in flight to finish, recording none: each is
        /// recorded, or throws, in its turn. A run that ends early waits here
        /// so that nothing in flight outlives the session it archives into.
        /// </summary>
        public async ValueTask SettleAsync() =>
            await ((Task)Task.WhenAll(_inFlight.Select(leaf => leaf.Outcome))).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        /// <summary>
        /// Records the oldest file in flight once it has finished. One told
        /// its claimant failed is captured again, alone, once the rest have
        /// finished (ADR-0229 §5).
        /// </summary>
        private async ValueTask RecordOldestAsync(CancellationToken cancellationToken)
        {
            var next = _inFlight.Dequeue();
            using var detached = next.Entry.ContentHandle;
            LeafOutcome outcome;
            try
            {
                outcome = await next.Outcome.ConfigureAwait(false);
            }
            catch
            {
                await SettleAsync().ConfigureAwait(false);
                throw;
            }

            if (outcome is LeafAgain)
            {
                await SettleAsync().ConfigureAwait(false);
                outcome = await CaptureLeafAsync(
                        next.Entry, next.Prior, next.Ancestor, next.Tally, inFlight: false, cancellationToken)
                    .ConfigureAwait(false);
                if (outcome is LeafAgain again)
                {
                    outcome = new LeafFailed(next.Entry, CaptureFailureReason.IoError, again.Detail);
                }
            }

            // Recorded as a file captured alone is: its own share is the one
            // the walk is on, and it counts as published if it was.
            var publishedBefore = _fileCount;
            _file = next.Tally;
            try
            {
                Record(outcome);
            }
            finally
            {
                _file = null;
            }

            session.BackedUp.EndFile(next.Tally, published: _fileCount > publishedBefore);
        }

        /// <summary>
        /// Records one leaf's outcome on the walk: its tree entry and facts,
        /// or its failure, in the order the scanner gave the leaves
        /// (ADR-0229 §3).
        /// </summary>
        private void Record(LeafOutcome outcome)
        {
            var entry = outcome.Entry;
            switch (outcome)
            {
                case LeafCaptured captured:
                    EngineDiagnostics.ScanFiles.Add(1, new KeyValuePair<string, object?>("outcome", "captured"));
                    EngineDiagnostics.ScanBytes.Add(entry.Length);
                    Log.FileCaptured(
                        logger, new LogPath(entry.RelativePath), entry.Length,
                        captured.Archive?.SegmentReferences.Count ?? 0, captured.Archive?.RecordsWritten ?? 0);
                    _frames.Peek().Add(
                        new TreeEntry(entry.NameBytes, captured.ObjectId, captured.Manifest.EntryKind),
                        AccountsOf(captured.Manifest.Metadata));
                    Published(new PublishedFileVersion(
                        entry.RelativePath, entry.NameBytes, captured.ObjectId, captured.Manifest.EntryKind,
                        captured.Archive,
                        entry.Metadata.ModifiedAt, entry.Identity?.Device, entry.Identity?.FileId,
                        HasAlternateStreams: captured.Manifest.Metadata.AlternateStreams.Count > 0,
                        MetadataDigest: FileVersionManifestCodec.MetadataDigest(
                            captured.Manifest.Metadata, MetadataRules.FileFlagsOf(captured.Manifest.CaptureDiagnostics)),
                        Streams: captured.Manifest.Metadata.AlternateStreams.Count > 0
                            ? [.. captured.Manifest.Metadata.AlternateStreams.Select(stream => stream.ObjectId)]
                            : null,
                        Runs: captured.Written.ReferenceRuns.Count > 0 ? captured.Written.ReferenceRuns : null));
                    RecordSourceIdentity(entry, captured.ObjectId);
                    break;

                case LeafFailed failed:
                    RecordFailure(entry, failed.Reason, failed.Detail);
                    break;

                case LeafAgain:
                    throw new InvalidOperationException(Strings.FormatFrame_UnknownScanEvent(nameof(LeafAgain)));

                case LeafNotDelivered notDelivered:
                    _providers.Record(entry.RelativePath, notDelivered.Reason, listing: false);
                    Log.OnlineOnlyNotDelivered(logger, new LogPath(entry.RelativePath), notDelivered.Reason);
                    RecordNotFetched(
                        entry, notDelivered.Prior, Strings.FormatTreeWalkPublisher_OnlineOnlyFetchFailed(notDelivered.Reason));
                    break;
            }
        }

        /// <summary>
        /// Records an online-only file the run did not fetch, and counts it
        /// for the set's status (ADR-0193).
        /// </summary>
        private void RecordNotFetched(ScanEntry entry, CatalogueTreeEntry? prior, string detail)
        {
            _notFetched++;
            var said = KeepEarlier(entry, prior, detail, out var kept);
            RecordFailure(entry, CaptureFailureReason.IoError, said, standsIn: kept && StandInsSaid);
        }

        /// <summary>
        /// The failure of an online-only file the run did not fetch, with the
        /// version backed up before put in its place where one is at its name
        /// (ADR-0185 Amendment 3): the newest snapshot then still restores
        /// it, and retention cannot let the last copy go while its provider
        /// stays away. The failure is recorded all the same, so the next
        /// backup walks its folder and asks again; and the version keeps the
        /// time it was modified, so that backup sees the file changed.
        /// </summary>
        /// <remarks>
        /// One found only under another name keeps nothing: a manifest states
        /// its own name, and rewriting it here would claim the earlier content
        /// was modified when this one was.
        /// </remarks>
        private string KeepEarlier(ScanEntry entry, CatalogueTreeEntry? prior, string detail, out bool kept)
        {
            kept = false;
            if (entry.Kind != ScanEntryKind.File
                || prior is not { EntryKind: EntryKind.File }
                || !string.Equals(prior.Path, entry.RelativePath, StringComparison.Ordinal))
            {
                return detail;
            }

            kept = true;

            // The version kept is not read here, so its folder names the
            // accounts of the access lists the file has now.
            _frames.Peek().Add(new TreeEntry(entry.NameBytes, prior.ObjectId, EntryKind.File), AccountsOf(entry.Metadata));
            Published(new PublishedFileVersion(
                entry.RelativePath, entry.NameBytes, prior.ObjectId, EntryKind.File, Archive: null,
                prior.ModifiedAt, prior.IdentityDevice, prior.IdentityFileId, Reused: true,
                HasAlternateStreams: prior.HasAlternateStreams));
            RestAlreadyStored();
            _keptEarlier++;
            return prior.ModifiedAt is { } modified
                ? Strings.FormatTreeWalkPublisher_EarlierVersionStands(
                    detail,
                    DateTimeOffset.FromUnixTimeMilliseconds((long)modified)
                        .ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))
                : Strings.FormatTreeWalkPublisher_EarlierVersionStandsUndated(detail);
        }

        /// <summary>
        /// The manifest as it is written: itself, or, at format 8 for a file
        /// of more pieces than one manifest holds, its references and holes
        /// written as reference runs first and the manifest listing them
        /// (ADR-0202 decisions 3 and 5). Each run is written before the next
        /// is cut.
        /// </summary>
        private async ValueTask<FileVersionManifest> WrittenInRunsAsync(
            FileVersionManifest manifest, CancellationToken cancellationToken)
        {
            if (!FormatVersions.HasReferenceRuns(repositoryFormatVersion))
            {
                return manifest;
            }

            List<ObjectId> runs = [];
            foreach (var run in ReferenceRunCodec.Cut(manifest.SegmentReferences, manifest.SparseExtents, manifest.LogicalLength))
            {
                runs.Add(await builder.AppendManifestAsync(
                    ObjectType.ReferenceRun, ReferenceRunCodec.Encode(run), cancellationToken).ConfigureAwait(false));
            }

            return runs.Count == 0
                ? manifest
                : manifest with { SegmentReferences = [], SparseExtents = [], ReferenceRuns = runs };
        }

        /// <summary>
        /// The prior version's manifest, when this publication can read one
        /// (architecture 06 §4.2). Null disables the rename rewrite and the
        /// file is captured normally.
        /// </summary>
        private ValueTask<FileVersionManifest?> ReadPriorManifestAsync(
            ObjectId objectId, CancellationToken cancellationToken) =>
            manifests is null
                ? ValueTask.FromResult<FileVersionManifest?>(null)
                : manifests.TryReadFileVersionAsync(objectId, cancellationToken);

        /// <summary>
        /// Publishes a file whose bytes did not change but whose name or
        /// metadata did, by rewriting its prior manifest without reading a
        /// byte of its content.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Exactly four things change: the name, its normalisation, the
        /// metadata map, and the ancestry. Everything else — the segment
        /// references, the whole-file hash, the length, the sparse extents,
        /// the segmentation profile, the hardlink group, the capture
        /// diagnostics — is inherited verbatim, because it describes bytes
        /// that were not re-examined and must not be re-stated as though they
        /// had been.
        /// </para>
        /// <para>
        /// The metadata comes from the entry rather than from the prior
        /// manifest, and that is the whole point: it is the half that can have
        /// changed without a single content signal moving. Taking it from the
        /// prior manifest is what discarded a <c>chmod</c>.
        /// </para>
        /// </remarks>
        private async ValueTask PublishInheritedAsync(
            ScanEntry entry,
            CatalogueTreeEntry prior,
            FileVersionManifest priorManifest,
            ReadOnlyMemory<byte> metadataDigest,
            CancellationToken cancellationToken)
        {
            var moved = !string.Equals(prior.Path, entry.RelativePath, StringComparison.Ordinal);
            var rewritten = priorManifest with
            {
                Name = entry.NameBytes,
                NameNormalisation = entry.NameNormalisation,
                Metadata = entry.Metadata,
                ParentVersion = prior.ObjectId,
                CaptureDiagnostics = MetadataRules.WithFileFlags(priorManifest.CaptureDiagnostics, MetadataRules.FileFlagsOf(entry.Diagnostics)),
            };

            var objectId = await builder.AppendManifestAsync(
                ObjectType.FileVersionManifest, FileVersionManifestCodec.Encode(rewritten), cancellationToken)
                .ConfigureAwait(false);

            EngineDiagnostics.ScanFiles.Add(
                1, new KeyValuePair<string, object?>("outcome", moved ? "renamed" : "restated"));
            _frames.Peek().Add(new TreeEntry(entry.NameBytes, objectId, EntryKind.File), AccountsOf(rewritten.Metadata));
            Published(new PublishedFileVersion(
                entry.RelativePath, entry.NameBytes, objectId, EntryKind.File, Archive: null,
                entry.Metadata.ModifiedAt, entry.Identity?.Device, entry.Identity?.FileId, Inherited: rewritten,
                HasAlternateStreams: rewritten.Metadata.AlternateStreams.Count > 0,
                MetadataDigest: metadataDigest));
            RecordSourceIdentity(entry, objectId);
        }

        /// <summary>
        /// The prior snapshot's version of this entry — by path first, then by
        /// stable identity.
        /// </summary>
        /// <param name="entry">The entry being captured.</param>
        /// <returns>The prior version, or <see langword="null"/> when this is a new file.</returns>
        /// <remarks>
        /// Path first because it is the overwhelmingly common case and the
        /// cheaper index. Identity second because a rename or a move changes
        /// the path and changes nothing else, and treating that as a new file
        /// costs a full re-read of unchanged bytes and severs the version
        /// history the user was trying to keep.
        /// </remarks>
        private CatalogueTreeEntry? FindPriorVersion(ScanEntry entry)
        {
            if (catalogue is null || job.PriorSnapshotId is not { } priorSnapshot)
            {
                return null;
            }

            if (catalogue.Read(c => c.LookupPath(priorSnapshot.Span, entry.RelativePath)) is { } byPath)
            {
                return byPath;
            }

            return entry.Identity is { } identity
                ? catalogue.Read(c => c.LookupIdentity(priorSnapshot.Span, identity.Device, identity.FileId))
                : null;
        }

        /// <summary>
        /// The prior version named by the source-identity hints (specification
        /// 06 §11), when the catalogue could not answer.
        /// </summary>
        /// <remarks>
        /// This is the case a rebuilt catalogue produces: paths survive a
        /// forensic rebuild, identities do not, so a file that was renamed
        /// since the last snapshot matches neither index. Without the hints
        /// its new version would claim to be the file's first — a durable loss
        /// caused by a transient cache state. It yields <b>ancestry only</b>;
        /// the content short-circuit above still needs size and modification
        /// time, which a hint does not carry.
        /// </remarks>
        private async ValueTask<ObjectId?> FindPriorVersionByHintAsync(
            ScanEntry entry, CancellationToken cancellationToken)
        {
            if (hints is null || entry.Identity is not { } identity)
            {
                return null;
            }

            return await hints
                .FindAsync(sourceKeys.Derive(job.DeviceId.Span, identity.FileId), cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Records this snapshot's own hint for <paramref name="objectId"/>,
        /// so the next publication can find it after a catalogue rebuild.
        /// </summary>
        private void RecordSourceIdentity(ScanEntry entry, ObjectId objectId)
        {
            if (entry.Identity is not { } identity)
            {
                return;
            }

            // Two versions, one inode, one snapshot: a hardlink group's two
            // names. Neither is the other's ancestor and nothing here can tell
            // which the next rename will mean, so a key claimed for two
            // versions answers nothing at all.
            session.SourceIdentityHints.Claim(sourceKeys.Derive(job.DeviceId.Span, identity.FileId), objectId);
            _hinted = true;
        }

        /// <summary>
        /// Reads and archives a file's content, revalidating it after each
        /// read: its manifest and the archive behind it, or, when no read
        /// completed of a file that kept changing, the failure that says so.
        /// </summary>
        private async ValueTask<(FileVersionManifest? Manifest, ArchiveResult? Archive, LeafFailed? Failed)> CaptureFileAsync(
            ScanEntry entry, FileTally? tally, bool inFlight, CancellationToken cancellationToken)
        {
            var diagnostics = new List<string>(entry.Diagnostics);

            ArchiveResult? archive = null;
            var attempts = 0;
            var consistent = false;
            var substituted = false;
            Exception? readFault = null;

            // Read, then revalidate: a file that changed mid-read is read
            // again, up to the option's bound; content is always a complete
            // read, never a torn one (architecture 06 §1; ADR-0026 §Decision 2).
            while (attempts < Math.Max(1, options.ReadAttempts))
            {
                attempts++;

                try
                {
                    var stream = job.Source.OpenRead(entry);
                    await using (stream.ConfigureAwait(false))
                    {
                        // The archive asks for the file's holes as it reaches
                        // each, and archives a file with none dense.
                        // A file in flight is read into buffers of the small-file
                        // bound, and refused if it grew past it (ADR-0229 §7).
                        archive = stream.CanSeek
                            ? await session.ArchiveSparseFileAsync(
                                stream, entry.SparseExtents, stream.Length, tally, inFlight, cancellationToken).ConfigureAwait(false)
                            : await session.ArchiveFileAsync(
                                stream, priorVersion: null, tally, inFlight, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (IOException exception)
                    when (exception is not FileNotFoundException and not DirectoryNotFoundException && !IsUploadFailure(exception))
                {
                    // A failing medium and a file being rewritten under the
                    // reader raise the same exception type, and only
                    // revalidation tells them apart. An unchanged object that
                    // would not read is an I/O error exactly as it has always
                    // been, so it leaves by the same door.
                    //
                    // The rethrow is a statement rather than a call in the
                    // filter above, and that is not style: an exception raised
                    // inside an exception filter is silently read as "the
                    // filter did not match", so a fault in Revalidate would
                    // lose the classification rather than report it.
                    if (!ChangedSinceScan(entry, job.Source.Revalidate(entry)))
                    {
                        throw;
                    }

                    // Not retried. ReadAttempts is a budget for a file that
                    // CHANGED between reads that each completed, not for a read
                    // that raised, which is recorded as the fault it was.
                    // What the attempt claimed and never appended the session
                    // releases (ADR-0229 §5), so a later file with the same
                    // content writes it rather than naming a record that
                    // never arrived.
                    readFault = exception;
                    break;
                }

                var probe = job.Source.Revalidate(entry);

                // Identity first. Size and modification time detect an
                // ordinary edit; they do not detect the object at this name
                // being replaced by another one, which is what a
                // time-of-check-to-time-of-use attack does — and re-reading
                // would only read the substitute again, so it is recorded and
                // the loop stops rather than retrying.
                if (probe?.Identity is { } observed && entry.Identity is { } expected &&
                    (observed.Device != expected.Device || observed.FileId != expected.FileId))
                {
                    substituted = true;
                    break;
                }

                // Gone, or otherwise unobservable. The bytes are in hand and
                // they are a complete read, but nothing can confirm what they
                // are the content OF — and re-reading cannot help, because the
                // name no longer resolves and the attempt would be spent on a
                // lookup that has already failed. Recorded as inconsistent
                // rather than accepted as clean, which is what a null probe
                // used to mean.
                if (probe is null)
                {
                    break;
                }

                if (probe.Length == archive.LogicalLength &&
                    (probe.ModifiedAtMs is null || entry.Metadata.ModifiedAt is null ||
                     probe.ModifiedAtMs == entry.Metadata.ModifiedAt))
                {
                    consistent = true;
                    break;
                }
            }

            if (readFault is not null && archive is null)
            {
                // No complete read at all, of a file revalidation says was
                // changing while it was read (ADR-0026 §Decision 2). Not a
                // version: there are no bytes to publish, so this is the one
                // place reason 4 belongs. A file that DID yield a complete
                // read falls through instead and keeps it — the ADR's "content
                // is the last complete read" clause — because a log being
                // appended to must not report a backup as partial.
                return (null, null, new LeafFailed(
                    entry,
                    CaptureFailureReason.ChangedDuringRead,
                    $"The file changed while it was being read and no read completed: {readFault.Message}"));
            }

            if (substituted)
            {
                diagnostics.Add("captured-identity-changed");
            }
            else if (!consistent)
            {
                diagnostics.Add($"captured-inconsistent: {attempts}");
            }
            else if (entry.OnlineOnly && job.Source.FreeAgain(entry) is { } notFreed)
            {
                // The backup has the file whole; that the device keeps it too
                // is the provider's to settle, and costs only the space.
                Log.OnlineOnlyNotFreed(logger, new LogPath(entry.RelativePath), notFreed);
            }

            var captured = new FileVersionManifest
            {
                EntryKind = EntryKind.File,
                Name = entry.NameBytes,
                NameNormalisation = entry.NameNormalisation,
                LogicalLength = (ulong)archive!.LogicalLength,
                SegmentReferences = archive.SegmentReferences,
                // The holes the archive found as it read the file, which with
                // its references tile its length, a file with no data at all
                // included: a file that is one hole is described by its extent
                // alone. None when it was archived dense (ADR-0201 Amendment 6).
                SparseExtents = archive.Holes,
                WholeFileHash = archive.WholeFileHash.ToArray(),
                SegmentationProfile = archive.SegmentationProfile.Value,
                Metadata = await CaptureAlternateStreamsAsync(entry, cancellationToken).ConfigureAwait(false),
                HardlinkGroup = entry.Identity is { LinkCount: > 1 } identity
                    ? (ReadOnlyMemory<byte>?)grouper.Derive(job.DeviceId.Span, identity.FileId)
                    : null,
                CaptureDiagnostics = diagnostics,
            };
            return (captured, archive, null);
        }

        /// <summary>
        /// A link's or a special entry's manifest. A link's form is kept as
        /// this repository's format keeps it (ADR-0183 Amendment 1); only a
        /// link carries one.
        /// </summary>
        private FileVersionManifest ZeroContentVersion(ScanEntry entry, EntryKind kind)
        {
            var (form, diagnostics) = kind == EntryKind.Symlink
                ? MetadataRules.KeepLinkForm(repositoryFormatVersion, entry.Diagnostics)
                : (LinkForm.SymbolicLink, entry.Diagnostics);
            return new()
            {
                EntryKind = kind,
                Name = entry.NameBytes,
                NameNormalisation = entry.NameNormalisation,
                LogicalLength = 0,
                SegmentReferences = [],
                WholeFileHash = EmptyHash,
                SegmentationProfile = 0,
                Metadata = entry.Metadata,
                LinkTarget = entry.LinkTarget,
                LinkForm = form,
                HardlinkGroup = entry.Identity is { LinkCount: > 1 } identity
                    ? (ReadOnlyMemory<byte>?)grouper.Derive(job.DeviceId.Span, identity.FileId)
                    : null,
                CaptureDiagnostics = diagnostics,
            };
        }

        /// <summary>
        /// Archives each named alternate stream as a single-segment record
        /// (ADR-0026 §Decision 5); one that does not fit becomes error
        /// reason 6 naming the stream, and the file itself still captures.
        /// </summary>
        private async ValueTask<EntryMetadata> CaptureAlternateStreamsAsync(
            ScanEntry entry, CancellationToken cancellationToken)
        {
            if (entry.AlternateStreamNames.Count == 0)
            {
                return entry.Metadata;
            }

            var streams = new List<AlternateStreamEntry>();
            foreach (var (streamName, _) in entry.AlternateStreamNames)
            {
                try
                {
                    var stream = job.Source.OpenAlternateStream(entry, streamName);
                    await using (stream.ConfigureAwait(false))
                    {
                        var record = await session.TryArchiveSingleSegmentAsync(stream, cancellationToken)
                            .ConfigureAwait(false);

                        if (record is null)
                        {
                            _failures.Add(new CaptureFailure(
                                SplitPath(entry.RelativePath),
                                CaptureFailureReason.TooLarge,
                                $"Alternate stream '{streamName}' exceeds one segment — the v1 bound (ADR-0026 §Decision 5)."));
                            continue;
                        }

                        streams.Add(new AlternateStreamEntry(
                            Encoding.UTF8.GetBytes(streamName), record.ObjectId, record.Length));
                    }
                }
                catch (Exception exception) when (IsTheFilesOwn(exception))
                {
                    _failures.Add(new CaptureFailure(
                        SplitPath(entry.RelativePath),
                        ClassifyFailure(exception),
                        $"Alternate stream '{streamName}': {exception.Message}"));
                }
            }

            return entry.Metadata with { AlternateStreams = streams };
        }

        /// <summary>
        /// Whether revalidation says the object is no longer the one the scan
        /// classified. Compared against the <em>scan's</em> values rather than
        /// against an archive result, because this is the question asked when
        /// there is no archive result — the read never finished.
        /// </summary>
        private static bool ChangedSinceScan(ScanEntry entry, RevalidationProbe? probe) =>
            probe is null
            || (probe.Identity is { } observed && entry.Identity is { } expected &&
                (observed.Device != expected.Device || observed.FileId != expected.FileId))
            || probe.Length != entry.Length
            || (probe.ModifiedAtMs is not null && entry.Metadata.ModifiedAt is not null &&
                probe.ModifiedAtMs != entry.Metadata.ModifiedAt);

        /// <summary>
        /// Whether a failure raised while a file was captured is that file's:
        /// an I/O or access failure, and not a blob the store would not take.
        /// A blob is sealed and handed over inside whichever capture fills
        /// it, so the store's failure surfaces there; it fails the run at
        /// once, in the store's words (ADR-0046 Amendment 3).
        /// </summary>
        private bool IsTheFilesOwn(Exception exception) =>
            exception is IOException or UnauthorizedAccessException && !IsUploadFailure(exception);

        /// <summary>The rest of the file the walk is on is content the store already holds.</summary>
        private void RestAlreadyStored()
        {
            if (_file is { } file)
            {
                session.BackedUp.RestAlreadyStored(file);
            }
        }

        private bool IsUploadFailure(Exception exception) =>
            session.IsUploadFailure(exception) || builder.IsUploadFailure(exception);

        /// <summary>Counts, logs and records one file's failure — the walker's single door out.</summary>
        private void RecordFailure(ScanEntry entry, CaptureFailureReason reason, string detail, bool standsIn = false)
        {
            EngineDiagnostics.ScanFiles.Add(1, new KeyValuePair<string, object?>("outcome", "failed"));
            Log.FileFailed(logger, new LogPath(entry.RelativePath), detail);
            _failures.Add(new CaptureFailure(SplitPath(entry.RelativePath), reason, detail, standsIn));
        }

        /// <summary>
        /// Whether a failure may say what stands in its place: from format 7,
        /// where a file kept its version or a folder its tree (ADR-0197). A
        /// reader that predates format 7 refuses an error manifest saying it.
        /// </summary>
        private bool StandInsSaid => FormatVersions.HasStandInFailures(repositoryFormatVersion);

        private static CaptureFailure ToCaptureFailure(ScanFailure failure) =>
            new(SplitPath(failure.RelativePath), failure.Reason, failure.Detail);

        private static CaptureFailureReason ClassifyFailure(Exception exception) => exception switch
        {
            UnauthorizedAccessException => CaptureFailureReason.Permission,
            FileNotFoundException or DirectoryNotFoundException => CaptureFailureReason.NotFound,
            _ => CaptureFailureReason.IoError,
        };

        private static List<ReadOnlyMemory<byte>> SplitPath(string relativePath) =>
            [.. relativePath.Split('/').Select(component => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(component))];
    }

    /// <summary>SIDs in binary form, equal where their bytes are.</summary>
    private sealed class SidBytes : IEqualityComparer<byte[]>
    {
        public static readonly SidBytes Instance = new();

        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj)
        {
            var hash = new HashCode();
            hash.AddBytes(obj);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    /// Turns the publication's own knowledge into progress a client can watch.
    /// </summary>
    /// <remarks>
    /// Counts and, since contract 1.22, the one path being processed
    /// (ADR-0050): progress travels only to authenticated callers — the same
    /// audience directory listings show every path to — and an operator
    /// staring at a long meter wants to know WHAT is slow. The path rides
    /// the coalesced feed, so it is a sample of the walk, not a ledger of it.
    /// </remarks>
    private sealed class PublicationProgress(IJobProgressReporter? reporter, ReadOnlyMemory<byte> snapshotId)
    {
        // The feed is a courtesy to a UI, not a ledger: reports coalesce to
        // one per interval — whichever of the two trips first — with state
        // transitions always emitted, so the terminal numbers a transition
        // carries are exact even when per-file reports were skipped. The
        // interval exists because the per-file version of this took the
        // hub's lock for every scanned file of every run, watched or not.
        private const int EmitEveryFiles = 64;
        private static readonly TimeSpan EmitEvery = TimeSpan.FromMilliseconds(100);

        // Reports come from the walk, from upload workers when a blob lands,
        // and from the hint writers; one gate keeps each report whole.
        private readonly Lock _gate = new();
        private readonly string _jobId = Convert.ToHexString(snapshotId.Span).ToLowerInvariant();
        private long _folded;
        private long _reused;
        private long _seen;
        private long _stored;
        private long? _totalFiles;
        private long? _totalBytes;
        private long _lastEmittedFiles;
        private long _lastEmittedAt;
        private JobState _lastState = (JobState)(-1);
        private long _files;
        private int _failures;
        private string? _currentFile;
        private BackedUpTally? _backedUp;
        private long? _hintsWritten;
        private long? _hintsTotal;

        public void Enter(JobState state)
        {
            lock (_gate)
            {
                Emit(state, files: 0, failures: 0, force: state != _lastState);
            }
        }

        /// <summary>The counting pass's running tally, before the plan is fixed.</summary>
        public void Counting(long counted)
        {
            lock (_gate)
            {
                Emit(JobState.Scanning, counted, failures: 0, force: false);
            }
        }

        /// <summary>
        /// Fixes the plan: every report from here on carries the counted
        /// totals, and the meters downstream gain their denominator.
        /// </summary>
        public void PlanFixed(long totalFiles, long totalBytes)
        {
            lock (_gate)
            {
                _totalFiles = totalFiles;
                _totalBytes = totalBytes;
                Emit(JobState.Scanning, totalFiles, failures: 0, force: true);
            }
        }

        /// <summary>
        /// Reports what the session has backed up from here on, and again
        /// each time an acknowledged blob moves it — a few times a minute at
        /// production blob sizes, so each is reported rather than coalesced.
        /// </summary>
        public void Track(BackedUpTally backedUp)
        {
            lock (_gate)
            {
                _backedUp = backedUp;
            }

            backedUp.Advanced = () =>
            {
                lock (_gate)
                {
                    Emit(_lastState, _files, _failures, force: true);
                }
            };
        }

        public void Observe(JobState state, WalkProgress walked, int failures)
        {
            lock (_gate)
            {
                _folded = walked.Files;
                _reused = walked.Reused;
                _seen = walked.Seen;
                _stored = walked.Stored;
                _currentFile = walked.CurrentFile ?? _currentFile;
                Emit(state, walked.Files, failures, force: state != _lastState);
            }
        }

        /// <summary>The run starts writing its source-identity hints: the finishing count appears.</summary>
        public void HintsOwed(int total)
        {
            lock (_gate)
            {
                _hintsTotal = total;
                _hintsWritten = 0;
                Emit(_lastState, _files, _failures, force: true);
            }
        }

        /// <summary>
        /// A pack of <paramref name="count"/> hints landed, or was refused and
        /// passed over; the last one always reports.
        /// </summary>
        public void HintsWritten(int count)
        {
            lock (_gate)
            {
                _hintsWritten = (_hintsWritten ?? 0) + count;
                Emit(_lastState, _files, _failures, force: _hintsWritten >= _hintsTotal);
            }
        }

        private void Emit(JobState state, long files, int failures, bool force)
        {
            _files = files;
            _failures = failures;
            if (reporter is null)
            {
                return;
            }

            if (!force
                && files - _lastEmittedFiles < EmitEveryFiles
                && Stopwatch.GetElapsedTime(_lastEmittedAt) < EmitEvery)
            {
                return;
            }

            _lastState = state;
            _lastEmittedFiles = files;
            _lastEmittedAt = Stopwatch.GetTimestamp();
            var backedUp = _backedUp?.Read();
            reporter.Report(new JobProgress(
                _jobId, state, files, _folded, _reused, failures, _seen, _stored, _totalFiles, _totalBytes,
                _currentFile, backedUp?.Bytes, _hintsWritten, _hintsTotal, backedUp?.Files));
        }
    }
}

/// <summary>
/// Writes one directory's tree chain (specification 06 §5, §9): entries are
/// split into shards below the metadata object limit, the <b>last</b> shard
/// is appended first so every continuation names an already-appended
/// manifest, and the head — carrying name, normalisation, and metadata —
/// goes last; its object identifier is what the parent's entry names. Each
/// manifest names the accounts its own entries' access lists name, and the
/// head the folder's own too (06 §5.1).
/// </summary>
public static class TreeChainWriter
{
    /// <summary>
    /// The per-shard budget for estimated entry bytes. Held well under the
    /// 16 MiB metadata object limit because the estimate is per-entry
    /// (name + object id + array overhead) and deliberately conservative.
    /// </summary>
    public const int DefaultShardBudget = 15 * 1024 * 1024;

    /// <summary>Writes the chain and returns the head manifest's object identifier.</summary>
    /// <param name="builder">Where the manifests are appended.</param>
    /// <param name="entries">The directory's entries, in the scanner's byte-sorted order.</param>
    /// <param name="name">The directory's own name.</param>
    /// <param name="normalisation">How <paramref name="name"/> was normalised.</param>
    /// <param name="metadata">The directory's own metadata, carried by the head.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <param name="shardBudget">The per-shard budget for estimated entry bytes.</param>
    /// <param name="written">
    /// Receives every manifest of the chain as it is appended, the head last,
    /// so a caller can record what the snapshot is made of — continuations
    /// included, which no parent entry names.
    /// </param>
    /// <param name="folderAccounts">The accounts the directory's own access lists name, which the head names (key 6).</param>
    /// <param name="entryAccounts">
    /// Each entry's accounts, by its place in <paramref name="entries"/>, which
    /// the manifest holding the entry names; null where no entry names any.
    /// </param>
    public static async ValueTask<ObjectId> WriteAsync(
        ManifestBuilder builder,
        IReadOnlyList<TreeEntry> entries,
        ReadOnlyMemory<byte> name,
        NameNormalisation normalisation,
        EntryMetadata metadata,
        CancellationToken cancellationToken,
        int shardBudget = DefaultShardBudget,
        Action<ObjectId>? written = null,
        IReadOnlyList<AccountName>? folderAccounts = null,
        IReadOnlyList<IReadOnlyList<AccountName>?>? entryAccounts = null)
    {
        var shards = Shard(entries, shardBudget, folderAccounts, entryAccounts);

        // Continuations point forward, so the chain is written backwards:
        // the tail first, each predecessor naming an appended successor.
        ObjectId? continuation = null;
        for (var i = shards.Count - 1; i >= 1; i--)
        {
            var shard = new TreeManifest { Entries = shards[i].Entries, Continuation = continuation, AccountNames = shards[i].Named };
            continuation = await builder.AppendManifestAsync(
                ObjectType.TreeManifest, TreeManifestCodec.Encode(shard), cancellationToken).ConfigureAwait(false);
            written?.Invoke(continuation.Value);
        }

        var head = new TreeManifest
        {
            Entries = shards[0].Entries,
            Name = name,
            NameNormalisation = normalisation,
            Metadata = metadata,
            Continuation = continuation,
            AccountNames = shards[0].Named,
        };

        var headId = await builder.AppendManifestAsync(
            ObjectType.TreeManifest, TreeManifestCodec.Encode(head), cancellationToken).ConfigureAwait(false);
        written?.Invoke(headId);
        return headId;
    }

    /// <summary>
    /// The head manifest's object identifier <see cref="WriteAsync"/> returns
    /// for the same arguments, without appending anything.
    /// </summary>
    public static ObjectId HeadIdOf(
        ManifestBuilder builder,
        IReadOnlyList<TreeEntry> entries,
        ReadOnlyMemory<byte> name,
        NameNormalisation normalisation,
        EntryMetadata metadata,
        int shardBudget = DefaultShardBudget,
        IReadOnlyList<AccountName>? folderAccounts = null,
        IReadOnlyList<IReadOnlyList<AccountName>?>? entryAccounts = null)
    {
        ThrowHelper.ThrowIfNull(builder);

        var shards = Shard(entries, shardBudget, folderAccounts, entryAccounts);
        ObjectId? continuation = null;
        for (var i = shards.Count - 1; i >= 1; i--)
        {
            var shard = new TreeManifest { Entries = shards[i].Entries, Continuation = continuation, AccountNames = shards[i].Named };
            continuation = builder.IdentifierOf(ObjectType.TreeManifest, TreeManifestCodec.Encode(shard));
        }

        var head = new TreeManifest
        {
            Entries = shards[0].Entries,
            Name = name,
            NameNormalisation = normalisation,
            Metadata = metadata,
            Continuation = continuation,
            AccountNames = shards[0].Named,
        };

        return builder.IdentifierOf(ObjectType.TreeManifest, TreeManifestCodec.Encode(head));
    }

    /// <summary>
    /// Splits the entries into shards by their estimated bytes. An account
    /// counts toward a shard's budget once, as its manifest names it once,
    /// and the folder's own toward the head's.
    /// </summary>
    private static List<TreeShard> Shard(
        IReadOnlyList<TreeEntry> entries,
        int shardBudget,
        IReadOnlyList<AccountName>? folderAccounts,
        IReadOnlyList<IReadOnlyList<AccountName>?>? entryAccounts)
    {
        ThrowHelper.ThrowIfNull(entries);
        if (entryAccounts is not null && entryAccounts.Count != entries.Count)
        {
            throw new ArgumentException(Strings.TreeChainWriter_EntryAccountsBesideEntries, nameof(entryAccounts));
        }

        var shards = new List<TreeShard> { new() };
        shards[0].Estimate = shards[0].Unnamed(folderAccounts ?? []);
        shards[0].Name(folderAccounts ?? []);

        for (var at = 0; at < entries.Count; at++)
        {
            var entry = entries[at];
            var accounts = entryAccounts?[at] ?? [];
            var estimate = entry.Name.Length + ObjectId.Size + 16 + shards[^1].Unnamed(accounts);
            if (shards[^1].Estimate + estimate > shardBudget && shards[^1].Entries.Count > 0)
            {
                shards.Add(new());
                estimate = entry.Name.Length + ObjectId.Size + 16 + shards[^1].Unnamed(accounts);
            }

            var shard = shards[^1];
            shard.Entries.Add(entry);
            shard.Estimate += estimate;
            shard.Name(accounts);
        }

        return shards;
    }

    /// <summary>One manifest of a chain, as it is filled: its entries, the accounts they name, and its estimated bytes.</summary>
    private sealed class TreeShard
    {
        private readonly SortedSet<AccountName> _accounts = new(AccountName.IdOrder);

        public List<TreeEntry> Entries { get; } = [];

        public int Estimate { get; set; }

        /// <summary>Key 6 of the manifest: the accounts it names, in key 6's order, or null where it names none.</summary>
        public IReadOnlyList<AccountName>? Named => _accounts.Count == 0 ? null : [.. _accounts];

        /// <summary>The estimated bytes of those of <paramref name="accounts"/> this manifest does not name yet.</summary>
        public int Unnamed(IReadOnlyList<AccountName> accounts)
        {
            var estimate = 0;
            foreach (var account in accounts)
            {
                if (!_accounts.Contains(account))
                {
                    estimate += Encoding.UTF8.GetByteCount(account.Name) + account.Sid.Length + 16;
                }
            }

            return estimate;
        }

        public void Name(IReadOnlyList<AccountName> accounts) => _accounts.UnionWith(accounts);
    }
}
