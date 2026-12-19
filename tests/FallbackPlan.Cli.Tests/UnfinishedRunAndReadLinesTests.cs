using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a restore run left unfinished is listed as, and how many bytes a
/// restore says it read, read whole (NFR-UX-002, ADR-0031 Amendment 92): a run
/// is named with its snapshot and set, where it lands and how, when it began
/// and what its parts hold, each in a clause of its own; the bytes read are a
/// line of their own through either gateway.
/// </summary>
[TestClass]
public sealed partial class UnfinishedRunAndReadLinesTests : IDisposable
{
    private const string Run = "0123456789abcdef";
    private const ulong BeganAt = 1_793_097_600_000;
    private static readonly string SnapshotId = new('e', 32);
    private readonly CliHarness _cli = new();

    [TestMethod]
    public async Task ARunOfASet_ToAFolder_InPlace_WithAPolicy_AndHoldingParts_IsSaidWhole()
    {
        var line = await ListedAsync(new RestoreRunDescriptor(
            Run, SnapshotId, "docs", "/srv/restored", BeganAt, Existing: "rename", InPlace: true, Held: 2_097_152));

        Assert.AreEqual(
            $"{Run}  snapshot {SnapshotId} of set 'docs' to /srv/restored, in place, rename where a file is in the way, "
            + "begun 2026-10-27 10:40 UTC, holding 2097152 bytes (2.0 MiB) it had assembled",
            line);
    }

    [TestMethod]
    public async Task ARunOfNoSet_ToWhereItsFilesCameFrom_IsSaidWhole()
    {
        var line = await ListedAsync(new RestoreRunDescriptor(Run, SnapshotId, null, null, BeganAt, Target: "original"));

        Assert.AreEqual($"{Run}  snapshot {SnapshotId} to where its files came from, begun 2026-10-27 10:40 UTC", line);
    }

    [TestMethod]
    public async Task ARunOfASet_ToAFolder_HoldingNothing_SaysOnlyWhereAndWhen()
    {
        var line = await ListedAsync(new RestoreRunDescriptor(Run, SnapshotId, "docs", "/srv/restored", BeganAt));

        Assert.AreEqual($"{Run}  snapshot {SnapshotId} of set 'docs' to /srv/restored, begun 2026-10-27 10:40 UTC", line);
    }

    [TestMethod]
    public async Task ADirectRestore_SaysHowManyBytesItRead_InALineOfItsOwn()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        Assert.AreEqual(0, (await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"))).ExitCode);
        var snapshots = await _cli.RunAsync("snapshots");
        var snapshot = snapshots.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var run = await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "restored"));

        Assert.AreEqual(0, run.ExitCode, run.All);
        var read = Assert.ContainsSingle(
            run.Output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("read", StringComparison.Ordinal)));
        Assert.MatchesRegex(ReadLine(), read);
    }

    public void Dispose() => _cli.Dispose();

    [GeneratedRegex(@"^read: [1-9][0-9]* byte\(s\)$")]
    private static partial Regex ReadLine();

    /// <summary>The line the runs listing gives the one run the service names.</summary>
    private static async Task<string> ListedAsync(RestoreRunDescriptor run)
    {
        await using var client = new ScriptedClient(new RestoreRunsResult([run]));
        var gateway = new ServiceGateway(client, "scripted", client);

        var report = await gateway.RestoreRunsAsync(CancellationToken.None);

        Assert.IsTrue(report.Ok, string.Join(" | ", report.Lines));
        return Assert.ContainsSingle(report.Lines.Where(line => line.StartsWith(Run, StringComparison.Ordinal)));
    }

    private sealed class ScriptedClient(ServiceResult answer) : IFallbackPlanClient
    {
        public ContractVersion ServiceContractVersion => ContractVersion.Current;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult(answer);

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<JobProgressEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
