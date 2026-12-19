using FallbackPlan.Api;
using FallbackPlan.Cli;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a backup's report says, read whole through either gateway
/// (NFR-UX-002, ADR-0031 Amendment 78): through the service, the job, the
/// snapshot it committed or that it committed none, its state and the
/// service's detail; in direct mode, the snapshot, its files and new data
/// blobs, the snapshot it built on, and its status.
/// </summary>
[TestClass]
public sealed class BackupReportSentencesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task ABackupThroughTheService_SaysItsJobSnapshotStateAndDetail()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = new ScriptedClient(JobState.Complete, new string('f', 32), "3 file(s), 0 unchanged");

        var report = await new ServiceGateway(client, "scripted", client).RunBackupAsync(new BackupRequest { SetName = "docs" }, timeout.Token);

        CollectionAssert.AreEqual(
            new[]
            {
                "job            job-1",
                $"snapshot id    {new string('f', 32)}",
                "status         complete",
                "detail         3 file(s), 0 unchanged",
            },
            report.Lines.ToArray());
    }

    [TestMethod]
    public async Task ABackupThroughTheServiceThatCommittedNothing_SaysSo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = new ScriptedClient(JobState.FailedPermanent, null, null);

        var report = await new ServiceGateway(client, "scripted", client).RunBackupAsync(new BackupRequest { SetName = "docs" }, timeout.Token);

        CollectionAssert.AreEqual(
            new[]
            {
                "job            job-1",
                "snapshot id    (none committed)",
                "status         FAILED — needs intervention; it will not be retried",
            },
            report.Lines.ToArray());
    }

    [TestMethod]
    public async Task ABackupInDirectMode_SaysItsSnapshotFilesAndBlobs_AndWhatItBuiltOn()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/two.txt", "second");
        var root = Path.Combine(_cli.WorkPath, "tree");

        var first = await _cli.RunAsync("backup", root);
        Assert.AreEqual(0, first.ExitCode, first.All);
        var firstLines = Lines(first.Output);
        var snapshot = Assert.ContainsSingle(firstLines.Where(line => line.StartsWith("snapshot id    ", StringComparison.Ordinal)))["snapshot id    ".Length..];
        CollectionAssert.Contains(firstLines, "files          2 (0 unchanged, 0 failed)", first.All);
        CollectionAssert.Contains(firstLines, "status         complete", first.All);

        var second = await _cli.RunAsync("backup", root);

        Assert.AreEqual(0, second.ExitCode, second.All);
        var secondLines = Lines(second.Output);
        CollectionAssert.Contains(secondLines, "files          2 (2 unchanged, 0 failed)", second.All);
        CollectionAssert.Contains(secondLines, "data blobs     0 new", second.All);
        CollectionAssert.Contains(secondLines, $"incremental    against {snapshot}", second.All);
    }

    private static string[] Lines(string output) =>
        output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Answers run_backup with a job id and every list_jobs with that job, settled.</summary>
    private sealed class ScriptedClient(JobState state, string? snapshotId, string? detail) : IFallbackPlanClient
    {
        public ContractVersion ServiceContractVersion => ContractVersion.Current;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ServiceResult>(command is RunBackupCommand
                ? new JobAcceptedResult("job-1")
                : new JobsResult([new JobDescriptor("job-1", new string('a', 32), state, 1, 2, snapshotId, detail)]));

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<JobProgressEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
