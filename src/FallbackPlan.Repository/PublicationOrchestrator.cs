using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>
/// A durable-intent guard over blob uploads (specification 08 §3.1, §4):
/// before a blob's bytes leave the process, the scope guarantees an
/// unretired intent naming that blob is durable in the store.
/// </summary>
public interface IIntentScope
{
    /// <summary>Ensures a durable intent names <paramref name="blobId"/> before returning.</summary>
    ValueTask EnsureCoveredAsync(BlobId blobId, CancellationToken cancellationToken);
}

/// <summary>The nine steps of the canonical publication order (specification 08 §10).</summary>
public enum PublicationStep
{
    /// <summary>
    /// 0 — before the first step: nothing is durable yet. Not a step of the
    /// order; the value a failure log carries when a publication died in the
    /// preparation window — the spool hygiene sweep, the source probe, the
    /// rule check — with no intent published.
    /// </summary>
    Preparing = 0,

    /// <summary>1 — the write intent is durable.</summary>
    PublishIntent = 1,

    /// <summary>2 — the source is scanned.</summary>
    ScanSource = 2,

    /// <summary>3 — segmentation, comparison, compression, encryption, assembly.</summary>
    SegmentAndSeal = 3,

    /// <summary>4 — blobs sealed and uploaded.</summary>
    UploadBlobs = 4,

    /// <summary>5 — acknowledgements verified.</summary>
    VerifyAcknowledgements = 5,

    /// <summary>6 — index deltas published, referencing now-durable blobs.</summary>
    PublishIndexDeltas = 6,

    /// <summary>7 — the signed snapshot published, referencing an already-published root tree.</summary>
    PublishSnapshot = 7,

    /// <summary>8 — the intent retired.</summary>
    RetireIntent = 8,

    /// <summary>9 — the local job marked complete.</summary>
    Complete = 9,
}

/// <summary>
/// Observes publication steps — the F1 interruption harness's kill points: an
/// observer that throws after step <em>n</em> is a crash between <em>n</em>
/// and <em>n</em>+1.
/// </summary>
public interface IPublicationObserver
{
    /// <summary>Called after each step's effects are durable.</summary>
    void AfterStep(PublicationStep completedStep);
}

/// <summary>One publication job: a single file version in phase 0.</summary>
/// <remarks>
/// <see cref="CaptureDiagnostics"/> lands in the file-version manifest's
/// key 13 — the one legitimate home for import provenance (FR-CP-002): an
/// imported version is otherwise format-indistinguishable from a native one.
/// </remarks>
public sealed record BackupJob(
    Stream Source,
    ReadOnlyMemory<byte> FileName,
    ReadOnlyMemory<byte> DeviceId,
    ReadOnlyMemory<byte> BackupSetId,
    ReadOnlyMemory<byte> SnapshotId,
    ulong NowUnixMilliseconds,
    ulong DeclaredMaxDurationMs,
    ulong ExpiryGeneration,
    string ClientVersion,
    IReadOnlyList<string>? CaptureDiagnostics = null);

/// <summary>The published outcome.</summary>
public sealed record PublishedSnapshot(
    ObjectId SnapshotObjectId,
    ObjectId FileVersionObjectId,
    ObjectId RootTreeObjectId,
    ObjectId PolicyObjectId,
    IReadOnlyList<DeltaId> DeltaIds,
    ulong IntentSequence,
    ArchiveResult Archive,
    IReadOnlyList<ArchivedBlob> MetadataBlobs);

/// <summary>
/// The canonical publication order (specification 08 §10; FR-SNP-001,
/// FR-SNP-004, FR-SNP-005), as the only publication path: intent → scan →
/// segment/seal → upload → verify → index deltas → signed snapshot →
/// retirement → complete. The invariant underneath: <b>every object a
/// published object references is already durable</b> — steps 4 → 6 → 7 are
/// the ordering that guarantees it.
/// </summary>
/// <remarks>
/// Step 8's audit record is published for destructive purposes only —
/// specification 08 §6 defines audit records for destructive operations,
/// and a backup is not one; its step-8 action is the retirement event.
/// </remarks>
public sealed partial class PublicationOrchestrator
{
    private readonly CapturePolicy _policy;
    private readonly RepositoryId _repositoryId;
    private readonly WriterId _writerId;
    private readonly KeyGeneration _generation;
    private readonly RepositoryKeySet _keys;
    private readonly RepositoryWriteCredential _credential;
    private readonly IObjectStore _store;
    private readonly WriterSequence _sequence;
    private readonly string _spoolDirectory;

    // The descriptor's version, carried whole rather than resolved here:
    // what each blob is stamped with depends on its class as well, and
    // FormatVersions.ContainerVersion is the one place that decides.
    private readonly ushort _repositoryFormatVersion;
    private readonly IPublicationObserver? _observer;
    private readonly Catalogue.Catalogue? _catalogue;
    private readonly IJobProgressReporter? _progress;
    private readonly ILogger _logger;

    /// <summary>
    /// Called on the version writer before each transaction it opens
    /// (ADR-0236 §1). A test sets it before the publication it holds; it
    /// runs off the walk, so holding it holds only the writer.
    /// </summary>
    internal Action? BeforeVersionsWritten { get; set; }

    /// <summary>
    /// Creates an orchestrator for one writer. When
    /// <paramref name="catalogue"/> is supplied, each completed publication
    /// is projected into it live (architecture 02 §7) — and its location
    /// index answers the segment-reuse and unchanged-file questions for
    /// incremental jobs. The catalogue stays a cache: publication
    /// correctness never depends on it.
    /// </summary>
    /// <exception cref="NewerFormatException">The repository is at a format newer than this build writes.</exception>
    public PublicationOrchestrator(
        CapturePolicy policy,
        RepositoryId repositoryId,
        WriterId writerId,
        KeyGeneration generation,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        IObjectStore store,
        WriterSequence sequence,
        string spoolDirectory,
        ushort repositoryFormatVersion,
        IPublicationObserver? observer = null,
        Catalogue.Catalogue? catalogue = null,
        IJobProgressReporter? progress = null,
        ILogger? logger = null)
    {
        _catalogue = catalogue;
        _repositoryFormatVersion = repositoryFormatVersion;
        ThrowHelper.ThrowIfNull(policy);
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(credential);
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(sequence);
        ThrowHelper.ThrowIfNullOrWhiteSpace(spoolDirectory);

        // Before any spool, intent or blob exists: a publication into a
        // repository a newer build upgraded would be this build's guess at
        // that format's rules (specification 11 §5.3).
        NewerFormatException.ThrowIfNewer(repositoryFormatVersion);

        // FR-DED-004's gate, enforced where publications start: the
        // unverified domain reuses other writers' segments without reading
        // them, and it cannot be enabled without the acknowledgement that
        // records what that risks.
        if (policy.DedupTrustDomain == DedupTrustDomain.RepositoryUnverified
            && !policy.AcknowledgesUnverifiedDedupRisk)
        {
            throw new ArgumentException(
                "The repository-unverified trust domain requires the explicit acknowledgement that a "
                + "faulty or hostile writer can corrupt other devices' backups (FR-DED-004).",
                nameof(policy));
        }

        // ADR-0042 §7's gate, in the same place: the repository domain
        // verifies other writers' segments by READING their content, and a
        // writer holds no content key — every verification would answer
        // unavailable and quietly turn the hardened domain into re-archiving.
        // Refused with the remedy named rather than left to degrade; the
        // device domain is the default (ADR-0006, amended).
        if (policy.DedupTrustDomain == DedupTrustDomain.Repository)
        {
            throw new ArgumentException(
                "The repository trust domain verifies other writers' segments by reading their content, "
                + "which a writer cannot do (ADR-0042). Use the device domain — the default — or "
                + "repository-unverified with its acknowledgement.",
                nameof(policy));
        }

        _policy = policy;
        _repositoryId = repositoryId;
        _writerId = writerId;
        _generation = generation;
        _keys = keys;
        _credential = credential;
        _store = store;
        _sequence = sequence;
        _spoolDirectory = spoolDirectory;
        _observer = observer;
        _progress = progress;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// The most one of this publication's deltas may hold, encoded
    /// (<see cref="IndexDeltaBudget"/>; FR-MAN-008). A publication whose
    /// entries exceed it publishes several deltas, cut at blob boundaries.
    /// </summary>
    /// <remarks>
    /// Set lower only by a test that needs a cut without the quarter of a
    /// million records the default takes to reach.
    /// </remarks>
    public int DeltaByteBudget { get; init; } = IndexDeltaBudget.Default;

    /// <summary>Runs one publication end to end.</summary>
    public async ValueTask<PublishedSnapshot> PublishAsync(BackupJob job, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(job);

        // Preparing until the intent is durable: a failure in the pre-intent
        // window (the hygiene sweep, the void deltas) completed no step.
        _lastStep = PublicationStep.Preparing;

        try
        {
            return await PublishCoreAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (Failed(failure, job))
        {
            // Unreachable: the filter records and declines, leaving the
            // exception and its stack for the caller.
            throw;
        }
    }

    private bool Failed(Exception failure, BackupJob job)
    {
        Log.PublicationFailed(_logger, LogId.Snapshot(job.SnapshotId), _lastStep, failure);
        return false;
    }

    private async ValueTask<PublishedSnapshot> PublishCoreAsync(BackupJob job, CancellationToken cancellationToken)
    {

        // Wrapped once for the whole publication rather than at each call:
        // CA1873 objects to work inside a logging argument, and it is right to
        // — an argument is evaluated whether or not the level is on.
        var snapshotForLog = LogId.Snapshot(job.SnapshotId);
        Log.PublicationStarting(_logger, snapshotForLog, _repositoryId, _writerId);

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

        // Leftovers first: numbers a previous run allocated and never
        // accounted for get their void deltas (07 §4) before new work — a
        // crash's and a cancellation's alike, on the next publication rather
        // than the next restart (ADR-0029 §4). Reading the obligations here
        // is safe because this set's writer sequence has exactly one
        // publication against it — the pool widened the lane, not the
        // per-set hold (ADR-0047): nothing else is allocating.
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
        RecordStep(PublicationStep.PublishIntent, snapshotForLog);

        // Step 2: scan. Phase 0's job is one stream; the scan is its metadata.
        _observer?.AfterStep(PublicationStep.ScanSource);
        RecordStep(PublicationStep.ScanSource, snapshotForLog);

        // Steps 3–4: segment, compare, compress, encrypt, assemble, seal,
        // upload — each blob named by a durable record before its put.
        var archiver = new FileArchiver(
            _policy, _repositoryId, _writerId, _generation, _keys, _store, scope, _spoolDirectory,
            _repositoryFormatVersion, scope, _logger);
        var archive = await archiver.ArchiveAsync(job.Source, cancellationToken).ConfigureAwait(false);
        _observer?.AfterStep(PublicationStep.SegmentAndSeal);
        RecordStep(PublicationStep.SegmentAndSeal, snapshotForLog);

        // The manifest graph rides in metadata blobs uploaded in the same
        // step-4 window; the snapshot's discoverable copy waits for step 7.
        var builder = new ManifestBuilder(
            _repositoryId, _writerId, _generation, _keys, _store, scope, _spoolDirectory,
            _policy.BlobWriteProfile, _repositoryFormatVersion, scope, logger: _logger);

        ObjectId fileVersionId, rootTreeId, policyId, snapshotObjectId;
        SnapshotManifest snapshot;
        byte[] encodedSnapshot;

        await using (builder.ConfigureAwait(false))
        {
            var fileVersion = ManifestBuilder.FromArchiveResult(
                archive, job.FileName, NameNormalisation.Unknown, EntryMetadata.Empty, parentVersion: null,
                job.CaptureDiagnostics);
            fileVersionId = await builder.AppendManifestAsync(
                ObjectType.FileVersionManifest, FileVersionManifestCodec.Encode(fileVersion), cancellationToken)
                .ConfigureAwait(false);

            var tree = new TreeManifest
            {
                Entries = [new TreeEntry(job.FileName, fileVersionId, EntryKind.File)],
                Name = "/"u8.ToArray(),
                NameNormalisation = NameNormalisation.Unknown,
                Metadata = EntryMetadata.Empty,
            };
            rootTreeId = await builder.AppendManifestAsync(
                ObjectType.TreeManifest, TreeManifestCodec.Encode(tree), cancellationToken).ConfigureAwait(false);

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
            };
            policyId = await builder.AppendManifestAsync(
                ObjectType.PolicyManifest, PolicyManifestCodec.Encode(policy), cancellationToken).ConfigureAwait(false);

            snapshot = new SnapshotManifest
            {
                SnapshotId = job.SnapshotId,
                DeviceId = job.DeviceId,
                BackupSetId = job.BackupSetId,
                CaptureStartedAt = job.NowUnixMilliseconds,
                CaptureCompletedAt = job.NowUnixMilliseconds,
                RootTree = rootTreeId,
                PolicyManifest = policyId,
                ConsistencyMethod = 1,
                CaptureStatus = 1,
                SourceFilesystem = new SourceFilesystem(CaseSensitive: true, SupportsSparse: false, Name: "stream"),
                PublicationGeneration = _generation.Value,
                ClientVersion = job.ClientVersion,
            };

            using (var signer = RepositorySigner.Create(_credential, _generation))
            {
                encodedSnapshot = SnapshotManifestCodec.Encode(
                    snapshot, signer.Sign(SnapshotManifestCodec.EncodeForSigning(snapshot)));
            }

            snapshotObjectId = await builder.AppendManifestAsync(
                ObjectType.SnapshotManifest, encodedSnapshot, cancellationToken).ConfigureAwait(false);

            await builder.FlushAsync(cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.UploadBlobs);
            RecordStep(PublicationStep.UploadBlobs, snapshotForLog);

            // Step 5: every put's acknowledgement was awaited and checked as
            // it happened; this step is where a batching store would drain.
            _observer?.AfterStep(PublicationStep.VerifyAcknowledgements);
            RecordStep(PublicationStep.VerifyAcknowledgements, snapshotForLog);

            // Step 6: index deltas referencing the now-durable blobs —
            // entries projected from the sealed record tables (07 §10).
            var deltas = await PublishIndexDeltasAsync(
                indexPublisher, archive.Blobs.Concat(builder.Blobs), cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.PublishIndexDeltas);
            RecordStep(PublicationStep.PublishIndexDeltas, snapshotForLog);

            // Step 7: the snapshot's discoverable standalone copy — same
            // bytes, same object identifier as the in-blob record. It rides
            // under the intent's sequence, hint-style (ADR-0022 §Decision 7):
            // /snapshots/… is not a sequence-addressed key, so a number of
            // its own could satisfy none of the four accounting cases and
            // would surface as a void delta on the next run, forever.
            await builder.WriteStandaloneSnapshotAsync(
                snapshot, encodedSnapshot, intentSequence, cancellationToken).ConfigureAwait(false);
            _observer?.AfterStep(PublicationStep.PublishSnapshot);
            RecordStep(PublicationStep.PublishSnapshot, snapshotForLog);

            // Step 8: retirement — an event, not a heartbeat (08 §5) — and
            // what accounts for the numbers the intent named and the backup
            // never used (ADR-0092).
            await journal.PublishAsync(
                JournalRecordKind.IntentRetirement,
                new JournalPayload.IntentRetirement(intentSequence, IntentOutcome.Completed),
                job.NowUnixMilliseconds,
                _generation.Value,
                cancellationToken).ConfigureAwait(false);
            scope.Settle();
            _observer?.AfterStep(PublicationStep.RetireIntent);
            RecordStep(PublicationStep.RetireIntent, snapshotForLog);

            // Step 9: the local job is complete.
            _observer?.AfterStep(PublicationStep.Complete);
            RecordStep(PublicationStep.Complete, snapshotForLog);

            Log.PublicationComplete(
                _logger,
                snapshotForLog,
                archive.LogicalLength,
                archive.RecordsWritten,
                archive.Blobs.Count);

            return new PublishedSnapshot(
                snapshotObjectId, fileVersionId, rootTreeId, policyId, [.. deltas.Select(delta => delta.DeltaId)],
                intentSequence, archive, builder.Blobs);
        }
    }

    /// <summary>
    /// Step 6: every record of every blob the publication wrote, as entries
    /// cut into deltas at blob boundaries under <see cref="DeltaByteBudget"/>
    /// and published in that order (07 §2; FR-MAN-008). Each blob's table is
    /// read and projected as the cut reaches it, and each delta published
    /// before the next is cut, so the publication holds one delta's entries
    /// at a time rather than the snapshot's (ADR-0201).
    /// </summary>
    /// <remarks>
    /// The Merkle commitment over the same bytes as the flat digest is the one
    /// a peer can be challenged under without the blob crossing the wire. It
    /// rides beside the digest at format 3 and above only (07 §2.3): a reader
    /// that predates key 11 refuses a delta carrying it, and such a reader is
    /// entitled to read a format-2 repository.
    /// </remarks>
    private async ValueTask<IReadOnlyList<(DeltaId DeltaId, IndexDelta Delta)>> PublishIndexDeltasAsync(
        IndexPublisher indexPublisher, IEnumerable<ArchivedBlob> blobs, CancellationToken cancellationToken)
    {
        var publishRoots = FormatVersions.HasRelocatableRecords(_repositoryFormatVersion);
        var covered = blobs
            .Select(blob => new CoveredBlob(
                blob.BlobId,
                blob.Digest.ToArray(),
                publishRoots ? (ReadOnlyMemory<byte>?)blob.MerkleRoot.ToArray() : null,
                [.. blob.RecordTable.Select(record => new IndexEntry(
                    record.ObjectId,
                    blob.BlobId,
                    record.PhysicalOffset,
                    record.StoredLength,
                    record.CompressionProfileValue,
                    record.EncryptionProfileValue,
                    IndexEntryType.Insertion))]));

        var published = new List<(DeltaId DeltaId, IndexDelta Delta)>();
        foreach (var part in IndexDeltaBudget.SplitAsItGoes(covered, DeltaByteBudget))
        {
            published.Add(await indexPublisher.PublishDeltaDetailedAsync(
                _generation.Value,
                part.CoveredBlobIds,
                part.Entries,
                part.CoveredBlobDigests,
                part.CoveredBlobMerkleRoots,
                cancellationToken).ConfigureAwait(false));
        }

        return published;
    }
}
