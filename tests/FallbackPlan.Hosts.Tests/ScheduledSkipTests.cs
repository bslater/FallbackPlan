using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A scheduled run whose set can reach none of its destinations is skipped
/// over, not failed (ADR-0233 §3). It is recorded as skipped, naming each
/// destination and why it could not be reached; it reads nothing from the
/// source and raises no failure; and the set's next scheduled time tries
/// again, not the next pass. A run a person asks for, the pass
/// <c>agent run --once</c> starts among them, is still refused. Establishes
/// FR-DEST-015's skipped run.
/// </summary>
[TestClass]
public sealed class ScheduledSkipTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string VaultA => Path.Combine(_harness.WorkPath, "vault-a");

    private string VaultB => Path.Combine(_harness.WorkPath, "vault-b");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AScheduledRun_ReachingNoDestination_IsSkipped_NamingEachAndWhy()
    {
        WriteConfiguration(vaultBToo: true);
        _harness.WriteSourceFile("docs/report.txt", "nowhere to go");
        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var row = Assert.ContainsSingle(pass.Sets);
        Assert.AreEqual("skipped", row.Outcome, row.Detail);
        Assert.AreEqual((0, 1), (pass.Failed, pass.Skipped));

        var job = Assert.ContainsSingle(runtime.Jobs.Jobs);
        Assert.AreEqual(JobState.Skipped, job.State, job.Detail);
        Assert.IsNull(job.SnapshotId);
        Assert.Contains("'vault-a'", job.Detail!, StringComparison.Ordinal);
        Assert.Contains("'vault-b'", job.Detail!, StringComparison.Ordinal);
        Assert.Contains("does not exist", job.Detail!, StringComparison.Ordinal);
        Assert.AreEqual(job.Detail, row.Detail);
    }

    [TestMethod]
    public async Task ASkippedRun_ReadsNothingFromTheSource_AndLeavesEachDestinationUnavailable()
    {
        WriteConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "nowhere to go");
        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var job = Assert.ContainsSingle(runtime.Jobs.Jobs);
        Assert.AreEqual(JobState.Skipped, job.State, job.Detail);
        Assert.IsTrue(job.Stats is null || job.Stats.FilesSeen == 0, "a skipped run read the source");
        Assert.AreEqual(
            DestinationSyncState.Unavailable,
            runtime.DestinationSync.Find(_harness.DocsSetId, "vault-a")?.State);
    }

    [TestMethod]
    public async Task ASkippedRun_IsNotReplayedAsLive_ToAWatcherArrivingAfterIt()
    {
        // The run reported itself scanning before it found nowhere to write;
        // the skip must settle that, or a console connecting afterwards would
        // show a meter for a run that is over.
        WriteConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "nowhere to go");
        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        var job = Assert.ContainsSingle(runtime.Jobs.Jobs);
        Assert.AreEqual(JobState.Skipped, job.State, job.Detail);

        // What a watcher is handed on arrival is written before the watch
        // returns, so a short wait after it reads all of it.
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(Timeout);
        var replayed = new List<string>();
        var events = runtime.Progress.WatchAsync(watching.Token);
        watching.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            await foreach (var progressEvent in events)
            {
                replayed.Add($"{progressEvent.Progress.JobId} {progressEvent.Progress.State}");
            }
        }
        catch (OperationCanceledException) when (!Timeout.IsCancellationRequested)
        {
        }

        Assert.IsEmpty(replayed, string.Join("; ", replayed));
    }

    [TestMethod]
    public async Task ASkippedRun_TriesAgainAtTheSetsNextScheduledTime_NotAtTheNextPass()
    {
        WriteConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "worth keeping");
        await using var runtime = await StartAsync();
        var start = DateTimeOffset.Now;

        var skipped = await Scheduler.RunPassAsync(runtime, start, Timeout);
        await skipped.Transfers.WaitAsync(Timeout);
        Assert.AreEqual("skipped", Assert.ContainsSingle(skipped.Sets).Outcome);

        // The destination is back, but the skip stands for this hour's run.
        Directory.CreateDirectory(VaultA);
        var soon = await Scheduler.RunPassAsync(runtime, start.AddMinutes(5), Timeout);
        await soon.Transfers.WaitAsync(Timeout);
        Assert.AreEqual("not-due", Assert.ContainsSingle(soon.Sets).Outcome);

        var next = await Scheduler.RunPassAsync(runtime, start.AddHours(1).AddMinutes(1), Timeout);
        await next.Transfers.WaitAsync(Timeout);
        var row = Assert.ContainsSingle(next.Sets);
        Assert.AreEqual("ran", row.Outcome, row.Detail);
    }

    [TestMethod]
    public async Task APassAPersonStarted_ReachingNoDestination_IsStillRefused()
    {
        // `agent run --once` is a person at a terminal (ADR-0029 §4), and a
        // person who asked is told: the run fails as it did before ADR-0233.
        WriteConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "nowhere to go");
        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout, userInitiated: true);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.AreEqual("failed", Assert.ContainsSingle(pass.Sets).Outcome);
        Assert.AreEqual(1, pass.Failed);
        Assert.AreEqual(JobState.FailedRecoverable, Assert.ContainsSingle(runtime.Jobs.Jobs).State);
    }

    [TestMethod]
    public async Task ASkippedRun_LeavesTheSetFreeForAPersonsRun()
    {
        WriteConfiguration(vaultBToo: false);
        _harness.WriteSourceFile("docs/report.txt", "worth keeping");
        await using var runtime = await StartAsync();

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        Assert.AreEqual("skipped", Assert.ContainsSingle(pass.Sets).Outcome);

        Directory.CreateDirectory(VaultA);
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private void WriteConfiguration(bool vaultBToo)
    {
        List<DestinationConfiguration> destinations =
        [
            new()
            {
                Id = new string('1', 32), Name = "vault-a", Kind = DestinationKind.LocalPath, Path = VaultA,
            },
        ];
        List<SetDestinationReference> references = [new() { Ref = "vault-a" }];
        if (vaultBToo)
        {
            destinations.Add(new()
            {
                Id = new string('2', 32), Name = "vault-b", Kind = DestinationKind.LocalPath, Path = VaultB,
            });
            references.Add(new() { Ref = "vault-b" });
        }

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = destinations,
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = references,
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vaults are
                // told apart by name.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
