using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Jobs;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FallbackPlan.Agent;

/// <summary>One set's outcome within a pass.</summary>
/// <param name="SetName">The set.</param>
/// <param name="Outcome">One of <c>ran</c>, <c>not-due</c>, <c>manual-only</c>, <c>failed</c>, <c>cancelled</c>.</param>
/// <param name="Detail">
/// What to tell the operator. A run the set's full walk started begins with
/// <see cref="Scheduler.FullWalkFellDue"/> (ADR-0189 Amendment 6).
/// </param>
public sealed record AgentSetOutcome(string SetName, string Outcome, string? Detail);

/// <summary>What one scheduler pass did.</summary>
/// <param name="Sets">One entry per configured set.</param>
public sealed record AgentPassResult(IReadOnlyList<AgentSetOutcome> Sets)
{
    /// <summary>
    /// The pass's transfer work — fan-out and sweeps — still running when the
    /// pass answered (ADR-0029 Amendment 4). The pass no longer waits for
    /// the transfer lane: a multi-hour copy used to mean no pass ran at all,
    /// so due-ness was never evaluated and every set's scheduled
    /// incrementals silently stopped. <c>--once</c> and the tests await
    /// this before tearing the runtime down; the service deliberately does
    /// not, and the stable per-pair job identities are what keep un-awaited
    /// passes from piling work up. Never faults — the phases guard their own
    /// exceptions, exactly as they did when the pass awaited them inline.
    /// </summary>
    public Task Transfers { get; init; } = Task.CompletedTask;

    /// <summary>
    /// The pass's restore drills (ADR-0054), still running when the pass
    /// answered. Separate from <see cref="Transfers"/> and strictly after it:
    /// a drill reads a replica, and reading one mid-convergence would report
    /// damage that never existed — the same rule the deep sweep follows.
    /// Never faults.
    /// </summary>
    public Task Drills { get; init; } = Task.CompletedTask;

    /// <summary>Sets that ran a backup this pass.</summary>
    public int Ran => Sets.Count(set => set.Outcome == "ran");

    /// <summary>
    /// Sets that ran no backup this pass and failed none: not due, unscheduled,
    /// or skipped over for want of a reachable destination (ADR-0233 §3).
    /// </summary>
    public int Skipped => Sets.Count(set => set.Outcome is "not-due" or "manual-only" or "skipped");

    /// <summary>Sets that failed this pass.</summary>
    public int Failed => Sets.Count(set => set.Outcome == "failed");
}

/// <summary>
/// Decides which sets are due and queues them (ADR-0027 §1).
/// </summary>
/// <remarks>
/// The pass asks "is a run due", never "how many were missed", which is what
/// makes missed-run coalescing structural rather than arithmetic: five
/// slept-through times cannot become five owed runs, because the answer is a
/// boolean about a single instant.
/// </remarks>
public static class Scheduler
{
    /// <summary>Evaluates every configured set and queues the due ones.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="now">The clock, passed in so the derivation stays pure.</param>
    /// <param name="cancellationToken">Cancels the wait for queued work.</param>
    /// <param name="userInitiated">
    /// Whether a person asked for this pass. A scheduled tick is the service's
    /// and observes the background window (NFR-PERF-013, ADR-0069); a person
    /// who typed <c>run --once</c> is not background activity, and gating them
    /// would be the same mistake as making a restore wait for a backup
    /// (ADR-0029 §4).
    /// </param>
    /// <returns>What happened to each set.</returns>
    public static async ValueTask<AgentPassResult> RunPassAsync(
        ServiceRuntime runtime,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        bool userInitiated = false)
    {
        ThrowHelper.ThrowIfNull(runtime);

        var outcomes = new List<AgentSetOutcome>();
        var running = new List<Task<BackupOutcome>>();

        // The category names where the records come from, and this pass is a
        // static class — which the generic overload cannot express, and which
        // is why the analyzer's suggestion does not apply here.
#pragma warning disable CA2263
        var pass = runtime.LoggerFor(typeof(Scheduler));
#pragma warning restore CA2263

        // Read once per pass through the logged path, so "what was in force
        // when this ran" is answerable afterwards — and so the loop below
        // works from one snapshot rather than re-reading per set.
        var configuration = StagingConversion.Convert(
            runtime.ConfigurationPath, runtime.LoadConfiguration(), runtime.LoggerFor<ServiceRuntime>());

        // Ahead of the window: a signature's expiry is read from the token
        // the service holds, and asks nothing of the machine or the link.
        SignatureLapseWatch.Observe(runtime, configuration.Destinations, now);

        // A notice that a staging set could ship straight to its stores
        // (ADR-0196 Amendment 4) does not outlive the upgrade: no set stages
        // (ADR-0233 §1).
        StagingCouldShipWatch.Observe(runtime, now);

        // The window is read from the configuration this pass loaded, not
        // pinned at service start like the pool width: a limit whose whole
        // point is that it changes during the day would be useless fixed at
        // boot. Absent means any hour, which is what every file written
        // before schema 6 says by not mentioning it.
        var configured = configuration.EffectiveBackgroundWindow;

        // Two questions, deliberately not one. "Is the window shut" is the
        // machine's state and belongs to the pool's hold; "is THIS pass
        // gated" is who asked, and a person's pass never is. Folding them
        // would have `agent run --once` at two in the morning release every
        // capture the window had parked — the manual pass rightly not being
        // gated, and wrongly speaking for the machine.
        var windowShut = configured is not null && !configured.IsOpen(now);
        var window = userInitiated ? null : configured;
        var shut = window is not null && !window.IsOpen(now);
        if (shut && pass.IsEnabled(LogLevel.Information))
        {
            // Formatted into a local inside the guard: CA1873 does not read
            // IsEnabled, and it is right that an argument expression is
            // evaluated whether or not anybody is listening.
            var opens = window!.NextOpen(now).ToString("u", CultureInfo.InvariantCulture);
            Log.BackgroundWindowShut(pass, new LogLabel(window.Text), new LogLabel(opens));
        }

        if (windowShut)
        {
            // A capture already under way when the window shuts parks at its
            // next file boundary and stays parked (ADR-0069). The suspension,
            // the escalation, the expiry and the re-run path are all
            // ADR-0047's, unchanged: what the window adds is the ask and the
            // standing hold that keeps a freed worker from undoing it. The
            // reason travels with the ask, because the journal row it writes
            // is what answers "why did my backup stop at ten".
            var held = await runtime.Queue
                .HoldBackgroundAsync(
                    HeldOutsideWindow(configured!.Text), cancellationToken)
                .ConfigureAwait(false);
            if (held > 0 && pass.IsEnabled(LogLevel.Information))
            {
                Log.BackgroundWindowParked(pass, new LogLabel(configured.Text), held);
            }
        }
        else
        {
            runtime.Queue.ReleaseBackground();
        }

        foreach (var set in configuration.BackupSets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(set.Schedule))
            {
                outcomes.Add(new AgentSetOutcome(set.Name, "manual-only", null));
                continue;
            }

            if (!Schedule.TryParse(set.Schedule, out var schedule, out var defect))
            {
                // A misconfigured schedule needs a human — permanent, never
                // silently retried (10 §3).
                var broken = runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());
                runtime.Jobs.Transition(
                    broken.Id, JobState.FailedPermanent, (ulong)now.ToUnixTimeMilliseconds(), defect);
                outcomes.Add(new AgentSetOutcome(set.Name, "failed", defect));
                continue;
            }

            // One run per set at a time (ADR-0027 §1). This was structural
            // while the pass was serial — it never looked again before its
            // own captures finished. A pass that ticks during long captures
            // (ADR-0029 Amendment 4) needs the rule stated, or every tick
            // would queue another run behind a slow one. Enqueue enforces
            // the same rule for every caller; checking here first keeps the
            // per-set outcome row and skips the call.
            if (LiveBackupOf(runtime, set.Id) is { } live)
            {
                outcomes.Add(new AgentSetOutcome(set.Name, "already-running", StillQueuedOrRunning(live.Id)));
                continue;
            }

            // Asked after due-ness would have been evaluated but before the
            // work is queued, so the row says "due, and held" rather than
            // silently reading as not due — "why did nothing run" is the
            // question a window creates, and this is where it is answered.
            if (shut)
            {
                outcomes.Add(new AgentSetOutcome(
                    set.Name,
                    "outside-window",
                    WindowShut(window!.Text, window.NextOpen(now))));
                continue;
            }

            var anchor = runtime.Jobs.ScheduleAnchor(set.Id);

            if (!schedule!.IsDue(anchor, now))
            {
                // The set's full walk starts a backup of its own once it falls
                // due (ADR-0189 Amendment 6). Asked here, so every rule above
                // holds it as it holds the set's scheduled backup: one run at a
                // time, the background window, and the pass's own initiation,
                // which decides whether a run with nowhere to write is skipped.
                if (FullWalkStartsBackup(runtime, set, now))
                {
                    if (pass.IsEnabled(LogLevel.Information))
                    {
                        Log.FullWalkStartsBackup(pass, new LogLabel(set.Name));
                    }

                    running.Add(RunFullWalkAsync(runtime, set, now, userInitiated));
                    continue;
                }

                var next = schedule.NextRun(anchor, now);
                if (pass.IsEnabled(LogLevel.Debug))
                {
                    var nextRun = next.ToString("u", CultureInfo.InvariantCulture);
                    Log.SetNotDue(pass, new LogLabel(set.Name), new LogLabel(nextRun));
                }

                outcomes.Add(new AgentSetOutcome(set.Name, "not-due", $"next: {next:u}"));
                continue;
            }

            // The answer to "why did this not run" and "why did this run now",
            // which is asked hours after anybody could have watched it happen.
            // Formatted into locals inside the guard: CA1873 does not read
            // IsEnabled, and it is right that an argument expression is
            // evaluated whether or not anybody is listening.
            if (pass.IsEnabled(LogLevel.Debug))
            {
                var lastCompleted = anchor?.ToString("u", CultureInfo.InvariantCulture) ?? "never";
                var nextRun = schedule.NextRun(anchor, now).ToString("u", CultureInfo.InvariantCulture);
                Log.SetDue(pass, new LogLabel(set.Name), new LogLabel(lastCompleted), new LogLabel(nextRun));
            }

            // The pass's own initiation, carried down rather than hard-coded
            // false. `agent run --once` is a person at a terminal, and the
            // work it starts is theirs: ADR-0029 §4's rule that a
            // user-initiated operation outranks a scheduled one is about the
            // work, not about the tick that queued it. C1 made the window
            // honour that at the gate; hard-coding it here left the pool
            // still treating a person's pass as background, so under a shut
            // window the hold below would refuse to start the very work the
            // person's pass had just been let through to queue.
            running.Add(Enqueue(runtime, set, now, userInitiated));
        }

        foreach (var outcome in await Task.WhenAll(running).ConfigureAwait(false))
        {
            outcomes.Add(new AgentSetOutcome(outcome.SetName, outcome.Outcome, outcome.Detail));
        }

        // Phases 2 and 3 run WITHOUT holding the pass hostage (ADR-0029
        // Amendment 4): the returned task is handed to the caller instead of
        // awaited here, so a multi-hour transfer no longer stops due-ness
        // being evaluated — which used to silently swallow every set's
        // scheduled cadence for the copy's whole duration. --once awaits it;
        // the service does not, and the stable per-pair job identities keep
        // un-awaited passes from piling work up (the duplicate enqueue is
        // refused, and the NEXT pass re-evaluates the pair).
        // Fan-out, the deep sweep and the drills are background activity by
        // the same definition the captures are — the scheduler starts them
        // with nobody waiting — so a shut window holds all four rather than
        // only the one an operator would notice.
        // Nor once the service has begun to stop: a pass its stop answered
        // starts nothing beside the queue, which the stop has already waited
        // past (ADR-0029 Amendment 7).
        if (shut || runtime.Stopping.IsCancellationRequested)
        {
            return new AgentPassResult(outcomes);
        }

        // Both phases run until the pass's token or the service's stop, and
        // the service waits for the drill phase before it lets go of what the
        // phases read (ADR-0049 Amendment 2). The drill phase awaits the
        // transfer phases first, so it ends after them, and the token they
        // share is let go once it has.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runtime.Stopping);
        var transfers = RunTransferPhasesAsync(runtime, now, userInitiated, stop.Token);
        return new AgentPassResult(outcomes)
        {
            Transfers = transfers,
            Drills = runtime.Track(
                ReleasingAsync(RunDrillPhaseAsync(runtime, transfers, now, userInitiated, stop.Token), stop)),
        };
    }

    /// <summary>
    /// Whether the set's full walk starts a backup of its own this pass
    /// (ADR-0189 Amendment 6), counted from the last full walk the set's last
    /// backup kept. A set that kept none, never backed up or asking no
    /// journal, starts none: its next backup walks in full anyway.
    /// </summary>
    private static bool FullWalkStartsBackup(ServiceRuntime runtime, BackupSetConfiguration set, DateTimeOffset now) =>
        new JournalPlaceStore(runtime.Options.StateDirectory).Read(set.Id) is { } kept
        && ChangeHints.FullWalkStartsBackup(
            set.FullWalk,
            kept.LastFullWalk,
            runtime.Jobs.Jobs.LastOrDefault(job => job.BackupSetId == set.Id)?.StartedAt,
            now);

    /// <summary>
    /// Queues the backup a set's full walk starts: one that walks every
    /// folder and reads no unchanged file again. Its row says why it ran,
    /// since nothing in the set's schedule did.
    /// </summary>
    private static async Task<BackupOutcome> RunFullWalkAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DateTimeOffset now, bool userInitiated)
    {
        var outcome = await Enqueue(runtime, set, now, userInitiated, walkInFull: true).ConfigureAwait(false);
        return outcome with { Detail = outcome.Detail is { } detail ? FullWalkFellDueThen(detail) : FullWalkFellDue };
    }

    /// <summary>Awaits <paramref name="phase"/>, then lets go of the token it ran under.</summary>
    private static async Task ReleasingAsync(Task phase, CancellationTokenSource stop)
    {
        try
        {
            await phase.ConfigureAwait(false);
        }
        finally
        {
            stop.Dispose();
        }
    }

    /// <summary>
    /// Phase 2, fan-out (ADR-0034 §3): after the backups, so a fresh snapshot
    /// reaches its destinations promptly; and every pass, so a destination
    /// that was offline catches up under back-off with no operator action
    /// (FR-DEST-003) — the pass is the retry pump, there is no other timer.
    /// Then phase 3, the deep sweeps (FR-VER-002), strictly after
    /// the fan-out completes: a sweep that read a replica while convergence
    /// was putting and deleting in it would manufacture failures about damage
    /// that never existed. Never throws — one faulted destination must never
    /// take the scheduler loop, or an un-awaiting caller, down.
    /// </summary>
    private static async Task RunTransferPhasesAsync(
        ServiceRuntime runtime, DateTimeOffset now, bool userInitiated, CancellationToken cancellationToken)
    {
        var syncs = new List<Task>();
        foreach (var set in runtime.Configuration.BackupSets)
        {
            if (!await HoldsSnapshotAsync(runtime, set.Id, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            foreach (var reference in set.Destinations)
            {
                if (ShouldSync(runtime, set, reference.Ref, now)
                    && FanOut.Enqueue(runtime, set, reference.Ref, now, userInitiated) is { } sync)
                {
                    syncs.Add(sync);
                }
            }
        }

        // The wait honours shutdown: a stop signal mid-transfer must reach
        // the runtime's disposal — which is what cancels the jobs — rather
        // than sit behind an hours-long fan-out until the service manager
        // gives up and kills the process.
        try
        {
            await Task.WhenAll(syncs).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The syncs themselves resume on the next pass; each object
            // committed whole or not at all.
            return;
        }
        catch (Exception)
        {
            // A sync that faulted past its own handlers is the lane worker's
            // to log and the ledger's to carry; the next pass retries the
            // pair under back-off.
        }

        // A converted set's staging archive goes once the catch-up has
        // seeded every destination (ADR-0233 §2), ahead of the sweeps, which
        // would otherwise compare against it.
        await StagingRetirement.RetireDrainedAsync(runtime, now, cancellationToken).ConfigureAwait(false);

        // After the catch-up, so a destination this pass reached is not
        // warned of as away (ADR-0233 §4).
        OfflineWatch.Check(runtime, now);
        await WarningMail.SendAsync(runtime, now, cancellationToken).ConfigureAwait(false);

        var sweeps = new List<Task>();
        foreach (var set in runtime.Configuration.BackupSets)
        {
            if (!await HoldsSnapshotAsync(runtime, set.Id, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            foreach (var reference in set.Destinations)
            {
                if (ShouldSweep(runtime, set, reference.Ref, now)
                    && ReplicaSweepJob.Enqueue(runtime, set, reference.Ref, now, userInitiated) is { } sweep)
                {
                    sweeps.Add(sweep);
                }
            }
        }

        try
        {
            await Task.WhenAll(sweeps).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A cancelled segment simply does not advance its cursor; the next
            // pass re-reads from where the last completed one left off.
        }
        catch (Exception)
        {
            // As with fan-out: one destination's sweep faulting past its own
            // handlers must never take anything down with it.
        }
    }

    /// <summary>
    /// Phase 4, the restore drills (ADR-0054): after the transfers, because a
    /// drill reads a replica and convergence writes and deletes in one. Never
    /// throws — a check that takes the scheduler down is worse than the
    /// condition it went looking for.
    /// </summary>
    /// <remarks>
    /// One pair at a time, deliberately. A drill rebuilds a catalogue and
    /// writes real bytes to disk; running every configured pair's at once
    /// would turn the rarest job in the service into its heaviest moment.
    /// </remarks>
    private static async Task RunDrillPhaseAsync(
        ServiceRuntime runtime, Task transfers, DateTimeOffset now, bool userInitiated,
        CancellationToken cancellationToken)
    {
        try
        {
            await transfers.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The transfer phases guard their own failures; this await is for
            // ordering, not for outcome.
        }

        runtime.Options.DrillPhaseBegun?.Invoke(cancellationToken);

        foreach (var set in runtime.Configuration.BackupSets)
        {
            if (!await HoldsSnapshotAsync(runtime, set.Id, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            foreach (var reference in set.Destinations)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (!ShouldDrill(runtime, set, reference.Ref, now))
                {
                    continue;
                }

                try
                {
                    await RecoveryDrillJob.RunAsync(
                        runtime, set, reference.Ref, (ulong)now.ToUnixTimeMilliseconds(), userInitiated,
                        cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    // RunAsync records its own failures; anything past it is
                    // one destination's problem and never the pass's.
                }
            }
        }
    }

    /// <summary>
    /// Whether a set has anything for the transfer and drill phases to carry:
    /// a snapshot, not merely an archive (ADR-0054 Amendment 5).
    /// </summary>
    /// <remarks>
    /// A pass cancelled, or a service stopping, while it asks is answered no,
    /// so the phase winds down without a word, as it did when the question was
    /// whether a file existed.
    /// </remarks>
    private static async ValueTask<bool> HoldsSnapshotAsync(
        ServiceRuntime runtime, string setId, CancellationToken cancellationToken)
    {
        try
        {
            return await runtime.HasSnapshotAsync(setId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or ObjectDisposedException
            && (cancellationToken.IsCancellationRequested || runtime.IsStopping))
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a (set, destination) pair is due a restore drill.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A local path drills on a default cadence. A peer drills only on a
    /// cadence the source's operator wrote down for it: its replica is
    /// behind the wire, and a drill reads it over the retrieval session the
    /// peer granted and spends the peer's bandwidth — a standing cost this
    /// service must not put on somebody else's link by default
    /// ([ADR-0054](../../docs/adr/0054-scheduled-restore-drills.md)
    /// Amendment 3). Absent means never, and the bytes one drill may pull
    /// are capped in <see cref="RecoveryDrillJob"/>. An object store keeps
    /// the peer's rule for a reason of its own: every read is a request a
    /// provider may charge for, a cost the person who declared it chooses
    /// (ADR-0091, ADR-0093).
    /// </para>
    /// <para>
    /// A pair nothing has ever reached is not due one: there is nothing there
    /// to restore, and drilling would manufacture a failure about an absence
    /// that is correct.
    /// </para>
    /// </remarks>
    private static bool ShouldDrill(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, DateTimeOffset now)
    {
        if (runtime.Configuration.FindDestination(destinationName) is not { } destination)
        {
            return false;
        }

        switch (destination.Kind)
        {
            case DestinationKind.LocalPath:
                break;

            case DestinationKind.Peer or DestinationKind.S3 or DestinationKind.AzureBlob
                when destination.DrillIntervalDays is not null:
                break;

            default:
                return false;
        }

        var record = runtime.DestinationSync.Find(set.Id, destinationName);
        if (record?.LastSuccessAt is null)
        {
            return false;
        }

        if (record.DrilledAt is not { } drilled)
        {
            return true;
        }

        var interval = (ulong)(destination.DrillIntervalDays ?? RecoveryDrillJob.DefaultIntervalDays)
            * 24UL * 3_600_000UL;
        return (ulong)now.ToUnixTimeMilliseconds() >= drilled + RecoveryDrillJob.DrillWaitMs(record, interval);
    }

    /// <summary>
    /// The set's backup that is queued, running or parked in this service,
    /// if there is one: the one-run-per-set rule's test (ADR-0027 §1). A
    /// parked run counts, because it keeps its place in the queue and will
    /// publish what it built before it parked. An unsettled journal row a
    /// previous process left behind does not: only a job the live queue
    /// still knows is a run.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="setId">The set.</param>
    internal static JobRecord? LiveBackupOf(ServiceRuntime runtime, string setId)
    {
        var latest = runtime.Jobs.Jobs.LastOrDefault(job => job.BackupSetId == setId);
        return latest is not null && !JobStateStore.HasSettled(latest.State) && runtime.Queue.IsActive(latest.Id) ? latest : null;
    }

    /// <summary>
    /// Whether a (set, destination) pair is due another sweep segment: at
    /// once while a circuit is open, and an interval after the last circuit
    /// closed once it has (ADR-0035 Amendment 1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The interval used to be measured from the last segment, and a segment
    /// is sixty-four blobs, so a replica of ten thousand took three years to
    /// be read once and "every stored object has now been checked" was never
    /// said of an archive of any size. A segment stays bounded — it holds the
    /// one transfer worker while it reads — and the next one simply follows
    /// on the next pass, unless the last stopped short at a blob it could not
    /// read: that one waits the sync's back-off.
    /// </para>
    /// <para>
    /// A peer sweeps only on a cadence its source's operator states for it
    /// (ADR-0035 Amendment 2): re-reading all of a replica is a standing cost
    /// on somebody else's link, which this service does not incur by default
    /// — the drill's rule, for the drill's reason. Until one is stated, the
    /// range challenge and the read-back sample a peer instead. An object
    /// store keeps the same rule, because every read there is a request its
    /// provider may charge for (ADR-0091 Amendment 1, ADR-0093). A peer
    /// or a store the fan-out last found unreachable is not read for its
    /// sweep, because a request that fails holds the one transfer worker
    /// until it does.
    /// </para>
    /// <para>
    /// A circuit that has not begun waits the interval from the last segment,
    /// which is the one that closed the previous circuit — or the attempt
    /// that found a peer would not serve the reads, so a refusal is tried
    /// again an interval later rather than on every pass.
    /// </para>
    /// </remarks>
    private static bool ShouldSweep(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, DateTimeOffset now)
    {
        if (runtime.Configuration.FindDestination(destinationName) is not { } destination
            || ReplicaSweepJob.ScheduledIntervalDays(destination) is not { } intervalDays)
        {
            return false;
        }

        var record = runtime.DestinationSync.Find(set.Id, destinationName);
        if (record?.LastSuccessAt is null)
        {
            // Nothing has been copied there yet; there is nothing to re-read.
            return false;
        }

        if ((destination.Kind is DestinationKind.Peer || destination.Kind.IsObjectStore())
            && record.State == DestinationSyncState.Unavailable)
        {
            return false;
        }

        if (record.SweepStalls > 0 && record.SweepStalledAt is { } stalledAt)
        {
            // The last segment stopped at a blob it could not read, and the
            // next would begin with that blob: tried again under the sync's
            // back-off, rather than once a minute for as long as it will not
            // read.
            return (ulong)now.ToUnixTimeMilliseconds() >= stalledAt + BackoffMs(runtime, record.SweepStalls);
        }

        if (record.SweptAt is not { } swept || record.SweepCursor is not null)
        {
            // Never swept, or a circuit under way: the next segment is due now.
            return true;
        }

        var interval = (ulong)intervalDays * 24UL * 3_600_000UL;
        return (ulong)now.ToUnixTimeMilliseconds() >= swept + interval;
    }

    /// <summary>
    /// Whether a (set, destination) pair warrants an attempt this pass: yes
    /// when never tried, when the set's last backup is newer than the last success,
    /// and when a previous failure's back-off has elapsed. An in-sync pair
    /// with nothing new costs nothing; a stated incapacity is refreshed only
    /// once per new snapshot rather than retried.
    /// </summary>
    private static bool ShouldSync(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, DateTimeOffset now)
    {
        var record = runtime.DestinationSync.Find(set.Id, destinationName);
        if (record is null)
        {
            return true;
        }

        // A migrating set (ADR-0046) keeps syncing while its
        // staging archive remains: a run's ledger success says the run's own
        // objects shipped, not that the history only staging still holds has
        // reached anyone — and the catch-up copy through the sink is what
        // carries it out. Cheap once converged (an inventory diff), gone
        // once retire_staging deletes the archive. Failures still back off
        // through the ordinary arm below.
        if (record.State == DestinationSyncState.InSync
            && File.Exists(Path.Combine(
                runtime.ArchivePath(set.Id), Repository.RepositoryLifecycle.DescriptorKey.Value)))
        {
            return true;
        }

        var lastCompleted = runtime.Jobs.LastCompleted(set.Id)?.UpdatedAt ?? 0;
        var behind = record.LastSuccessAt is null || record.LastSuccessAt < lastCompleted;

        return record.State switch
        {
            // Verification rides the sync path, so a pair with nothing to copy
            // used to go unchallenged for ever — and a direct-ship set
            // (ADR-0046) has nothing to copy the moment it converges, because
            // its capture wrote straight to the destination. That made
            // FR-VER-002's "sample per interval" mean "sample whenever a copy
            // happened to be due", which for the default shape of a new
            // local-path set was never. The pass is cheap when there is
            // nothing to carry — an inventory diff — so being due a challenge
            // is reason enough to run it.
            // A backup larger than a pass's share of its proof is proven
            // over the passes after it (ADR-0199): a proof under way keeps the
            // pair due until it is carried to its end.
            DestinationSyncState.InSync => behind || ShouldChallenge(record, now) || record.ProvingSnapshot is not null,

            // A run held the pair out for missing history (ADR-0046 §3's
            // scope rule): the catch-up IS the heal, so it runs at once —
            // backing off here would delay the very copy the skip waits on.
            DestinationSyncState.Behind => true,
            DestinationSyncState.NotSupported => record.LastAttemptAt < lastCompleted,

            // Unavailable and failed retry under exponential back-off, capped
            // at an hour, anchored to the poll cadence — the gap closes itself
            // when the destination returns (FR-DEST-003), without hammering a
            // drive that is simply unplugged for the week.
            _ => (ulong)now.ToUnixTimeMilliseconds() >= record.LastAttemptAt + BackoffMs(runtime, record.ConsecutiveFailures),
        };
    }

    /// <summary>
    /// How long a destination's proof of possession stays good before the
    /// pair is due another (FR-VER-002).
    /// </summary>
    /// <remarks>
    /// Six hours rather than the deep sweep's days because the two ask
    /// different questions at very different prices: the sweep re-reads a
    /// whole replica, while a challenge samples a bounded handful of objects.
    /// Verification is reported as coverage AND age (FR-VER-003), and an age
    /// measured in weeks makes the second half of that pair meaningless.
    /// </remarks>
    private const ulong ChallengeIntervalMs = 6UL * 3_600_000UL;

    /// <summary>
    /// Whether a pair is due a possession challenge: a destination that has
    /// never been challenged is due now, and one that has is due again when
    /// its proof has aged past <see cref="ChallengeIntervalMs"/>.
    /// </summary>
    /// <remarks>
    /// A pair nothing has ever been copied to is not due one — there is
    /// nothing there to prove, and asking would manufacture a failure about
    /// an absence that is correct.
    /// </remarks>
    private static bool ShouldChallenge(DestinationSyncRecord record, DateTimeOffset now) =>
        record.LastSuccessAt is not null
        && (record.VerifiedAt is not { } verified
            || (ulong)now.ToUnixTimeMilliseconds() >= verified + ChallengeIntervalMs);

    internal static ulong BackoffMs(ServiceRuntime runtime, int consecutiveFailures) =>
        Math.Min((ulong)runtime.Options.PollSeconds * (1UL << Math.Min(consecutiveFailures, 6)), 3_600UL) * 1_000UL;

    /// <summary>
    /// What a pass's row for a set says where the set's full walk started the
    /// run and the run gave no words of its own (ADR-0189 Amendment 6).
    /// </summary>
    internal static string FullWalkFellDue => Strings.Scheduler_FullWalkFellDue;

    /// <summary>What a backup's journal row says when it was cancelled before a worker reached it.</summary>
    internal static string CancelledBeforeStart => Strings.Scheduler_CancelledBeforeStart;

    /// <summary>What a backup's journal row says while a run suspended for another runs on again.</summary>
    internal static string Resumed => Strings.Scheduler_Resumed;

    /// <summary>
    /// Why a backup the stopping queue never started, or one asked of a queue
    /// that had stopped, did not run (ADR-0029 Amendment 7).
    /// </summary>
    internal static string StoppedBeforeStart => Strings.Scheduler_StoppedBeforeStart;

    /// <summary>The reason a background job is held while the window is shut, naming the window as configured.</summary>
    /// <param name="window">The window as it was written.</param>
    internal static string HeldOutsideWindow(string window) => Strings.FormatScheduler_HeldOutsideWindow(window);

    /// <summary>Why a set's run is not begun again while one is queued or running.</summary>
    /// <param name="jobId">The job already queued or running.</param>
    internal static string StillQueuedOrRunning(string jobId) => Strings.FormatScheduler_StillQueuedOrRunning(jobId);

    /// <summary>
    /// Why a set that is due is held: the window is shut, and when it opens,
    /// as the invariant universal stamp in every culture.
    /// </summary>
    /// <param name="window">The window as it was written.</param>
    /// <param name="opens">When it next opens.</param>
    internal static string WindowShut(string window, DateTimeOffset opens) =>
        Strings.FormatScheduler_WindowShut(window, opens.ToString("u", CultureInfo.InvariantCulture));

    /// <summary>What a pass's row for a set says where the set's full walk started the run, ahead of the run's own words.</summary>
    /// <param name="detail">The run's own words.</param>
    internal static string FullWalkFellDueThen(string detail) => Strings.FormatScheduler_FullWalkFellDueThen(detail);

    /// <summary>
    /// Queues one set's backup and hands back a task that completes when it
    /// does — so a caller that must wait can, and the service, which must not,
    /// need not.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set to back up.</param>
    /// <param name="now">The clock.</param>
    /// <param name="userInitiated">Whether a person is waiting for it.</param>
    /// <param name="full">Whether to ignore prior versions and re-capture everything.</param>
    /// <param name="followIfRunning">
    /// Whether a run already under way for the set should be followed by
    /// another under the settings current when it settles, rather than stand
    /// in for this one: an edit's backup must capture the edit (FR-SVC-009).
    /// </param>
    /// <param name="walkInFull">
    /// Whether to walk every folder, told nothing of what changed, while
    /// still reusing an unchanged file (ADR-0189 Amendment 6).
    /// </param>
    /// <returns>The job's outcome, when it finishes.</returns>
    public static Task<BackupOutcome> Enqueue(
        ServiceRuntime runtime, BackupSetConfiguration set, DateTimeOffset now, bool userInitiated,
        bool full = false, bool followIfRunning = false, bool walkInFull = false)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);

        var completion = new TaskCompletionSource<BackupOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (runtime.BackupEnqueueGate)
        {
            // One run per set at a time (ADR-0027 §1), enforced at the one
            // door every trigger funnels through — the pass, the manual
            // command, the upsert's first backup. The pass's own pre-check
            // is a courtesy that avoids the call; this is the guarantee. It
            // matters because two runs of one set share a spool directory
            // and a writer sequence, whose invariants assume a single
            // session (ADR-0047 Amendment 3). The IsActive clause keeps an
            // unsettled journal row a previous process left behind from
            // blocking the set forever: only a job the live queue still
            // knows counts as running.
            if (LiveBackupOf(runtime, set.Id) is { } live)
            {
                // Asked here, inside the gate, so the run cannot settle between
                // the check and the request and leave nothing to answer it.
                if (followIfRunning)
                {
                    runtime.SetSettings.RequestFollowUp(set.Id, live.Id);
                }

                return Task.FromResult(new BackupOutcome(set.Name, "already-running", StillQueuedOrRunning(live.Id)));
            }

            var job = runtime.Jobs.Begin(set.Id, (ulong)now.ToUnixTimeMilliseconds());

            // The run captures the settings it was queued with, and so the
            // generation current now (ADR-0038 Amendment 2).
            var generation = runtime.SetSettings.CurrentOf(set.Id);

            // The run's suspension point (ADR-0047 Amendment 1): when a higher-priority
            // job needs the pool's last slot, the scheduler parks this run at a
            // file boundary and the journal says so — Paused on the way down,
            // back to Publishing on the way up. The stamps are wall-clock
            // because they record when the suspension actually happened, not
            // when the pass that queued the run began. The reason comes from
            // whoever asked (ADR-0069 gave the pool a second asker), because
            // this row is what a person reads the next morning to answer why
            // their backup stopped at ten.
            var gate = new PauseGate(
                onParked: reason => runtime.Jobs.Transition(
                    job.Id, JobState.Paused, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    reason),
                onResumed: () => runtime.Jobs.Transition(
                    job.Id, JobState.Publishing, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Resumed));

            var accepted = runtime.Queue.Enqueue(new QueuedJob(
                job.Id,
                JobLane.Writer,
                userInitiated,
                $"backup {set.Name}",
                async cancellationToken =>
                {
                    try
                    {
                        completion.SetResult(
                            await BackupRunner.RunAsync(
                                    runtime, set, job.Id, now, userInitiated, full, gate, generation,
                                    walkInFull, cancellationToken)
                                .ConfigureAwait(false));
                    }
                    catch (Exception exception)
                    {
                        completion.SetException(exception);
                        throw;
                    }
                },
                Priority: set.Priority ?? 0,
                PauseGate: gate,
                // Cancelled before a worker reached it (ADR-0029 Amendment 5):
                // the journal settles at the command rather than when the lane
                // drains, the stream hears it so a watching card does not sit
                // at Pending, and whoever awaits the outcome is answered
                // instead of waiting on a run that will never happen.
                OnCancelledBeforeStart: () =>
                {
                    runtime.Jobs.Transition(
                        job.Id, JobState.Cancelled, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        CancelledBeforeStart);
                    runtime.Progress.Report(new JobProgress(job.Id, JobState.Cancelled, 0, 0, 0, 0, 0, 0));
                    completion.SetResult(new BackupOutcome(set.Name, "cancelled", CancelledBeforeStart));
                    FollowUp(runtime, set.Id, job.Id);
                },
                OnSettled: () => FollowUp(runtime, set.Id, job.Id),
                // Never started because the service stopped (ADR-0029
                // Amendments 7 and 8). Whoever awaits the run is answered;
                // its row is the next start's to settle as one to retry, and
                // say so, since nobody cancelled it (ADR-0049 Decision 1). A
                // follow-up asked now would only be refused.
                OnStoppedBeforeStart: () =>
                    completion.SetResult(new BackupOutcome(set.Name, "cancelled", StoppedBeforeStart))));

            if (!accepted)
            {
                // The only refusal a fresh identity can draw is a queue that
                // has stopped (ADR-0029 Amendment 7). Answering it is not
                // optional: the completion is otherwise signalled by the job
                // running, and a refusal that orphaned it would hang whoever
                // awaits it for ever. The journal row is closed for the same
                // reason: a Pending row nothing runs is a stuck job in every
                // listing.
                runtime.Jobs.Transition(
                    job.Id, JobState.Cancelled, (ulong)now.ToUnixTimeMilliseconds(), StoppedBeforeStart);
                completion.SetResult(new BackupOutcome(set.Name, "cancelled", StoppedBeforeStart));
            }
        }

        return completion.Task;
    }

    /// <summary>
    /// Queues a backup a person asked for, the set's fan-out to follow a run
    /// that commits — the save of a new set, a material edit, and the run its
    /// follow-up owes.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set to back up.</param>
    /// <param name="now">The clock.</param>
    /// <param name="followIfRunning">See <see cref="Enqueue"/>.</param>
    /// <returns>The job's outcome, when it finishes.</returns>
    internal static Task<BackupOutcome> EnqueueAndFanOut(
        ServiceRuntime runtime, BackupSetConfiguration set, DateTimeOffset now, bool followIfRunning = false)
    {
        var run = Enqueue(runtime, set, now, userInitiated: true, followIfRunning: followIfRunning);
        _ = run.ContinueWith(
            completed =>
            {
                if (completed is { Status: TaskStatus.RanToCompletion, Result.Outcome: "ran" })
                {
                    FanOut.EnqueueAll(runtime, set, now, userInitiated: true);
                }
            },
            TaskScheduler.Default);
        return run;
    }

    /// <summary>
    /// Answers a follow-up the set's settled run owed: a run under the
    /// settings current now. Taken under the enqueue gate, so a request made
    /// while the run was still under way is never missed.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="setId">The set.</param>
    /// <param name="jobId">The run that has settled; a request made while another ran is not its to answer.</param>
    private static void FollowUp(ServiceRuntime runtime, string setId, string jobId)
    {
        lock (runtime.BackupEnqueueGate)
        {
            if (!runtime.SetSettings.TakeFollowUp(setId, jobId))
            {
                return;
            }
        }

        // A run some other trigger queued since the settling captured these
        // settings too, so one already under way answers the request.
        if (runtime.Configuration.BackupSets.FirstOrDefault(candidate => candidate.Id == setId) is { } current)
        {
            _ = EnqueueAndFanOut(runtime, current, DateTimeOffset.Now);
        }
    }

    /// <summary>The identity of the job most recently begun for a set, if any.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="backupSetId">The set's identity.</param>
    /// <returns>The job identity, or null.</returns>
    public static string? LatestJobFor(ServiceRuntime runtime, string backupSetId)
    {
        ThrowHelper.ThrowIfNull(runtime);
        return runtime.Jobs.Jobs.LastOrDefault(job => job.BackupSetId == backupSetId)?.Id;
    }
}
