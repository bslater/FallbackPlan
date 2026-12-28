using System.Collections.Concurrent;
using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// True suspend/resume under priority pressure (ADR-0047's preemption
/// slice): when every writer worker is busy and a higher-priority backup
/// arrives, the lowest-priority running job PAUSES at its next file
/// boundary — its in-memory state held, its worker freed — the incomer
/// runs, and the freed slot resumes the paused run exactly where it
/// stopped. Shutdown degrades a paused run to the ordinary cancelled →
/// re-run path. Establishes FR-SVC-014. A resumed run's row says so in a
/// word, in the language the service's lanes speak, and keeps that language
/// beside it (NFR-UX-002, ADR-0238 Amendment 3).
/// </summary>
[TestClass]
// Alone: a real capture pauses at its next file boundary under priority pressure, and concurrent classes would move that boundary in time.
[DoNotParallelize]
public sealed class PreemptionTests : IDisposable
{
    // A hang guard, not a performance claim. The cases here that capture
    // 1,500 real files and park the run part-way take seconds on Linux and
    // minutes on the Windows runner, where file-heavy assemblies run ten to
    // thirty times slower (Repository.Tests: under two minutes on macOS,
    // fifty-five there). A guard sized for the fast platforms failed the slow
    // one on speed alone; a genuine stall still fails, only later.
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(10));

    private CancellationToken Timeout => _timeout.Token;

    public void Dispose() => _timeout.Dispose();

    [TestMethod]
    public async Task AResumedRunsRow_SaysSoInAWord_OfTheLanguageItsLaneSpeaks()
    {
        using var harness = new HostHarness();
        for (var i = 0; i < 20; i++)
        {
            harness.WriteSourceFile($"many/file-{i:d5}.txt", $"contents of file {i}");
        }

        harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(harness.StateDirectory, "vault"));
        await harness.CreateRepositoryAsync();
        await harness.SetupAsync();

        // The first boundary waits for the ask to park, so the run cannot end
        // before it is outranked; the first after it resumes holds the run
        // while its row says so.
        var reached = Tcs();
        var heldResumed = Tcs();
        var release = Tcs();
        var boundaries = 0;
        PauseGate.AtBoundary = async (gate, token) =>
        {
            switch (Interlocked.Increment(ref boundaries))
            {
                case 1:
                    reached.SetResult();
                    while (!gate.IsPaused)
                    {
                        await Task.Delay(10, token);
                    }

                    break;
                case 2:
                    heldResumed.SetResult();
                    await release.Task.WaitAsync(token);
                    break;
            }
        };

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            // The service's lanes start in the culture it starts in, and its
            // runs speak it (ADR-0238 §2).
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
            var said = Scheduler.Resumed;
            await using var runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions
                {
                    ArchivesRoot = harness.ArchivesRoot,
                    StateDirectory = harness.StateDirectory,
                    MaxConcurrentBackupsOverride = 1,
                },
                Timeout);
            var set = runtime.Configuration.BackupSets.Single();
            var backup = Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: false);
            await reached.Task.WaitAsync(Timeout);

            var releaseHigh = Tcs();
            runtime.Queue.Enqueue(new QueuedJob(
                "priority-visitor", JobLane.Writer, UserInitiated: false, "outranks the capture",
                async token => await releaseHigh.Task.WaitAsync(token),
                Priority: 50));
            while (!runtime.Jobs.Jobs.Any(job => job.BackupSetId == set.Id && job.State == JobState.Paused))
            {
                Assert.IsFalse(backup.IsCompleted, "the backup finished before it ever reported Paused");
                await Task.Delay(10, Timeout);
            }

            releaseHigh.SetResult();
            await heldResumed.Task.WaitAsync(Timeout);
            var resumed = runtime.Jobs.Jobs.Single(job => job.BackupSetId == set.Id);
            Assert.AreEqual(JobState.Publishing, resumed.State);
            Assert.AreNotEqual("resumed", said, "a resumed run's row says so in a word, not in English");
            Assert.AreEqual(said, resumed.Detail);
            Assert.AreEqual("qps-ploc", resumed.DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);

            release.SetResult();
            var outcome = await backup.WaitAsync(Timeout);
            Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        }
        finally
        {
            release.TrySetResult();
            PauseGate.AtBoundary = null;
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [TestMethod]
    public async Task AHigherPriorityArrival_PausesTheRunningJob_RunsAndThenResumesIt()
    {
        await using var queue = new JobScheduler(writerWorkers: 1);
        var order = new ConcurrentQueue<string>();

        var gate = new PauseGate();
        var lowStarted = Tcs();
        var lowMayFinish = Tcs();
        var lowDone = Tcs();
        queue.Enqueue(new QueuedJob(
            "low", JobLane.Writer, UserInitiated: false, "low-priority run",
            async token =>
            {
                order.Enqueue("low-start");
                lowStarted.SetResult();

                // The file loop: a pause point per iteration, exactly as the
                // capture pipeline checks between scan events.
                for (var i = 0; i < 3; i++)
                {
                    await gate.WaitWhilePausedAsync(token);
                    if (i == 0)
                    {
                        await lowMayFinish.Task.WaitAsync(token);
                    }
                }

                order.Enqueue("low-end");
                lowDone.SetResult();
            },
            Priority: 0,
            PauseGate: gate));

        await lowStarted.Task.WaitAsync(Timeout);

        var highDone = Tcs();
        queue.Enqueue(new QueuedJob(
            "high", JobLane.Writer, UserInitiated: false, "high-priority run",
            token =>
            {
                order.Enqueue("high");
                highDone.SetResult();
                return ValueTask.CompletedTask;
            },
            Priority: 9));

        // The incomer preempts: low parks at its barrier, high runs whole.
        lowMayFinish.SetResult();
        await highDone.Task.WaitAsync(Timeout);
        await lowDone.Task.WaitAsync(Timeout);

        CollectionAssert.AreEqual(new[] { "low-start", "high", "low-end" }, order.ToArray());
    }

    [TestMethod]
    public async Task ShutdownWhileAJobIsPaused_CancelsItCleanly()
    {
        var queue = new JobScheduler(writerWorkers: 1);
        var gate = new PauseGate();
        var started = Tcs();
        var observedCancel = Tcs();

        queue.Enqueue(new QueuedJob(
            "parked", JobLane.Writer, UserInitiated: false, "will be paused",
            async token =>
            {
                started.SetResult();
                try
                {
                    while (true)
                    {
                        await gate.WaitWhilePausedAsync(token);
                        await Task.Delay(10, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    observedCancel.SetResult();
                    throw;
                }
            },
            Priority: 0,
            PauseGate: gate));
        await started.Task.WaitAsync(Timeout);

        queue.Enqueue(new QueuedJob(
            "pressure", JobLane.Writer, UserInitiated: false, "forces the pause",
            async token => await Task.Delay(50, token),
            Priority: 5));

        // Disposal reaches the parked job through its own token: the paused
        // in-memory state degrades to the ordinary cancelled → re-run path.
        await queue.DisposeAsync();
        await observedCancel.Task.WaitAsync(Timeout);
    }

    [TestMethod]
    public async Task ARealBackup_PausedByAHigherPriorityRun_ResumesAndCommitsWhole()
    {
        // End to end through the capture pipeline: the pause gate is checked
        // between scan events, so a many-file source yields thousands of
        // park opportunities while the trivial high-priority job jumps in.
        using var harness = new HostHarness();
        for (var i = 0; i < 1500; i++)
        {
            harness.WriteSourceFile($"many/file-{i:d5}.txt", $"contents of file {i}");
        }

        harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(harness.StateDirectory, "vault"));
        await harness.CreateRepositoryAsync();

        await harness.SetupAsync();

        // The capture is held at its first boundary after a Packing report
        // with an archived file has gone out, until the ask has paused it, so
        // the ask cannot arrive after the capture's last boundary however late
        // this test gets to make it. The hold reads the hub's reports as a
        // console arriving mid-run is handed them, on subscribing: a report
        // is known by the next boundary, not whenever a watcher next wakes.
        ProgressHub? hub = null;
        var reached = Tcs();
        var held = 0;
        PauseGate.AtBoundary = async (gate, token) =>
        {
            if (Volatile.Read(ref held) != 0
                || hub is null
                || !await HoldsReportAsync(hub, progress => progress is { State: JobState.Packing, FilesSeen: > 0 })
                || Interlocked.Exchange(ref held, 1) != 0)
            {
                return;
            }

            reached.SetResult();
            while (!gate.IsPaused)
            {
                await Task.Delay(10, token);
            }
        };

        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = harness.ArchivesRoot,
                StateDirectory = harness.StateDirectory,
                MaxConcurrentBackupsOverride = 1,
            },
            Timeout);
        hub = runtime.Progress;

        var set = runtime.Configuration.BackupSets.Single();

        // A watcher on the progress stream: a suspension must be visible to
        // it, not only to the journal (ADR-0047 Amendment 2).
        var progressStates = new System.Collections.Concurrent.ConcurrentBag<JobProgress>();
        using var watchDone = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            await foreach (var progressEvent in runtime.Progress.WatchAsync(watchDone.Token))
            {
                progressStates.Add(progressEvent.Progress);
            }
        });

        var backup = Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: false);

        // Outrank the capture once it is held genuinely mid-scan — the
        // journal active AND at least one file archived, so the paused report
        // provably carries live counts. Archived, not counted: the counting
        // walk's tally is a meter of its own, and the capture walk's first
        // report starts again from nought, so a park landing just after it
        // re-emits a faithful zero. The park comes at the boundary the capture
        // is held at, once the ask has paused it. The incomer HOLDS its slot
        // so the suspension window is observable.
        await Task.WhenAny(reached.Task, backup).WaitAsync(Timeout);
        Assert.IsTrue(reached.Task.IsCompleted, "the backup finished before the test could preempt it");
        Assert.IsTrue(
            runtime.Jobs.Jobs.Any(job =>
                job.BackupSetId == set.Id && job.State is JobState.Scanning or JobState.Publishing),
            "the capture must be held with its journal row live");

        var highRan = Tcs();
        var releaseHigh = Tcs();
        runtime.Queue.Enqueue(new QueuedJob(
            "priority-visitor", JobLane.Writer, UserInitiated: false, "outranks the capture",
            async token =>
            {
                highRan.SetResult();
                await releaseHigh.Task.WaitAsync(token);
            },
            Priority: 50));

        await highRan.Task.WaitAsync(Timeout);
        Assert.IsFalse(
            backup.IsCompleted,
            "the high-priority job must have run while the backup was suspended, not after it");

        // The journal says Paused — a live state the run resumes out of.
        while (!runtime.Jobs.Jobs.Any(job => job.BackupSetId == set.Id && job.State == JobState.Paused))
        {
            Assert.IsFalse(backup.IsCompleted, "the backup finished before it ever reported Paused");
            await Task.Delay(10, Timeout);
        }

        // One run per set holds THROUGH the suspension: a pass ticking while
        // the run is parked reports already-running, never double-queues.
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddHours(2), Timeout);
        Assert.AreEqual(
            "already-running",
            Assert.ContainsSingle(pass.Sets.Where(outcome => outcome.SetName == set.Name)).Outcome);

        releaseHigh.SetResult();
        var outcome = await backup.WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        var final = runtime.Jobs.Jobs.Single(job => job.BackupSetId == set.Id && job.State == JobState.Complete);
        Assert.IsNotNull(final.Detail);
        Assert.AreNotEqual(
            Scheduler.Resumed, final.Detail,
            "the suspension's transient detail must not survive onto the terminal record");
        Assert.Contains("file(s)", final.Detail, StringComparison.Ordinal);

        watchDone.Cancel();
        await watcher.WaitAsync(Timeout).ContinueWith(_ => { }, TaskScheduler.Default);
        var paused = progressStates.Where(progress => progress.State == JobState.Paused).ToList();
        Assert.IsTrue(paused.Count > 0, "the suspension must reach progress watchers, not only the journal");
        Assert.IsTrue(
            paused.Any(progress => progress.FilesSeen > 0),
            "a paused report must keep the run's counts — a zeroed card would wipe the live meter");
    }

    private static TaskCompletionSource Tcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // A subscriber is handed each live job's latest report before its first
    // await, so what a fresh subscription yields at once is what has been
    // reported so far; the first read that would wait ends the look.
    private static async Task<bool> HoldsReportAsync(ProgressHub hub, Func<JobProgress, bool> matches)
    {
        using var unsubscribe = new CancellationTokenSource();
        var reports = hub.WatchAsync(unsubscribe.Token).GetAsyncEnumerator(unsubscribe.Token);
        try
        {
            while (true)
            {
                var next = reports.MoveNextAsync();
                if (!next.IsCompleted)
                {
                    await unsubscribe.CancelAsync();
                    await ((Task)next.AsTask()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    return false;
                }

                if (!next.Result)
                {
                    return false;
                }

                if (matches(reports.Current.Progress))
                {
                    return true;
                }
            }
        }
        finally
        {
            await reports.DisposeAsync();
        }
    }
}
