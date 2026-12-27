using Bodu;
using System.Security.Cryptography;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;

namespace FallbackPlan.Agent;

/// <summary>One backup's outcome, as the service reports it.</summary>
/// <param name="SetName">The set that ran.</param>
/// <param name="Outcome">One of <c>ran</c>, <c>failed</c>, <c>cancelled</c>.</param>
/// <param name="Detail">What to tell the operator.</param>
public sealed record BackupOutcome(string SetName, string Outcome, string? Detail);

/// <summary>
/// Runs one backup set against the service's shared repository, catalogue and
/// writer sequence.
/// </summary>
/// <remarks>
/// This used to construct its own <c>WriterSequence</c> per set per poll, which
/// is precisely the shape ADR-0028 found unsafe: a sequence allocator that
/// loads its file once at construction hands out numbers another instance is
/// also handing out. There is now one allocator, owned by the service, and this
/// borrows it.
/// </remarks>
public static class BackupRunner
{
    /// <summary>
    /// The clock a capture's completion is stamped with: the live one. It is
    /// a property rather than the constant so a suite can take a capture under
    /// a wrong clock through the real pipeline, which is the only way to show
    /// what retention makes of one (FR-GC-012). The service never sets it. A
    /// value set belongs to the flow that set it and to the work that flow
    /// starts afterwards, so a test sets it before starting its runtime and
    /// runs beside any other: a capture anywhere else is still stamped live.
    /// </summary>
    internal static Func<ulong> CaptureClock
    {
        get => CaptureClockInFlow.Value ?? LiveClock;
        set => CaptureClockInFlow.Value = value;
    }

    private static readonly AsyncLocal<Func<ulong>?> CaptureClockInFlow = new();

    private static readonly Func<ulong> LiveClock = static () => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Runs one set and journals every transition.</summary>
    /// <param name="runtime">The service's shared state.</param>
    /// <param name="set">The set to run.</param>
    /// <param name="jobId">The journal entry to transition.</param>
    /// <param name="now">The clock, passed in so the caller decides it.</param>
    /// <param name="userInitiated">
    /// Whether a person is waiting for it. Background runs read and ship
    /// through the configured byte-rate limits (NFR-PERF-013, ADR-0074); a
    /// person's never does.
    /// </param>
    /// <param name="full">Whether to ignore prior versions and re-capture everything.</param>
    /// <param name="pauseGate">
    /// The run's suspension point (ADR-0047 Amendment 1), when its scheduler preempts;
    /// the capture pipeline honours it between scan events.
    /// </param>
    /// <param name="settingsGeneration">
    /// The generation of the set's settings <paramref name="set"/> carries
    /// (ADR-0038 Amendment 2): a run resolves the set-changed notice only when
    /// it captured the generation still current.
    /// </param>
    /// <param name="walkInFull">
    /// Whether to walk every folder, told nothing of what changed, as a set's
    /// full walk does (ADR-0189 Amendment 6). Unlike <paramref name="full"/>
    /// it keeps the prior snapshot, so an unchanged file is reused.
    /// </param>
    /// <param name="cancellationToken">Cancels the backup.</param>
    /// <returns>What happened.</returns>
    public static async ValueTask<BackupOutcome> RunAsync(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        string jobId,
        DateTimeOffset now,
        bool userInitiated,
        bool full = false,
        IPauseGate? pauseGate = null,
        long settingsGeneration = 0,
        bool walkInFull = false,
        CancellationToken cancellationToken = default)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);

        var jobs = runtime.Jobs;
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        var progress = new BackupProgress(runtime.Progress, jobId);

        // A suspension must reach progress watchers, not only the journal
        // (ADR-0047 Amendment 2). The paused report re-emits the run's live
        // counts, so a watching card keeps its meter; on resume the state it
        // parked from is restored, and the next scan event refreshes it.
        if (pauseGate is PauseGate gate)
        {
            var resumeTo = JobState.Scanning;
            gate.AddCallbacks(
                onParked: _ =>
                {
                    // The reason reaches the journal rather than the meter:
                    // a progress report carries a state and its counts, and
                    // has nowhere to put a sentence.
                    resumeTo = progress.LastState;
                    progress.Enter(JobState.Paused);
                },
                onResumed: () => progress.Enter(resumeTo));
        }

        // Every root must be there, or the run refuses: capturing a snapshot
        // silently missing a whole labelled subtree would make everything
        // under it read "deleted" (ADR-0040). A vanished root may be an
        // unmounted drive — recoverable; the next pass retries (10 §3).
        var missing = set.Roots.Where(root => !Directory.Exists(root.Path)).Select(root => root.Path).ToList();
        if (missing.Count > 0)
        {
            var detail = MissingRoots(missing);
            jobs.Transition(jobId, JobState.FailedRecoverable, nowMs, detail, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.FailedRecoverable);
            return new BackupOutcome(set.Name, "failed", detail);
        }

        DestinationShipSink? sink = null;
        var runCommitted = false;
        var books = runtime.RunBooks(set.Id);
        var holdsBooks = false;
        try
        {
            jobs.Transition(jobId, JobState.Scanning, nowMs);
            progress.Enter(JobState.Scanning);

            if (runtime.Options.EnteredScanning is { } entered)
            {
                await entered(jobId, cancellationToken).ConfigureAwait(false);
            }

            // The set's archive, a ship sink over its metadata store, created
            // on its first backup; it is internal, so nobody runs `init` for
            // it (ADR-0034 §1, ADR-0046).
            var archive = await runtime.ArchiveForAsync(set, cancellationToken).ConfigureAwait(false);

            // The run resolves its destinations before a byte moves. With none
            // reachable a scheduled run is skipped over and a person's is
            // refused (ADR-0233 §3); neither reads the source.
            await books.WaitAsync(cancellationToken).ConfigureAwait(false);
            holdsBooks = true;
            sink = archive.ShipSink;
            await sink.BeginRunAsync(
                set,
                nowMs,
                userInitiated,
                archive.Repository.Credential.ReclaimPublicKey.ToArray(),
                archive.Repository.Credential.ClaimPublicKey.ToArray(),
                cancellationToken)
                .ConfigureAwait(false);

            // A full run empties both the parent list and the incremental
            // baseline, exactly as direct mode does — the flag was accepted
            // over the service and silently dropped before ADR-0038.
            var backupSetId = Convert.FromHexString(set.Id);
            var prior = full
                ? null
                : archive.Catalogue.EnumerateSnapshots()
                    .FirstOrDefault(row => row.BackupSetId.Span.SequenceEqual(backupSetId));

            // What the change journal says changed since the set's last
            // backup, and where it stands now, before this one walks
            // (ADR-0188).
            var journalPlaces = new JournalPlaceStore(runtime.Options.StateDirectory);
            var hints = ChangeHints.Plan(
                runtime.Options.ChangeJournal, journalPlaces.Read(set.Id), set, prior?.SnapshotId, now, full || walkInFull);

            var generation =
                archive.Repository.CurrentDataGeneration.Value >= archive.Repository.CurrentMetadataGeneration.Value
                    ? archive.Repository.CurrentDataGeneration
                    : archive.Repository.CurrentMetadataGeneration;

            // The device trust domain (ADR-0042, ADR-0046): the repository
            // domain's verify-on-reuse reads content, which a service holds
            // no key for, and the orchestrator refuses the combination by
            // name rather than degrading silently.
            var policy = CapturePolicy.Default;

            var orchestrator = new PublicationOrchestrator(
                policy,
                archive.Repository.RepositoryId,
                runtime.Writer,
                generation,
                archive.Repository.Keys,
                archive.Repository.Credential,
                archive.Store,
                archive.Sequence,
                archive.SpoolDirectory,
                archive.Repository.EffectiveFormatVersion,
                observer: null,
                archive.Catalogue,
                progress,
                runtime.LoggerFor<PublicationOrchestrator>());

            var snapshotId = RandomNumberGenerator.GetBytes(16);
            jobs.Transition(jobId, JobState.Publishing, nowMs);

            var local = new LocalFileSystemSource(runtime.LoggerFor<LocalFileSystemSource>());
            var published = await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    // A background capture reads its sources through the
                    // installation's read limit (NFR-PERF-013, ADR-0074); a
                    // person's run reads through none.
                    Source = PacedFileSystemSource.Over(
                        WrapSource(runtime, local),
                        userInitiated ? null : runtime.Pacing.PaceForSourceReads(runtime.Configuration)),
                    Roots = SetChangeScan.ScanRootsOf(set),
                    VolumeSnapshots = VolumeSnapshotsFor(runtime.Options, set, local),
                    IncludeRules = set.IncludeRules,
                    ExcludeRules = set.ExcludeRules,
                    SetName = set.Name,
                    Schedule = set.Schedule,
                    Retention = RecordedRetentionMapping.ToRecorded(set.Retention),
                    DeviceId = runtime.State.DeviceId,
                    BackupSetId = backupSetId,
                    SnapshotId = snapshotId,
                    ParentSnapshots = prior is null ? [] : [prior.SnapshotId],
                    PriorSnapshotId = prior?.SnapshotId,
                    ChangedFolders = hints.ChangedFolders,
                    LeaveOnlineOnly = set.LeaveOnlineOnly,
                    NowUnixMilliseconds = nowMs,
                    // The pass clock above keeps schedule derivation pure; the
                    // capture-completion stamp wants the time capture actually
                    // finished, which only a live clock can say.
                    Clock = CaptureClock,
                    // How far this clock stood from a peer's (NFR-TIME-002):
                    // the freshest reading the set's destinations hold, because
                    // this run's own exchange ends after its manifest is signed.
                    ObservedClockSkewMs = ClockObservation.ForCapture(
                        set.Destinations.Select(reference => runtime.DestinationSync.Find(set.Id, reference.Ref)?.Clock),
                        (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())?.SkewMilliseconds,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = generation.Value + 2,
                    ClientVersion = "fallbackplan-agent/0.1",
                    PauseGate = pauseGate,
                },
                cancellationToken).ConfigureAwait(false);

            // Kept for the next backup only once this one published. A place
            // not kept costs the next a full walk, and so does one an earlier
            // backup kept, since it names a backup that is no longer the last.
            try
            {
                journalPlaces.Keep(set.Id, ChangeHints.Kept(hints, snapshotId, nowMs, published.LeftOnlineOnly > 0));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.JournalPlacesNotKept(runtime.LoggerFor<JournalPlaceStore>(), new Domain.Diagnostics.LogLabel(set.Name), exception);
            }

            // What the set's status says of the online-only files this backup
            // did not fetch, and since when backups have been missing some
            // (ADR-0193). Not kept costs the status that word, nothing more.
            try
            {
                new NotFetchedStore(runtime.Options.StateDirectory).Keep(
                    set.Id, published.NotFetched, nowMs, snapshotId, published.Behind);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.NotFetchedNotKept(runtime.LoggerFor<NotFetchedStore>(), new Domain.Diagnostics.LogLabel(set.Name), exception);
            }

            // Why the set's status says this backup read live (ADR-0072
            // Amendment 7), or that it gave no reason. Not kept, the status
            // may give an earlier backup's until the next; nothing else reads it.
            try
            {
                new ReadLiveStore(runtime.Options.StateDirectory).Keep(set.Id, published.ReadLiveBecause);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.ReadLiveNotKept(runtime.LoggerFor<ReadLiveStore>(), new Domain.Diagnostics.LogLabel(set.Name), exception);
            }

            // The pass's clock, not the wall clock. This transition writes the
            // anchor the scheduler reads back as "last completed", so reading it
            // from UtcNow while due-ness is judged against the caller's `now`
            // compares two different clocks — and the answer is only right while
            // they happen to agree. A caller that injects a clock got a job
            // stamped in its own future and its next run never came due.
            // A snapshot that could not capture everything committed anyway,
            // and says so in the state rather than only in the detail. The
            // detail stays as the human half — the count — but it is no longer
            // the only thing distinguishing this run from a clean one.
            //
            // A run whose every failure kept the version backed up before is
            // behind, not partial (ADR-0193 Amendment 1): it holds a version of
            // every file it names, and the set's status says what it is behind
            // on.
            var partial = published.ErrorManifestObjectId is not null && !published.Behind;
            var outcome = partial ? JobState.CompletedWithFailures : JobState.Complete;

            // Always an explicit detail: Transition keeps the prior detail on
            // null, and a preempted run's prior detail says it resumed, which
            // must not survive onto the terminal record a person reads.
            var summary = Summary(
                published.FileCount, published.FilesReused, published.FoldersReused, published.LeftOnlineOnly,
                published.ReadLiveBecause);
            try
            {
                // Inside the run, so a direct-ship set's checkpoint reaches its
                // destinations through the same fan-out its deltas did; and
                // before the journal settles the run, because a settled row
                // lets the set's next run begin (ADR-0027 §1) while this one
                // still draws on the writer sequence.
                await CheckpointIndexAsync(runtime, set, jobId, archive, generation, cancellationToken)
                    .ConfigureAwait(false);
                await RetireIndexDeltasAsync(runtime, set, archive, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // The snapshot committed whatever the checkpoint did.
                jobs.Transition(
                    jobId,
                    outcome,
                    nowMs,
                    detail: partial
                        ? Partial(published.Failures.Count, published.ReadLiveBecause)
                        : published.Behind ? Behind(summary, published.NotFetched!.KeptInWords) : summary,
                    snapshotId: Convert.ToHexString(snapshotId).ToLowerInvariant(),
                    stats: StatsOf(progress.Latest));
                progress.Enter(outcome);
                runCommitted = true;

                // The set-changed notice's condition is "the last backup predates
                // the settings" (ADR-0038). This backup captured the settings it
                // was queued with, which clears it only when they are still the
                // current ones: a run queued before an edit leaves the edit's
                // notice standing for the run that follows it (Amendment 2).
                runtime.SetSettings.Captured(
                    set.Id, settingsGeneration, () => runtime.Notices.Resolve(SetChangeScan.NoticeKey(set.Id), nowMs));
            }

            return new BackupOutcome(set.Name, "ran", summary);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is a command, not a signal (ADR-0029 §4). Before
            // this, an interrupted job stayed `Publishing` for ever — and the
            // sequences it had allocated stayed pending, which is correct: the
            // next publication discharges them as void deltas, exactly as it
            // would after a crash.
            jobs.Transition(jobId, JobState.Cancelled, nowMs, Cancelled, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.Cancelled);
            return new BackupOutcome(set.Name, "cancelled", Cancelled);
        }
        catch (NoDestinationReachableException exception) when (!userInitiated)
        {
            // A scheduled run with nowhere to write is skipped over, not
            // failed (ADR-0233 §3). It stands as the set's schedule anchor,
            // so the set's next scheduled time tries again, not the next pass.
            var detail = Skipped(exception.Tried);
            jobs.Transition(jobId, JobState.Skipped, nowMs, detail, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.Skipped);
            return new BackupOutcome(set.Name, "skipped", detail);
        }
        catch (ArgumentException exception)
        {
            // Invalid rules or configuration: a human must fix it (10 §3).
            jobs.Transition(jobId, JobState.FailedPermanent, nowMs, exception.Message, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.FailedPermanent);
            return new BackupOutcome(set.Name, "failed", exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            jobs.Transition(jobId, JobState.FailedRecoverable, nowMs, exception.Message, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.FailedRecoverable);
            return new BackupOutcome(set.Name, "failed", exception.Message);
        }
        catch (Exception exception) when (exception is RepositoryOpenException
            or Repository.Crypto.KeyUnwrapFailedException or NewerFormatException)
        {
            // The set's archive refused to open — damage, or a passphrase
            // that no longer matches — or opened at a format a newer build
            // wrote. Retrying cannot fix any of them; a human can (10 §3).
            jobs.Transition(jobId, JobState.FailedPermanent, nowMs, exception.Message, stats: StatsOf(progress.Latest));
            progress.Enter(JobState.FailedPermanent);
            return new BackupOutcome(set.Name, "failed", exception.Message);
        }
        finally
        {
            // The run's books close however the run ended (ADR-0046 §3): a
            // failed or cancelled run still owes the ledger its drops and
            // skips — without them no back-off arms and the healing catch-up
            // never schedules — and the run's read scope is released so a
            // destination plugged back in answers without a restart.
            // Successes are recorded only when the snapshot committed.
            try
            {
                if (runtime.Options.ClosingRun is { } closing)
                {
                    await closing(jobId).ConfigureAwait(false);
                }

                if (sink is not null)
                {
                    await sink.CompleteRunAsync(nowMs, runCommitted).ConfigureAwait(false);
                }
            }
            finally
            {
                if (holdsBooks)
                {
                    books.Release();
                }
            }
        }
    }

    /// <summary>
    /// Carries a format-5 archive's uncovered index deltas into checkpoints
    /// once enough have gathered (07 §5, ADR-0097), so a load reads one object
    /// where it read many.
    /// </summary>
    /// <remarks>
    /// Best effort, after the snapshot committed: a checkpoint changes how
    /// many objects a load reads and nothing it reaches, so one that fails is
    /// logged and the run still ran. The number it drew stays outstanding and
    /// the next publication voids it, as any failed publication's is. Below
    /// format 5 nothing is published, because a reader that predates key 10
    /// would report the checkpoint as damage.
    /// </remarks>
    private static async ValueTask CheckpointIndexAsync(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        string jobId,
        ArchiveHandle archive,
        Domain.KeyGeneration generation,
        CancellationToken cancellationToken)
    {
        if (!Domain.FormatVersions.HasDeltaCheckpoints(archive.Repository.EffectiveFormatVersion))
        {
            return;
        }

        var log = runtime.LoggerFor<Repository.Index.IndexCheckpointer>();
        try
        {
            if (runtime.Options.EnteredCheckpointing is { } entered)
            {
                await entered(jobId, cancellationToken).ConfigureAwait(false);
            }

            using var checkpointer = new Repository.Index.IndexCheckpointer(
                archive.Store, archive.Repository.RepositoryId, runtime.Writer, archive.Repository.Credential,
                archive.Sequence, log)
            {
                Coverage = archive.CheckpointCoverage,
            };
            await checkpointer.CheckpointAsync(
                generation.Value,
                runtime.Options.CheckpointThresholdOverride ?? Repository.Index.IndexCheckpointer.DefaultThreshold,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or Repository.Index.IndexFormatException or OperationCanceledException)
        {
            Log.CheckpointDeferred(log, new Domain.Diagnostics.LogLabel(set.Name), exception);
        }
    }

    /// <summary>
    /// Retires from the set's own plane the index deltas its settled
    /// checkpoints carry (07 §7, FR-MAN-017), so a load and a sync stop paying
    /// for each delta twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only while nothing else holds the set. A sync copying the plane, a
    /// sweep reading it and retention trimming it each take the set gate,
    /// and a delta deleted under a copy would make the copy prove what it no
    /// longer reads. The run never waits for the gate: it is not a backup's
    /// to take, and the retirement left undone is the next run's.
    /// </para>
    /// <para>
    /// Against the plane itself, never through the ship sink: each
    /// destination decides what it may let go, from what it holds (07 §7).
    /// Best effort, like the checkpoint before it: nothing a retirement fails
    /// to delete is lost, only stored twice for a run longer.
    /// </para>
    /// </remarks>
    private static async ValueTask RetireIndexDeltasAsync(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        ArchiveHandle archive,
        CancellationToken cancellationToken)
    {
        if (!Domain.FormatVersions.HasDeltaCheckpoints(archive.Repository.EffectiveFormatVersion))
        {
            return;
        }

        var log = runtime.LoggerFor<Repository.Index.DeltaRetirer>();
        var gate = runtime.SetGate(set.Id);
        if (!gate.Wait(0, CancellationToken.None))
        {
            Log.RetirementSkippedBusy(log, new Domain.Diagnostics.LogLabel(set.Name));
            return;
        }

        try
        {
            using var retirer = new Repository.Index.DeltaRetirer(
                archive.Plane, archive.Repository.RepositoryId, archive.Repository.Credential, log)
            {
                Coverage = archive.CheckpointCoverage,
            };
            var retirement = await retirer.RetireAsync(admit: null, cancellationToken).ConfigureAwait(false);

            // A direct-ship run has written its own journal record to each
            // destination it reached, so the checkpoint just settled here is
            // settled there too. The sync after it skips, because the run left
            // the pair level, so the run retires there itself. Each destination
            // judges from what it holds alone, so none waits on another, and a
            // retirement deferred at one leaves the others to finish theirs.
            if (retirement.Retired.Count > 0)
            {
                await Task.WhenAll(archive.ShipSink.DirectDestinationsThisRun.Select(destination =>
                        FanOut.RetireAtReplicaAsync(
                            runtime, set, destination.Name, archive, destination.Store, cancellationToken).AsTask()))
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or Repository.Index.IndexFormatException or OperationCanceledException)
        {
            Log.RetirementDeferred(log, new Domain.Diagnostics.LogLabel(set.Name), exception);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Adapts the engine's progress reports to one job, carrying the terminal
    /// states the engine does not know about.
    /// </summary>
    private sealed class BackupProgress(ProgressHub hub, string jobId) : IJobProgressReporter
    {
        private JobProgress _latest = new(jobId, JobState.Pending, 0, 0, 0, 0, 0, 0);

        public JobProgress Latest => _latest;

        public JobState LastState => _latest.State;

        public void Report(JobProgress progress)
        {
            _latest = progress with { JobId = jobId };
            hub.Report(_latest);
        }

        public void Enter(JobState state) => Report(_latest with { State = state });
    }

    /// <summary>
    /// What takes the volume snapshots a backup of <paramref name="set"/> reads
    /// its roots through (ADR-0072 Amendment 6): the snapshot helper, asked
    /// through the agent's client over the local probe, where the set asks to
    /// capture through a volume snapshot, and nothing where it does not.
    /// </summary>
    /// <param name="options">The service's options, which name the helper's address only in a test.</param>
    /// <param name="set">The set the backup is of.</param>
    /// <param name="probe">The local source, whose probe names the volume each root is on.</param>
    /// <returns>The provider.</returns>
    internal static IVolumeSnapshotProvider VolumeSnapshotsFor(
        ServiceOptions options, BackupSetConfiguration set, LocalFileSystemSource probe) =>
        set.CaptureThroughVolumeSnapshot
            ? new SnapshotHelperCapture(probe.DescribeVolume, new SnapshotHelperClient(options.SnapshotHelperAddressOverride))
            : LiveCapture.Instance;

    /// <summary>
    /// The source a backup reads through: the device's, as a test harness
    /// wraps it where it does (ADR-0193). The count of what the next backup
    /// will take reads through it too (ADR-0192 Amendment 2).
    /// </summary>
    internal static IFileSystemSource WrapSource(ServiceRuntime runtime, IFileSystemSource source) =>
        runtime.Options.WrapSource is { } wrap ? wrap(source) : source;

    /// <summary>Why a run ended without its snapshot when it was asked to stop.</summary>
    internal static string Cancelled => Strings.BackupRunner_Cancelled;

    /// <summary>Why a run refused to start: each of its set's roots that is not there.</summary>
    internal static string MissingRoots(IReadOnlyList<string> missing) =>
        missing.Count == 1
            ? Strings.FormatBackupRunner_RootMissing(missing[0])
            : Strings.FormatBackupRunner_RootsMissing(string.Join("', '", missing));

    /// <summary>
    /// What a run captured: one of four sentences, by whether folders went
    /// unwalked and whether online-only files were left to their provider,
    /// and then each reason it read live.
    /// </summary>
    internal static string Summary(
        int files, int unchanged, int foldersNotWalked, int leftOnlineOnly, IReadOnlyList<string> readLiveBecause) =>
        ReadLive(
            (foldersNotWalked > 0, leftOnlineOnly > 0) switch
            {
                (false, false) => Strings.FormatBackupRunner_Summary(files, unchanged),
                (true, false) => Strings.FormatBackupRunner_SummaryFoldersNotWalked(files, unchanged, foldersNotWalked),
                (false, true) => Strings.FormatBackupRunner_SummaryOnlineOnlyLeft(files, unchanged, leftOnlineOnly),
                (true, true) => Strings.FormatBackupRunner_SummaryFoldersNotWalkedOnlineOnlyLeft(
                    files, unchanged, foldersNotWalked, leftOnlineOnly),
            },
            readLiveBecause);

    /// <summary>What a run that could not capture everything says: how many failed, and each reason it read live.</summary>
    internal static string Partial(int failures, IReadOnlyList<string> readLiveBecause) =>
        ReadLive(Strings.FormatBackupRunner_Partial(failures), readLiveBecause);

    /// <summary>What the detail of a backup behind says of it (ADR-0193 Amendments 1 and 3).</summary>
    internal static string Behind(string summary, string kept) => Strings.FormatBackupRunner_Behind(summary, kept);

    /// <summary>
    /// What a scheduled run skipped for want of a reachable destination says
    /// (ADR-0233 §3), with what each destination tried answered.
    /// </summary>
    internal static string Skipped(IReadOnlyList<string> tried) =>
        tried.Count > 0
            ? Strings.FormatBackupRunner_SkippedTried(string.Join("; ", tried))
            : Strings.BackupRunner_Skipped;

    private static string ReadLive(string said, IReadOnlyList<string> readLiveBecause) =>
        readLiveBecause.Aggregate(said, (words, reason) => Strings.FormatBackupRunner_ReadLive(words, reason));

    /// <summary>
    /// The terminal numbers for the journal row (ADR-0050): the run's last
    /// progress report, which the hub is about to forget. Recorded at every
    /// terminal transition — for a failed or cancelled run no snapshot
    /// exists, so this is the only record of how far it got.
    /// </summary>
    private static JobRunStats StatsOf(JobProgress latest) => new()
    {
        FilesSeen = latest.FilesSeen,
        FilesDone = latest.FilesDone,
        FilesReused = latest.FilesReused,
        FilesFailed = latest.FilesFailed,
        BytesSeen = latest.BytesSeen,
        BytesStored = latest.BytesStored,
        TotalFiles = latest.TotalFiles,
        TotalBytes = latest.TotalBytes,
        BytesBackedUp = latest.BytesBackedUp,
        FilesBackedUp = latest.FilesBackedUp,
    };
}
