using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A set's full walk starts a backup of its own when it falls due, and a
/// person can ask for one (FR-SNP-012, ADR-0189 Amendment 6). For a set with
/// a schedule, a pass at which the set's backup is not due but its full walk
/// is starts a backup that walks every folder, told nothing of what changed,
/// and reuses every unchanged file by its metadata, reading none of them
/// again. It starts at most one each time the walk falls due: once a backup
/// of the set has begun since then, however it ended, the full walk starts
/// no other, and the set's next backup walks in full as before. It starts
/// none for a set backed up only by hand, for one whose full walk does not
/// read, and for one with no last full walk to count from. The background
/// window, one run of a set at a time, and the skip of a scheduled run that
/// can reach no destination hold it as they hold a scheduled backup. A
/// backup asked for with <c>walk_in_full</c> walks every folder without the
/// full backup's re-reading, and moves the last full walk.
/// </summary>
/// <remarks>
/// The journal is scripted and the pass's clock injected, so this runs on
/// every platform, a week of a set's life in a few passes.
/// </remarks>
[TestClass]
public sealed class ScheduledFullWalkTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly ScriptedJournal _journal = new();
    private readonly DateTime _today = DateTime.Today;
    private TaskCompletionSource? _hold;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.StateDirectory, "vault");

    public void Dispose()
    {
        _hold?.TrySetResult();
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AScheduledSetsFullWalk_FallingDue_StartsABackupThatWalksInFull_ReadingNothingUnchanged()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var first = await WeekOfDailyBackupsAsync(runtime);

        // A week after the first backup's full walk, an hour after the day's
        // backup: the set's schedule owes nothing, and its full walk is due.
        var due = first.AddDays(7);
        var row = await PassAsync(runtime, due);

        Assert.AreEqual("ran", row.Outcome, row.Detail);
        Assert.AreEqual($"{Scheduler.FullWalkFellDue}; 2 file(s), 2 unchanged", row.Detail, "every folder walked, nothing read again");
        Assert.HasCount(1, _journal.Asked, "a full walk asks the journal nothing");
        Assert.HasCount(3, runtime.Jobs.Jobs);
        Assert.AreEqual(Ms(due), LastFullWalk(), "the full walk moved the last full walk");

        // Walked in full, it owes nothing more until a week from now.
        Assert.AreEqual("not-due", (await PassAsync(runtime, due.AddHours(1))).Outcome);
        Assert.HasCount(3, runtime.Jobs.Jobs);
    }

    [TestMethod]
    public async Task ADayBeforeItFallsDue_TheFullWalkStartsNothing()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        Assert.AreEqual("ran", (await PassAsync(runtime, At(0, 3))).Outcome);
        Assert.AreEqual("ran", (await PassAsync(runtime, At(6, 2))).Outcome);

        var row = await PassAsync(runtime, At(6, 3));

        Assert.AreEqual("not-due", row.Outcome, row.Detail);
        Assert.HasCount(2, runtime.Jobs.Jobs);
    }

    [TestMethod]
    public async Task AFullWalkRunThatFails_StartsNoOther_AndTheSetsNextBackupWalksInFull()
    {
        // The pass ticks every minute. A full walk whose run failed is still
        // due, so without a mark of its own it would start a run at each.
        WriteTree();
        await using var runtime = await StartAsync();
        var first = await WeekOfDailyBackupsAsync(runtime);
        var due = first.AddDays(7);

        var aside = _harness.SourceRoot + "-aside";
        Directory.Move(_harness.SourceRoot, aside);
        var failed = await PassAsync(runtime, due);
        Directory.Move(aside, _harness.SourceRoot);
        Assert.AreEqual("failed", failed.Outcome, failed.Detail);
        Assert.StartsWith(Scheduler.FullWalkFellDue, failed.Detail!, StringComparison.Ordinal);

        foreach (var minutes in new[] { 1, 2, 30 })
        {
            Assert.AreEqual("not-due", (await PassAsync(runtime, due.AddMinutes(minutes))).Outcome, $"{minutes} minute(s) on");
        }

        Assert.HasCount(3, runtime.Jobs.Jobs, "one run for the full walk, however it ended");

        var next = await PassAsync(runtime, At(8, 2));
        Assert.AreEqual("ran", next.Outcome, next.Detail);
        Assert.AreEqual("2 file(s), 2 unchanged", next.Detail, "the set's next backup walks in full, its full walk still due");
        Assert.HasCount(1, _journal.Asked);
    }

    [TestMethod]
    public async Task AFullWalkRunWithNowhereToWrite_IsSkippedAsAScheduledBackupIs_AndStartsNoOther()
    {
        // ADR-0233 §3: a scheduled run that can reach no destination is
        // skipped over, and a full walk's run is a scheduled run.
        WriteTree();
        await using var runtime = await StartAsync();
        var first = await WeekOfDailyBackupsAsync(runtime);
        var due = first.AddDays(7);

        Directory.Move(Vault, Vault + "-away");
        var skipped = await PassAsync(runtime, due);
        Directory.Move(Vault + "-away", Vault);

        Assert.AreEqual("skipped", skipped.Outcome, skipped.Detail);
        Assert.StartsWith(Scheduler.FullWalkFellDue, skipped.Detail!, StringComparison.Ordinal);
        Assert.AreEqual(JobState.Skipped, runtime.Jobs.Jobs[^1].State);
        Assert.AreEqual("not-due", (await PassAsync(runtime, due.AddMinutes(1))).Outcome);

        var next = await PassAsync(runtime, At(8, 2));
        Assert.AreEqual("ran", next.Outcome, next.Detail);
        Assert.AreEqual("2 file(s), 2 unchanged", next.Detail);
    }

    [TestMethod]
    public async Task AManualSetsFullWalk_StartsNothing_AndItsNextBackupWalksInFull()
    {
        // A set the owner backs up by hand is backed up when they ask; the
        // weekly default must not start backups for it.
        WriteTree(schedule: string.Empty);
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        Assert.AreEqual("ran", (await Scheduler.Enqueue(runtime, set, At(0, 3), userInitiated: true).WaitAsync(Timeout)).Outcome);

        var row = await PassAsync(runtime, At(8, 3));

        Assert.AreEqual("manual-only", row.Outcome, row.Detail);
        Assert.HasCount(1, runtime.Jobs.Jobs);

        var asked = await Scheduler.Enqueue(runtime, set, At(8, 4), userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("2 file(s), 2 unchanged", asked.Detail, "the first backup asked for after it falls due walks in full");
        Assert.IsEmpty(_journal.Asked);
    }

    [TestMethod]
    public async Task AFullWalkThatDoesNotRead_StartsNoBackupOfItsOwn_AndEveryBackupWalksInFull()
    {
        // Due at every pass, since it cannot be told when it falls due: a
        // run of its own would be a run a minute.
        WriteTree();
        FullWalk("fortnightly");
        await using var runtime = await StartAsync();
        Assert.AreEqual("ran", (await PassAsync(runtime, At(0, 3))).Outcome);
        var daily = await PassAsync(runtime, At(1, 2));
        Assert.AreEqual("2 file(s), 2 unchanged", daily.Detail);

        var row = await PassAsync(runtime, At(1, 3));

        Assert.AreEqual("not-due", row.Outcome, row.Detail);
        Assert.HasCount(2, runtime.Jobs.Jobs);
        Assert.IsEmpty(_journal.Asked);
    }

    [TestMethod]
    public async Task ASetNeverBackedUp_StartsNoFullWalkOfItsOwn()
    {
        // Skipped for want of a destination, the set has a schedule anchor
        // and no backup, so nothing to count a full walk from. Its schedule's
        // next run walks in full as any first backup does.
        WriteTree();
        await using var runtime = await StartAsync();
        Directory.Move(Vault, Vault + "-away");
        Assert.AreEqual("skipped", (await PassAsync(runtime, At(0, 2))).Outcome);
        Directory.Move(Vault + "-away", Vault);

        var row = await PassAsync(runtime, At(0, 3));

        Assert.AreEqual("not-due", row.Outcome, row.Detail);
        Assert.HasCount(1, runtime.Jobs.Jobs);
    }

    [TestMethod]
    public async Task ASetWhoseBackupsKeepNoPlace_StartsNoFullWalkOfItsOwn()
    {
        // Every backup of such a set walks in full, and none records a last
        // full walk to count from.
        WriteTree();
        _journal.Keeps = false;
        await using var runtime = await StartAsync();
        Assert.AreEqual("ran", (await PassAsync(runtime, At(0, 3))).Outcome);
        Assert.AreEqual("ran", (await PassAsync(runtime, At(7, 2))).Outcome);

        var row = await PassAsync(runtime, At(7, 4));

        Assert.AreEqual("not-due", row.Outcome, row.Detail);
        Assert.HasCount(2, runtime.Jobs.Jobs);
    }

    [TestMethod]
    public async Task TheBackgroundWindow_HoldsAFullWalkRun_AsItHoldsAScheduledBackup()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var first = await WeekOfDailyBackupsAsync(runtime);
        var due = first.AddDays(7);
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        (ClientConfiguration.Load(path) with { BackgroundWindow = "04:00-05:00" }).Save(path);

        var held = await PassAsync(runtime, due);
        Assert.AreEqual("outside-window", held.Outcome, held.Detail);
        Assert.HasCount(2, runtime.Jobs.Jobs);

        var opened = await PassAsync(runtime, At(7, 4));
        Assert.AreEqual("ran", opened.Outcome, opened.Detail);
        Assert.AreEqual($"{Scheduler.FullWalkFellDue}; 2 file(s), 2 unchanged", opened.Detail);
    }

    [TestMethod]
    public async Task ABackupUnderWayWhenItFallsDue_IsNotDoubled_AndOneBegunBeforeItLeavesTheFullWalkToStart()
    {
        // One run of a set at a time (ADR-0027 §1). A backup begun before the
        // full walk fell due was told what changed, so it is not the full
        // walk, however late it ends.
        WriteTree();
        await using var runtime = await StartAsync();
        var first = await WeekOfDailyBackupsAsync(runtime);
        var due = first.AddDays(7);
        var set = runtime.Configuration.BackupSets.Single();

        _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var underWay = Scheduler.Enqueue(runtime, set, due.AddMinutes(-1), userInitiated: true);
        await WaitForAsync(() => runtime.Jobs.Jobs[^1].State == JobState.Scanning);

        var row = await PassAsync(runtime, due);
        Assert.AreEqual("already-running", row.Outcome, row.Detail);

        _hold.SetResult();
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", (await underWay.WaitAsync(Timeout)).Detail);

        var after = await PassAsync(runtime, due.AddMinutes(1));
        Assert.AreEqual("ran", after.Outcome, after.Detail);
        Assert.AreEqual($"{Scheduler.FullWalkFellDue}; 2 file(s), 2 unchanged", after.Detail);
        Assert.HasCount(4, runtime.Jobs.Jobs);
    }

    [TestMethod]
    public async Task AFullWalkAskedFor_WalksEveryFolder_ReadingNothingUnchanged_AndMovesTheLastFullWalk()
    {
        WriteTree();
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.BackupSets.Single();
        var first = DateTimeOffset.Now.AddHours(-1);
        Assert.AreEqual("ran", (await Scheduler.Enqueue(runtime, set, first, userInitiated: true).WaitAsync(Timeout)).Outcome);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        // An hour on, the full walk is far from due: an ordinary backup asks
        // the journal and walks nothing it does not name.
        var ordinary = await RunAsync(handler, runtime, new RunBackupCommand("docs", Full: false));
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", ordinary.Detail);
        Assert.HasCount(1, _journal.Asked);

        var asked = DateTimeOffset.Now;
        var walked = await RunAsync(handler, runtime, new RunBackupCommand("docs", Full: false, WalkInFull: true));
        Assert.AreEqual("2 file(s), 2 unchanged", walked.Detail, "every folder walked, every unchanged file reused");
        Assert.HasCount(1, _journal.Asked, "a full walk asks the journal nothing");
        Assert.IsGreaterThanOrEqualTo(Ms(asked), LastFullWalk());

        // A full backup still reads every file again, and walks in full with
        // or without the word.
        var full = await RunAsync(handler, runtime, new RunBackupCommand("docs", Full: true, WalkInFull: true));
        Assert.AreEqual("2 file(s), 0 unchanged", full.Detail);
        Assert.HasCount(1, _journal.Asked);
    }

    /// <summary>
    /// The first backup at three on day 0, then the day's at two on day 7,
    /// told what changed since its full walk is an hour short of a week.
    /// </summary>
    /// <returns>When the first backup ran, from which the full walk counts.</returns>
    private async Task<DateTimeOffset> WeekOfDailyBackupsAsync(ServiceRuntime runtime)
    {
        var first = At(0, 3);
        var walked = await PassAsync(runtime, first);
        Assert.AreEqual("ran", walked.Outcome, walked.Detail);
        Assert.AreEqual("2 file(s), 0 unchanged", walked.Detail);

        var told = await PassAsync(runtime, At(7, 2));
        Assert.AreEqual("ran", told.Outcome, told.Detail);
        Assert.AreEqual("0 file(s), 0 unchanged, 2 folder(s) not walked", told.Detail);
        Assert.HasCount(1, _journal.Asked);
        return first;
    }

    /// <summary>The wall-clock time <paramref name="hour"/>:<paramref name="minute"/> on day <paramref name="day"/> of the set's life.</summary>
    private DateTimeOffset At(int day, int hour, int minute = 0) =>
        new(_today.AddDays(1 + day).AddHours(hour).AddMinutes(minute));

    private async Task<AgentSetOutcome> PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        // Bounded: a pass waits for the backups it queues, and one queued
        // where it should not be, under a shut window, would never start.
        var pass = await Scheduler.RunPassAsync(runtime, now, Timeout).AsTask().WaitAsync(Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);
        return Assert.ContainsSingle(pass.Sets);
    }

    private async Task<JobRecord> RunAsync(ServiceCommandHandler handler, ServiceRuntime runtime, RunBackupCommand command)
    {
        Assert.IsInstanceOfType<JobAcceptedResult>(await handler.ExecuteAsync(command, Timeout), out var accepted);
        JobRecord? row = null;
        await WaitForAsync(() =>
        {
            row = runtime.Jobs.Jobs.LastOrDefault(job => job.Id == accepted.JobId);
            return row is not null && JobStateStore.HasSettled(row.State);
        });
        Assert.AreEqual(JobState.Complete, row!.State, row.Detail);
        return row;
    }

    private async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(20, Timeout);
        }
    }

    /// <summary>
    /// The last full walk the set's last backup kept, read as the scheduler
    /// reads it. Not through the status, whose count of what is waiting asks
    /// the journal in the background.
    /// </summary>
    private ulong LastFullWalk() =>
        new JournalPlaceStore(_harness.StateDirectory).Read(_harness.DocsSetId)!.LastFullWalk;

    private static ulong Ms(DateTimeOffset at) => (ulong)at.ToUnixTimeMilliseconds();

    private void WriteTree(string schedule = "daily at 02:00")
    {
        _harness.WriteConfiguration(schedule);
        FullWalk("every 7d");
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        _harness.WriteSourceFile("photos/b.jpg", "bravo");
    }

    private void FullWalk(string fullWalk)
    {
        var path = Path.Combine(_harness.StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        (configuration with
        {
            BackupSets = [configuration.BackupSets.Single() with { FullWalk = fullWalk }],
        }).Save(path);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ChangeJournal = _journal,
                EnteredScanning = async (_, token) =>
                {
                    if (_hold is { } hold)
                    {
                        await hold.Task.WaitAsync(token);
                    }
                },
            },
            Timeout);
    }

    /// <summary>A journal that answers as the test says, and remembers what it gave and was asked.</summary>
    private sealed class ScriptedJournal : IChangeJournal
    {
        private long _next = 100;

        /// <summary>Whether the volume keeps a journal at all.</summary>
        public bool Keeps { get; set; } = true;

        /// <summary>Every place it was asked from, in order.</summary>
        public List<JournalPosition> Asked { get; } = [];

        public JournalPosition? PositionOf(string folder) =>
            Keeps ? new JournalPosition(@"\\?\Volume{test}\", 7, Interlocked.Increment(ref _next)) : null;

        public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots)
        {
            lock (Asked)
            {
                Asked.Add(since);
            }

            return [];
        }
    }
}
