using System.CommandLine;
using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The scheduled restore drill (FR-DRL-002, NFR-OPS-005): the service
/// periodically restores a sampled file from a destination's own replica,
/// records what happened, and lets the answer go stale visibly. A set with no
/// snapshot yet has nothing to copy or drill, and its destinations read as
/// awaiting its first backup rather than in sync (FR-DEST-004). What a row
/// shows of its last sync and its last drill says the language it was said in
/// (NFR-UX-002).
/// </summary>
/// <remarks>
/// <para>
/// A drill is not a verification and these tests keep the two apart. A
/// challenge proves a destination still holds authentic bytes; a drill proves
/// the road from those bytes back to a file — index, catalogue, manifest,
/// segment assembly, whole-file hash — is open. They fail independently, and
/// only the second is what the product's first principle claims.
/// </para>
/// <para>
/// The replica is opened the way a stranger would open it: its own store, its
/// own repository open, a throwaway catalogue rebuilt from its own index
/// plane. Reading through the set's own archive would prove that archive
/// works, not the replica.
/// </para>
/// <para>
/// A drill says nothing only when the service is stopping or the pass that
/// ran it was cancelled (ADR-0054 Amendments 1 and 4). Anything else that ends
/// one is a drill that did not complete, and the tests that inject such a
/// fault do it between the drill and the service it talks to, so the fault
/// is the only thing that differs from a clean drill.
/// </para>
/// <para>
/// What the in-process drill cannot prove is stated in ADR-0054 and belongs to
/// <c>eng/recovery-drill.sh</c>: the standalone tool's dependency closure,
/// and the machine actually being gone.
/// </para>
/// </remarks>
[TestClass]
public sealed class RecoveryDrillTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(5));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task Drill_AWriteOnlySet_ProvesTheRoadToTheSealedContentAndSaysSo()
    {
        // The only shape setup produces: the replica's content is sealed to a
        // key the service does not hold (ADR-0042 §7), so the drill can prove
        // the road back only as far as that — and must say so as a stated
        // limit, not claim a restore it did not perform, and not report the
        // passphrase's absence as damage (ADR-0054 Amendment 2).
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");
        _harness.WriteSourceFile("docs/second.txt", "a shorter one");

        await using var runtime = await StartAsync();

        var first = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        Assert.AreEqual(1, first.Ran);
        await first.Transfers.WaitAsync(Timeout);
        await first.Drills.WaitAsync(Timeout);

        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNotNull(record);
        Assert.IsNotNull(
            record.DrilledAt,
            $"a destination holding a converged set is due its first drill: error={record.DrillFailure}");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.IsNotNull(record.DrillLimit, "a drill that could not read the content must say what it could not prove");
        Assert.Contains("sealed", record.DrillLimit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("passphrase", record.DrillLimit, StringComparison.OrdinalIgnoreCase);
        Assert.IsTrue(record.DrillContentSealed, "the row says its limit is the sealed content, whatever the limit's words");
        Assert.IsGreaterThan(0, record.DrillFiles, "a drill that reached no file has proved nothing");
        Assert.AreEqual(0L, record.DrillBytes, "nothing was written, so nothing is counted as restored");

        // A limit is not a failure: the loudest notice this product raises
        // is for a recovery that would not work, not for a key it was never
        // meant to hold.
        Assert.IsEmpty(
            runtime.Notices.Notices.Where(notice => notice.Key.StartsWith("drill-failed:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Drill_AWriteOnlySet_TheCommandLinesStatusSaysHowFarItProved_AndGivesTheLimitsWords()
    {
        // A pass with a limit must not read as a plain pass on any surface
        // (ADR-0054 Amendment 2); the command line's token said only
        // drill:ok until Amendment 10.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNotNull(record?.DrillLimit, "the premise: the drill passed with the write-only set's limit");

        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), _harness.StateDirectory);
        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains(" (as far as the sealed content", result.All, StringComparison.Ordinal);
        Assert.Contains($"     drill limit: {record!.DrillLimit}", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Drill_AWriteOnlySetWhosePlanFindsObjectsMissing_Fails_NamingNoFile()
    {
        // A restore stops at the first segment it cannot open, so on a
        // write-only set every restore stops at sealed content, and a later
        // segment gone from the replica is found by the plan alone (ADR-0054
        // Amendment 2). The plan names what is missing by path, and a drill's
        // words go where anyone signed in reads them (ADR-0105).
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();
        await PassAsync(runtime, DateTimeOffset.Now);

        var outcome = await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is PlanRestoreCommand,
            () => ValueTask.FromResult<ServiceResult>(new RestorePlanResult(1, 0, ["docs/content.txt"])), once: false);

        Assert.IsNotNull(outcome.Failure, "a missing object is damage, whatever stopped the restore first");
        Assert.Contains("missing", outcome.Failure, StringComparison.Ordinal);
        Assert.DoesNotContain("content.txt", outcome.Failure, StringComparison.Ordinal);
        Assert.AreEqual("docs/content.txt", outcome.FailedPath, "the path is kept for whoever unlocks the set");
    }

    [TestMethod]
    public async Task Drill_ThatFailed_TheCommandLinesStatusGivesItsWordsUnderTheRow()
    {
        // The token says only drill:FAILED; why is what a person acts on, and
        // the drill's words name no file (ADR-0054 Amendment 11).
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();
        await PassAsync(runtime, DateTimeOffset.Now);
        var outcome = await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is PlanRestoreCommand,
            () => ValueTask.FromResult<ServiceResult>(new RestorePlanResult(1, 0, ["docs/content.txt"])), once: false);
        Assert.IsNotNull(outcome.Failure, "the premise: the drill failed");

        await using var listener = LocalServiceListener.Start(
            new ServiceCommandHandler(runtime, RemoteBindingState.Off), _harness.StateDirectory);
        var result = await HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            "status", "--state", _harness.StateDirectory);

        Assert.AreEqual(0, result.ExitCode, result.All);
        Assert.Contains(" drill:FAILED@", result.All, StringComparison.Ordinal);
        Assert.Contains($"     drill failed: {outcome.Failure}", result.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Drill_NothingRestoredFromTheReplica_IsRecordedAsAFailure()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();

        var first = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await first.Transfers.WaitAsync(Timeout);
        await first.Drills.WaitAsync(Timeout);
        Assert.IsNull(
            runtime.DestinationSync.Find(_harness.DocsSetId, "vault")?.DrillFailure,
            "the clean drill must pass, or the damaged one below proves nothing");

        // Length-preserving rot in the content plane of the only copy there
        // is. Every segment's tag refuses, so the restore refuses, and a
        // drill that cannot bring a file back has to say so rather than
        // leaving the last good stamp standing as if it still applied.
        TamperEveryDataBlob(Assert.ContainsSingle(Directory.GetDirectories(Vault)));

        var later = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddDays(40), Timeout);
        await later.Transfers.WaitAsync(Timeout);
        await later.Drills.WaitAsync(Timeout);

        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNotNull(record);
        Assert.IsNotNull(record.DrillFailure, "a drill that restored nothing is not a drill that passed");
        Assert.AreEqual(0, record.DrillFiles);

        // And it is loud: a recovery that would not work is the one thing
        // this product exists to tell somebody about before they need it.
        Assert.IsNotEmpty(
            runtime.Notices.Notices.Where(notice => notice.Key.StartsWith("drill-failed:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Drill_TheServiceGoesAwayUnderneathIt_SaysNothingAboutTheReplica()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();

        var first = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await first.Transfers.WaitAsync(Timeout);
        await first.Drills.WaitAsync(Timeout);
        var drilled = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNotNull(drilled?.DrilledAt, $"the clean drill must pass first: {drilled?.DrillFailure}");

        // The service is stopping. Every command a drill in flight issues now
        // comes back cancelled, and a cancellation says nothing whatever about
        // the destination: it did not pass and it did not find damage. Writing
        // it down as a failure turns an orderly shutdown into "your backups
        // may not be restorable" — the loudest thing this product can say, and
        // in this case entirely untrue.
        await runtime.Queue.DisposeAsync();

        var outcome = await RecoveryDrillJob.RunAsync(
            runtime, runtime.Configuration.BackupSets[0], "vault",
            (ulong)DateTimeOffset.Now.AddDays(40).ToUnixTimeMilliseconds(), CancellationToken.None);

        Assert.IsNull(outcome.Failure, outcome.Failure);

        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.AreEqual(drilled.DrilledAt, record!.DrilledAt, "an interrupted drill must leave the last answer standing");
        Assert.IsNull(record.DrillFailure);
        Assert.IsEmpty(
            runtime.Notices.Notices.Where(notice => notice.Key.StartsWith("drill-failed:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Drill_SaysWhatEachRestoreItMadeRead_AddedUpAcrossTheFilesItSampled()
    {
        // ADR-0054 Amendment 7. Every set here is write-only, so a real drill
        // stops at the sealed content; each restore is answered here as one
        // that brought its file back whole, having read 777 bytes, so what is
        // added up is the drill's and not the engine's. Three files, so the
        // drill samples more than one and a read kept in place of a sum shows.
        _harness.WriteSourceFile("docs/second.txt", "the second file");
        _harness.WriteSourceFile("docs/third.txt", "the third file");
        await using var runtime = await StartDrilledAsync();

        var outcome = await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is RunRestoreCommand,
            () => ValueTask.FromResult<ServiceResult>(new RestoreResult(0, 0, "unused", "complete", ReadBytes: 777)),
            once: false);

        Assert.IsNull(outcome.Failure, outcome.Failure);
        Assert.IsGreaterThan(1, outcome.Files, "the premise: the drill sampled more than one file");
        Assert.AreEqual(777L * outcome.Files, outcome.ReadBytes, "each restore's read, added up");
    }

    [TestMethod]
    public async Task Drill_WhoseRestoresCountedNothing_KeepsNoReadOnItsRow()
    {
        // ADR-0054 Amendment 8. A service before the figure answers its
        // restores with no read; the drill passes, and its row keeps no read
        // rather than a nought, which would say the drill read nothing.
        await using var runtime = await StartDrilledAsync();

        var outcome = await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is RunRestoreCommand,
            () => ValueTask.FromResult<ServiceResult>(new RestoreResult(0, 0, "unused", "complete")),
            once: false);

        Assert.IsNull(outcome.Failure, outcome.Failure);
        Assert.IsNull(Pair(runtime).DrillReadBytes, "a drill that counted nothing keeps no read");
    }

    [TestMethod]
    public async Task Drill_ADisposedObjectMetWhileTheServiceRuns_IsADrillThatDidNotComplete()
    {
        // FR-DRL-002 as amended (ADR-0054 Amendment 4). A disposed object means
        // shutdown only while the service is stopping. Met while it runs, it is
        // a fault in the road back, and the drill that met it did not complete,
        // which is what it must now say. Silence here is the likeliest way the
        // SQLite pool race hid in CI, as a drill that left no trace.
        await using var runtime = await StartDrilledAsync();
        var at = DateTimeOffset.Now.AddDays(40);

        var outcome = await DrillThroughAsync(
            runtime, at, command => command is RunRestoreCommand,
            () => throw new ObjectDisposedException("SQLitePCL.sqlite3"));

        var record = Pair(runtime);
        Assert.AreEqual((ulong)at.ToUnixTimeMilliseconds(), record.DrilledAt, "a drill that did not complete was still a try");
        Assert.IsNotNull(record.DrillFailure);
        Assert.Contains("did not complete", record.DrillFailure, StringComparison.Ordinal);
        Assert.Contains("SQLitePCL.sqlite3", record.DrillFailure, StringComparison.Ordinal);
        Assert.AreEqual(outcome.Failure, record.DrillFailure);
        Assert.ContainsSingle(DrillNotices(runtime));
    }

    [TestMethod]
    public async Task Drill_ACommandCancelledWhileTheServiceRuns_IsADrillThatDidNotComplete()
    {
        // The same rule for a cancelled answer. The failure names the step
        // that came back cancelled, because "the operation was cancelled" is
        // otherwise all a reader has to go on.
        await using var runtime = await StartDrilledAsync();
        var at = DateTimeOffset.Now.AddDays(40);

        await DrillThroughAsync(runtime, at, command => command is RunRestoreCommand, Cancelled);

        var record = Pair(runtime);
        Assert.AreEqual((ulong)at.ToUnixTimeMilliseconds(), record.DrilledAt);
        Assert.IsNotNull(record.DrillFailure);
        Assert.Contains("did not complete", record.DrillFailure, StringComparison.Ordinal);
        Assert.Contains("restoring a sampled file was cancelled", record.DrillFailure, StringComparison.Ordinal);
        Assert.ContainsSingle(DrillNotices(runtime));
    }

    [TestMethod]
    public async Task Drill_TheServiceStopsWhileItLists_SaysNothing()
    {
        // Amendment 1's case, one command further into the drill than its own
        // test reaches. A listing that comes back cancelled is not an empty
        // folder. Read as one, a drill cut short while it chose its files
        // reported that the snapshot had nothing it could sample, and raised
        // the loudest notice there is on the way out of an orderly stop.
        await using var runtime = await StartDrilledAsync();
        var drilled = Pair(runtime);

        await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is ListDirectoryCommand,
            async () =>
            {
                await runtime.Queue.DisposeAsync();
                return await Cancelled();
            },
            once: false);

        AssertUntouched(runtime, drilled);
    }

    [TestMethod]
    public async Task Drill_AListingCancelledWhileTheServiceRuns_IsADrillThatDidNotComplete()
    {
        // And while the service runs, the same misreading blamed the snapshot:
        // "none could be sampled" for a replica whose files were all there,
        // behind listings that never came back.
        await using var runtime = await StartDrilledAsync();

        await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is ListDirectoryCommand, Cancelled, once: false);

        var failure = Pair(runtime).DrillFailure;
        Assert.IsNotNull(failure);
        Assert.Contains("did not complete", failure, StringComparison.Ordinal);
        Assert.Contains("listing the snapshot was cancelled", failure, StringComparison.Ordinal);
        Assert.ContainsSingle(DrillNotices(runtime));
    }

    [TestMethod]
    public async Task Drill_AFailureReachedWhileTheServiceStops_IsNotRecorded()
    {
        // A refusal that arrives while the service is taking itself apart is
        // about the service, not the replica. The pair keeps its last answer,
        // and the next start drills it again.
        await using var runtime = await StartDrilledAsync();
        var drilled = Pair(runtime);

        await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is RunRestoreCommand,
            async () =>
            {
                await runtime.Queue.DisposeAsync();
                return new ServiceError(ServiceErrorReason.Failed, "the store is closing");
            });

        AssertUntouched(runtime, drilled);
    }

    [TestMethod]
    public async Task Drill_ThePassCancelledUnderneathIt_SaysNothing()
    {
        // The other half of a real stop. The pass that ran the drill runs on
        // the service's lifetime, so its cancellation is the service stopping,
        // even before the queue has heard.
        await using var runtime = await StartDrilledAsync();
        var drilled = Pair(runtime);
        using var pass = new CancellationTokenSource();

        await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is RunRestoreCommand,
            async () =>
            {
                await pass.CancelAsync();
                return await Cancelled();
            },
            pass.Token);

        AssertUntouched(runtime, drilled);
    }

    [TestMethod]
    public async Task Drill_ADisposedObjectMetWhileTheServiceStops_SaysNothing()
    {
        // What Amendment 1 was for, kept: once the service is stopping, a
        // disposed object is the runtime taking itself apart.
        await using var runtime = await StartDrilledAsync();
        var drilled = Pair(runtime);

        await DrillThroughAsync(
            runtime, DateTimeOffset.Now.AddDays(40), command => command is RunRestoreCommand,
            async () =>
            {
                await runtime.Queue.DisposeAsync();
                throw new ObjectDisposedException("SQLitePCL.sqlite3");
            });

        AssertUntouched(runtime, drilled);
    }

    [TestMethod]
    public async Task Drill_ThatDidNotComplete_IsTriedAgainAfterAnHour_NotAtItsInterval()
    {
        // A drill that did not complete is due again an hour later, not a
        // month later (ADR-0054 Amendment 4). There is no drill-now verb to
        // clear its notice, and a fault that has passed should not stand as a
        // failed drill until the pair's interval comes round.
        await using var runtime = await StartDrilledAsync();
        var at = DateTimeOffset.Now.AddDays(40);
        await DrillThroughAsync(
            runtime, at, command => command is RunRestoreCommand,
            () => throw new ObjectDisposedException("SQLitePCL.sqlite3"));
        var incomplete = Pair(runtime);
        Assert.AreEqual(1, incomplete.ConsecutiveIncompleteDrills);

        await PassAsync(runtime, at.AddMinutes(30));
        Assert.AreEqual(incomplete.DrilledAt, Pair(runtime).DrilledAt, "inside the hour it is not due");

        var retry = at.AddMinutes(61);
        await PassAsync(runtime, retry);
        var record = Pair(runtime);
        Assert.AreEqual((ulong)retry.ToUnixTimeMilliseconds(), record.DrilledAt, "an hour on, it is drilled again");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.AreEqual(0, record.ConsecutiveIncompleteDrills, "a drill that completes ends the back-off");
        Assert.IsEmpty(DrillNotices(runtime), "and resolves the notice");
    }

    [TestMethod]
    public async Task Drill_ThatFoundDamage_WaitsItsFullInterval_WhileTheDamageStands()
    {
        // The back-off is for a drill that did not complete, and for a failed
        // one once a sync since has put the replica right (Amendment 5). Here
        // the syncs go on around damage the deep sweep found and could not
        // replace, so the replica the drill answered about is still broken,
        // and it is not asked again until its interval says so (§4): drilling
        // a known-broken replica every hour would repeat the notice, not add
        // evidence.
        await using var runtime = await StartDrilledAsync();
        TamperEveryDataBlob(Assert.ContainsSingle(Directory.GetDirectories(Vault)));

        var at = DateTimeOffset.Now.AddDays(40);
        await PassAsync(runtime, at);
        var failed = Pair(runtime);
        Assert.IsNotNull(failed.DrillFailure, "the damage must be found first");
        Assert.AreEqual(0, failed.ConsecutiveIncompleteDrills);

        await PassAsync(runtime, at.AddHours(2));
        var later = Pair(runtime);
        Assert.IsTrue(later.LastSuccessAt > failed.DrilledAt, $"a sync has run since the drill: {later}");
        Assert.IsNotEmpty(later.DamagedKeys ?? [], $"and the damage still stands there: {later}");
        Assert.AreEqual(failed.DrilledAt, later.DrilledAt);
    }

    [TestMethod]
    public async Task Drill_ThatFailed_IsDrilledAgainAnHourOn_OnceTheReplicaHasSynced_AndItsNoticeClears()
    {
        // ADR-0054 Amendment 5. There is no drill-now verb, so a failed
        // drill's notice used to stand for the pair's whole interval, a
        // month by default, however soon the replica was put right. The one
        // this arranges is the false notice an older service raised when it
        // drilled a copy of an archive that held no snapshot yet: the failure
        // as that drill recorded it, and a sync since.
        await using var runtime = await StartDrilledAsync();
        var at = DateTimeOffset.Now.AddDays(1);
        var key = $"drill-failed:{_harness.DocsSetId}:vault";
        runtime.DestinationSync.RecordDrill(
            _harness.DocsSetId, "vault", files: 0, bytes: 0, "the replica holds no snapshot of this set.",
            limit: null, (ulong)at.ToUnixTimeMilliseconds());
        runtime.Notices.Raise(
            key,
            "A restore drill against 'vault' could not bring back a file from set 'docs': "
            + "the replica holds no snapshot of this set.",
            (ulong)at.ToUnixTimeMilliseconds());
        var synced = Pair(runtime);
        runtime.DestinationSync.RecordSuccess(
            _harness.DocsSetId, "vault", synced.Objects, (ulong)at.AddMinutes(10).ToUnixTimeMilliseconds(),
            synced.SyncedSequence);

        await PassAsync(runtime, at.AddMinutes(30));
        Assert.AreEqual((ulong)at.ToUnixTimeMilliseconds(), Pair(runtime).DrilledAt, "inside the hour it is not due");
        Assert.IsNotEmpty(DrillNotices(runtime));

        var retry = at.AddMinutes(61);
        await PassAsync(runtime, retry);
        var record = Pair(runtime);
        Assert.AreEqual((ulong)retry.ToUnixTimeMilliseconds(), record.DrilledAt, "an hour on, it is drilled again");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.AreEqual(0, record.ConsecutiveFailedDrills, "a drill that passes ends the count");
        Assert.IsEmpty(DrillNotices(runtime), "and its notice clears");
    }

    [TestMethod]
    public void DrillWait_AFailedDrill_ComesForwardOnceTheReplicaHasSyncedSinceWithNoDamageStanding_AndBacksOff()
    {
        const ulong Hour = 3_600_000;
        const ulong Month = 30 * 24 * Hour;
        const ulong Drilled = 1_000 * Hour;

        DestinationSyncRecord Failed(int inARow, ulong? syncedAt) => new()
        {
            SetId = _harness.DocsSetId,
            Destination = "vault",
            State = DestinationSyncState.InSync,
            LastAttemptAt = syncedAt ?? 0,
            LastSuccessAt = syncedAt,
            DrilledAt = Drilled,
            DrillFailure = "'a.txt' would not restore",
            ConsecutiveFailedDrills = inARow,
        };

        // Nothing has synced since: the replica the drill answered about is
        // still the replica, so the answer stands for the interval. A sync in
        // the same pass ran before the drill, so the drill saw what it copied.
        Assert.AreEqual(Month, RecoveryDrillJob.DrillWaitMs(Failed(1, Drilled - Hour), Month));
        Assert.AreEqual(Month, RecoveryDrillJob.DrillWaitMs(Failed(1, Drilled), Month));
        Assert.AreEqual(Month, RecoveryDrillJob.DrillWaitMs(Failed(1, syncedAt: null), Month));

        // A sync since: an hour after the drill, doubling while it keeps
        // failing, never past the interval.
        Assert.AreEqual(Hour, RecoveryDrillJob.DrillWaitMs(Failed(1, Drilled + 1), Month));
        Assert.AreEqual(2 * Hour, RecoveryDrillJob.DrillWaitMs(Failed(2, Drilled + 1), Month));
        Assert.AreEqual(4 * Hour, RecoveryDrillJob.DrillWaitMs(Failed(3, Drilled + 1), Month));
        Assert.AreEqual(Month, RecoveryDrillJob.DrillWaitMs(Failed(30, Drilled + 1), Month));

        // A failure recorded before the count existed is the first of its run.
        Assert.AreEqual(Hour, RecoveryDrillJob.DrillWaitMs(Failed(0, Drilled + 1), Month));

        // A sync around damage that still stands there has not put right what
        // the drill found, so the failure waits its interval.
        Assert.AreEqual(
            Month,
            RecoveryDrillJob.DrillWaitMs(Failed(1, Drilled + 1) with { DamagedKeys = ["blobs/data/aa/aabb"] }, Month));

        // A drill that passed waits its interval, whatever has synced since.
        Assert.AreEqual(Month, RecoveryDrillJob.DrillWaitMs(Failed(0, Drilled + 1) with { DrillFailure = null }, Month));

        // One that did not complete keeps Amendment 4's back-off, sync or none.
        Assert.AreEqual(
            2 * Hour,
            RecoveryDrillJob.DrillWaitMs(Failed(0, Drilled - Hour) with { ConsecutiveIncompleteDrills = 2 }, Month));
    }

    [TestMethod]
    public async Task Pass_ASetWhoseArchiveHoldsNoSnapshotYet_IsNeitherCopiedNorDrilled()
    {
        // A set's archive exists from the moment its first backup starts, and
        // stays when that backup ends before it commits. A pass that took the
        // archive for a backup copied it with nothing in it, recorded the copy
        // as a success, and drilled it: "in sync", then a drill-failed notice
        // that stood for the pair's whole interval (ADR-0054 Amendment 5). No
        // schedule here, so the pass runs no backup of its own.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, schedule: null);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets[0];
        await runtime.ArchiveForAsync(set, Timeout);
        Assert.IsTrue(runtime.ArchiveExists(set.Id), "the archive must exist, or this tests nothing");

        await PassAsync(runtime, DateTimeOffset.Now);

        var untouched = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNull(untouched?.LastSuccessAt, $"nothing is copied before the set has a snapshot: {untouched}");
        Assert.IsNull(untouched?.DrilledAt, "and nothing is drilled");
        Assert.IsEmpty(DrillNotices(runtime));

        // Once the set has a snapshot, the pass copies and drills it.
        var backup = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true);
        Assert.AreEqual("ran", backup.Outcome, backup.Detail);
        await PassAsync(runtime, DateTimeOffset.Now);

        var record = Pair(runtime);
        Assert.IsNotNull(record.LastSuccessAt, $"the snapshot is copied: {record}");
        Assert.IsNotNull(record.DrilledAt, "and drilled");
        Assert.IsNull(record.DrillFailure, record.DrillFailure);
        Assert.IsEmpty(DrillNotices(runtime));
    }

    [TestMethod]
    public async Task Status_SaysTheLanguageARowsDetailAndItsDrillWereSaidIn()
    {
        // ADR-0238 Amendment 7: what the ledger keeps is said in the culture
        // its pass ran under, and a reason the service says as the status is
        // read is said in the request's language. The row says which.
        const string Refused = "⟦Ţĥé þééŕ ŕéƒûšéð.⟧";
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, schedule: null);

        await using var runtime = await StartAsync();
        await runtime.ArchiveForAsync(runtime.Configuration.BackupSets[0], Timeout);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
            runtime.DestinationSync.RecordFailure(_harness.DocsSetId, "vault", DestinationSyncState.Failed, Refused, now);
            runtime.DestinationSync.RecordDrill(_harness.DocsSetId, "vault", 0, 0, "⟦Ţĥé ŕéþļîçà ŵöûļð ñöţ öþéñ.⟧", limit: null, now);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        var kept = await RowInAsync(handler, "en-NZ");
        Assert.AreEqual(Refused, kept.Detail, "a failed pair keeps its own words before the set's first backup");
        Assert.AreEqual("qps-ploc", kept.DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", kept.DrillLanguage, ignoreCase: true, CultureInfo.InvariantCulture);

        // Once the ledger's words no longer stand, the row's reason is said as
        // the status is read; the drill's words are still what the drill said.
        runtime.DestinationSync.RecordSuccess(_harness.DocsSetId, "vault", objects: 1, now + 1, syncedSequence: 1);
        var pseudo = await RowInAsync(handler, "qps-ploc");
        var english = await RowInAsync(handler, "en-NZ");
        Assert.AreEqual("awaiting-first-backup", english.Reason, english.Detail);
        Assert.AreEqual("qps-ploc", pseudo.DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", english.DetailLanguage);
        Assert.AreEqual("qps-ploc", english.DrillLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task Status_SaysTheWordsAWarningQuotes_ApartFromItsOwn_InTheLanguageTheyWereKeptIn()
    {
        // ADR-0238 Amendment 8: a set's warning is said as the status is read,
        // in the request's language, and quotes why its pair failed in the
        // language the ledger kept. The warning's parts say the two apart.
        const string Refused = "⟦Ţĥé þééŕ ŕéƒûšéð.⟧";
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, schedule: null);
        _harness.WriteSourceFile("docs/content.txt", "something to capture");

        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets[0];
        await runtime.ArchiveForAsync(set, Timeout);
        var backup = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true);
        Assert.AreEqual("ran", backup.Outcome, backup.Detail);
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
            runtime.DestinationSync.RecordFailure(
                _harness.DocsSetId, "vault", DestinationSyncState.Failed, Refused,
                (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var english = (await SetInAsync(handler, "en-NZ")).Status;
        var pseudo = (await SetInAsync(handler, "qps-ploc")).Status;

        Assert.HasCount(english.Warnings.Count, english.WarningParts!);
        var at = english.WarningParts!.ToList().FindIndex(parts => parts.Any(part => part.Text == Refused));
        Assert.IsGreaterThanOrEqualTo(0, at, string.Join(" | ", english.Warnings));
        var quoting = english.WarningParts![at];
        Assert.AreEqual(english.Warnings[at], string.Concat(quoting.Select(part => part.Text)));
        foreach (var part in quoting)
        {
            Assert.AreEqual(part.Text == Refused ? "qps-ploc" : "en", part.Language, ignoreCase: true, CultureInfo.InvariantCulture, part.Text);
        }

        var said = pseudo.WarningParts!.Single(parts => parts.Any(part => part.Text == Refused));
        Assert.IsTrue(
            said.All(part => string.Equals(part.Language, "qps-ploc", StringComparison.OrdinalIgnoreCase)),
            "read in the language it was kept in, the warning is all one language");
        Assert.AreNotEqual(english.Warnings[at], string.Concat(said.Select(part => part.Text)));
    }

    [TestMethod]
    public async Task Status_ASetWithNoSnapshotYet_IsAwaitingItsFirstBackup_EvenWhereACopyOfItWasRecorded()
    {
        // FR-DEST-004: the row an older service wrote after copying an archive
        // that held no snapshot read "in-sync" for a set that had never backed
        // up. Nothing there can be restored, so no ledger row makes it in sync.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true, schedule: null);

        await using var runtime = await StartAsync();
        await runtime.ArchiveForAsync(runtime.Configuration.BackupSets[0], Timeout);
        runtime.DestinationSync.RecordSuccess(
            _harness.DocsSetId, "vault", objects: 3, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            syncedSequence: 1);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(
            await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);

        var row = Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);
        Assert.AreNotEqual("in-sync", row.State, $"{row.State}: {row.Detail}");
        Assert.AreEqual("awaiting-first-backup", row.Reason, row.Detail);
        Assert.IsNotNull(row.Detail);
        Assert.Contains("first backup", row.Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Retry_StartsAtAnHour_Doubles_AndNeverWaitsPastTheInterval()
    {
        const ulong Hour = 3_600_000;
        const ulong Month = 30 * 24 * Hour;
        Assert.AreEqual(Hour, RecoveryDrillJob.RetryMs(1, Month));
        Assert.AreEqual(2 * Hour, RecoveryDrillJob.RetryMs(2, Month));
        Assert.AreEqual(4 * Hour, RecoveryDrillJob.RetryMs(3, Month));
        Assert.AreEqual(512 * Hour, RecoveryDrillJob.RetryMs(10, Month));
        Assert.AreEqual(Month, RecoveryDrillJob.RetryMs(11, Month), "1,024 hours is past a month's interval");
        Assert.AreEqual(Month, RecoveryDrillJob.RetryMs(int.MaxValue, Month), "and a long run of them cannot overflow");

        // A peer's cadence is its operator's, and the back-off stays under it
        // too, which is what keeps a lasting fault off somebody else's link.
        const ulong Week = 7 * 24 * Hour;
        Assert.AreEqual(Week, RecoveryDrillJob.RetryMs(9, Week));
    }

    [TestMethod]
    public async Task Drill_ADestinationNoPassHasReached_IsNeverDue()
    {
        // Nothing has been copied there, so there is nothing to restore from.
        // Drilling would manufacture a failure about an absence that is
        // correct — the same rule the possession challenge follows.
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", "something to capture");

        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);

        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault");
        Assert.IsNull(record?.DrilledAt, "a destination nothing reached must not be drilled");
        Assert.IsNull(record?.DrillFailure, "and must not be blamed for it either");
    }

    [TestMethod]
    public async Task Drill_APairDrilledRecently_IsNotDrilledAgainOnTheNextPass()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();

        var first = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await first.Transfers.WaitAsync(Timeout);
        await first.Drills.WaitAsync(Timeout);
        var drilled = runtime.DestinationSync.Find(_harness.DocsSetId, "vault")!.DrilledAt;
        Assert.IsNotNull(drilled);

        // A drill rebuilds a catalogue and restores real bytes. Running one
        // every poll would make the cheapest thing in the service the most
        // expensive; the interval is what makes it affordable at all.
        var soon = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddHours(6), Timeout);
        await soon.Transfers.WaitAsync(Timeout);
        await soon.Drills.WaitAsync(Timeout);

        Assert.AreEqual(drilled, runtime.DestinationSync.Find(_harness.DocsSetId, "vault")!.DrilledAt);
    }

    [TestMethod]
    public async Task Status_ADestinationNeverDrilled_SaysNeverRatherThanFailed()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", "something to capture");

        await using var runtime = await StartAsync();

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(
            await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);

        var row = Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);

        // The uncounted-is-not-empty rule again (contract 1.24's measured_at):
        // a pair nobody has drilled has no answer, which a client must be able
        // to tell from an answer of "it did not work".
        Assert.IsNull(row.DrilledAt);
        Assert.IsNull(row.DrillFailure);
    }

    [TestMethod]
    public async Task Status_AfterADrill_CarriesItsAgeAndWhatItRestored()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);

        // The premise, said with the pair's row: a pass that never drilled
        // the pair and a drill that ran without meeting the seal both leave
        // the limit empty below, and only the row tells the two apart.
        var record = runtime.DestinationSync.Find(_harness.DocsSetId, "vault")!;
        var evidence = $"{record}; pass: {string.Join("; ", pass.Sets.Select(set => $"{set.SetName} {set.Outcome} {set.Detail}"))}";
        Assert.IsNotNull(record.DrilledAt, $"the pass did not drill the pair: {evidence}");

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<StatusResult>(
            await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);

        var row = Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);
        Assert.AreEqual(record.DrilledAt, row.DrilledAt);
        Assert.AreEqual(record.DrillFiles, row.DrillFiles);
        Assert.IsNull(row.DrillFailure);
        Assert.AreEqual(record.DrillLimit, row.DrillLimit, "the limit reaches the matrix beside the stamp (contract 1.27)");
        Assert.IsNotNull(row.DrillLimit, $"a write-only set's drill states how far it could prove: {evidence}");
        Assert.IsTrue(row.DrillContentSealed, "the matrix says the limit is the sealed content beside its words (contract 1.116)");
    }

    private static void TamperEveryDataBlob(string replicaRoot)
    {
        var files = Directory.GetFiles(
            Path.Combine(replicaRoot, "blobs", "data"), "*", SearchOption.AllDirectories);
        Assert.IsNotEmpty(files, "the destination must hold data blobs for this to test anything");

        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            for (var i = 200; i < bytes.Length; i++)
            {
                bytes[i] ^= 0xFF;
            }

            File.WriteAllBytes(path, bytes);
        }
    }

    private void WriteConfiguration(bool directShip, string? schedule = "every 1h")
    {
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = schedule,
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = directShip,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    /// <summary>A set-up installation whose one pair has converged and passed a clean drill.</summary>
    private async Task<ServiceRuntime> StartDrilledAsync()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/content.txt", new string('c', 90_000) + "the bytes a restore needs");

        var runtime = await StartAsync();
        try
        {
            var first = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
            await first.Transfers.WaitAsync(Timeout);
            await first.Drills.WaitAsync(Timeout);

            var drilled = Pair(runtime);
            Assert.IsNotNull(drilled.DrilledAt, $"the clean drill must pass first: {drilled.DrillFailure}");
            Assert.IsNull(drilled.DrillFailure);
            return runtime;
        }
        catch
        {
            await runtime.DisposeAsync();
            throw;
        }
    }

    private DestinationSyncRecord Pair(ServiceRuntime runtime) =>
        runtime.DestinationSync.Find(_harness.DocsSetId, "vault")!;

    private static IEnumerable<Notice> DrillNotices(ServiceRuntime runtime) =>
        runtime.Notices.Unacknowledged.Where(notice => notice.Key.StartsWith("drill-failed:", StringComparison.Ordinal));

    private void AssertUntouched(ServiceRuntime runtime, DestinationSyncRecord before)
    {
        var after = Pair(runtime);
        Assert.AreEqual(
            before.DrilledAt, after.DrilledAt, $"a drill cut short by a stop leaves the last answer standing: {after.DrillFailure}");
        Assert.AreEqual(before.DrillFailure, after.DrillFailure);
        Assert.AreEqual(before.DrillLimit, after.DrillLimit);
        Assert.AreEqual(before.ConsecutiveIncompleteDrills, after.ConsecutiveIncompleteDrills);
        Assert.IsEmpty(DrillNotices(runtime));
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset at)
    {
        var pass = await Scheduler.RunPassAsync(runtime, at, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
    }

    private static ValueTask<ServiceResult> Cancelled() =>
        ValueTask.FromResult<ServiceResult>(new ServiceError(ServiceErrorReason.Cancelled, "The operation was cancelled."));

    /// <summary>Drills the pair at <paramref name="at"/> with a fault put between the drill and the service.</summary>
    private Task<RecoveryDrillJob.DrillOutcome> DrillThroughAsync(
        ServiceRuntime runtime, DateTimeOffset at, Func<ServiceCommand, bool> picks,
        Func<ValueTask<ServiceResult>> fault, CancellationToken? pass = null, bool once = true) =>
        RecoveryDrillJob.RunAsync(
            runtime,
            new Interposed(new ServiceCommandHandler(runtime, RemoteBindingState.Off, CallerScope.Service), picks, fault, once),
            runtime.Configuration.BackupSets[0], "vault", (ulong)at.ToUnixTimeMilliseconds(),
            budget: null, Random.Shared, pass ?? Timeout);

    /// <summary>
    /// The service a drill talks to, with a fault in the way: the command the
    /// predicate picks, the first one or every one, is answered by the fault
    /// instead, and everything else, the drill's closing of its source
    /// included, goes through to the service.
    /// </summary>
    private sealed class Interposed(
        IFallbackPlanService service, Func<ServiceCommand, bool> picks, Func<ValueTask<ServiceResult>> fault, bool once)
        : IFallbackPlanService
    {
        private int _struck;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            picks(command) && (!once || Interlocked.Exchange(ref _struck, 1) == 0)
                ? fault()
                : service.ExecuteAsync(command, cancellationToken);

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            service.WatchAsync(cancellationToken);
    }

    private async Task<DestinationStatusDescriptor> RowInAsync(ServiceCommandHandler handler, string culture)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        Assert.IsInstanceOfType<StatusResult>(
            await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);
        return Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);
    }

    private async Task<BackupSetStatusDescriptor> SetInAsync(ServiceCommandHandler handler, string culture)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        Assert.IsInstanceOfType<StatusResult>(
            await handler.ExecuteAsync(new GetStatusCommand(), Timeout), out var status);
        return Assert.ContainsSingle(status.Sets);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
            },
            Timeout);
    }
}
