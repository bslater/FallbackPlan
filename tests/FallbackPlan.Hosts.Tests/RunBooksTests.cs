using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A set's next run reads a ledger that already holds what its last run
/// delivered (FR-DEST-015, ADR-0233 §3, ADR-0027 §1). The ledger can fall
/// behind in two ways. First, a run's job settles before its ship sink
/// records which destinations took the run, and a settled job lets the set's
/// next run begin. Second, a sync carries the clock of the run that queued it
/// and can finish after a later run. Either way, the next run read the
/// destination's last success as older than the last completed run, skipped
/// it as having missed a run, and, with no other destination, failed with
/// nowhere to write.
/// </summary>
[TestClass]
public sealed class RunBooksTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _holdNext;

    private CancellationToken Timeout => _timeout.Token;

    public void Dispose()
    {
        _closing.TrySetResult();
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ARunBegunWhileTheLastOneClosesItsBooks_WritesToTheDestinationTheLastOneReached()
    {
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var first = await RunAsync(handler, runtime);
        Assert.AreEqual(JobState.Complete, first.State, first.Detail);
        await WaitForAsync(() => LastSuccessAt(runtime) >= first.UpdatedAt);

        // The second run's job settles, and its books stay open. Armed before
        // it starts, because a run this small can close its books before its
        // job id is back.
        _harness.WriteSourceFile("docs/b.txt", "bravo");
        Volatile.Write(ref _holdNext, 1);
        var settled = await SettledAsync(runtime, await StartAsync(handler));
        Assert.AreEqual(JobState.Complete, settled.State, settled.Detail);

        // The third begins at once. It may not open its books before the
        // second has closed them; given time to, it would have settled.
        _harness.WriteSourceFile("docs/c.txt", "charlie");
        var third = await StartAsync(handler);
        await Task.WhenAny(SettledAsync(runtime, third), Task.Delay(TimeSpan.FromSeconds(3), Timeout));
        _closing.SetResult();

        var after = await SettledAsync(runtime, third);
        Assert.AreEqual(JobState.Complete, after.State, after.Detail);

        // Its job settles before its books close, as the first run's did.
        await WaitForAsync(() => LastSuccessAt(runtime) >= after.UpdatedAt);
        Assert.AreEqual(after.UpdatedAt, LastSuccessAt(runtime));
    }

    [TestMethod]
    public async Task ASyncAnEarlierRunQueued_FinishingAfterALaterRun_LeavesTheDestinationCurrent()
    {
        await using var runtime = await StartAsync();
        var set = runtime.Configuration.FindSet("docs")!;

        var earlier = DateTimeOffset.Now;
        Assert.AreEqual("ran", (await Scheduler.Enqueue(runtime, set, earlier, userInitiated: true)).Outcome);

        _harness.WriteSourceFile("docs/b.txt", "bravo");
        var later = After(earlier);
        Assert.AreEqual("ran", (await Scheduler.Enqueue(runtime, set, later, userInitiated: true)).Outcome);
        await WaitForAsync(() => LastSuccessAt(runtime) == (ulong)later.ToUnixTimeMilliseconds());

        // The earlier run's sync, run only now, as a busy transfer lane
        // would leave it.
        var sync = FanOut.Enqueue(runtime, set, "vault", earlier, userInitiated: true);
        Assert.IsNotNull(sync);
        await sync.WaitAsync(Timeout);

        _harness.WriteSourceFile("docs/c.txt", "charlie");
        var next = After(later);
        var outcome = await Scheduler.Enqueue(runtime, set, next, userInitiated: true);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.AreEqual((ulong)next.ToUnixTimeMilliseconds(), LastSuccessAt(runtime));
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        _harness.WriteConfiguration("daily at 02:00");
        _harness.WriteSourceFile("docs/a.txt", "alpha");
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ClosingRun = async _ =>
                {
                    if (Interlocked.Exchange(ref _holdNext, 0) == 1)
                    {
                        await _closing.Task.WaitAsync(Timeout);
                    }
                },
            },
            Timeout);
    }

    private ulong? LastSuccessAt(ServiceRuntime runtime) =>
        runtime.DestinationSync.Find(_harness.DocsSetId, "vault")?.LastSuccessAt;

    /// <summary>The clock, strictly past <paramref name="previous"/> as the ledger stamps it.</summary>
    private static DateTimeOffset After(DateTimeOffset previous)
    {
        var now = DateTimeOffset.Now;
        return now.ToUnixTimeMilliseconds() > previous.ToUnixTimeMilliseconds() ? now : previous.AddMilliseconds(1);
    }

    private async Task<JobRecord> RunAsync(ServiceCommandHandler handler, ServiceRuntime runtime) =>
        await SettledAsync(runtime, await StartAsync(handler));

    private async Task<string> StartAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<JobAcceptedResult>(
            await handler.ExecuteAsync(new RunBackupCommand("docs", Full: false), Timeout), out var accepted);
        return accepted.JobId;
    }

    private async Task<JobRecord> SettledAsync(ServiceRuntime runtime, string jobId)
    {
        JobRecord? row = null;
        await WaitForAsync(() =>
        {
            row = runtime.Jobs.Jobs.LastOrDefault(job => job.Id == jobId);
            return row is not null && JobStateStore.HasSettled(row.State);
        });
        return row!;
    }

    private async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(20, Timeout);
        }
    }
}
