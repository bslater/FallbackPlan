using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a verification and a check say, read whole through either gateway
/// (NFR-UX-002, ADR-0031 Amendment 77): how many blobs were read at what
/// level and how many failed, what sealed records could be checked only in
/// structure, each part of a check in direct mode, and the line a check ends
/// with.
/// </summary>
[TestClass]
public sealed class VerifyAndCheckSentencesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task AVerificationThroughTheService_SaysWhatItReadAndWhatWasSealed()
    {
        await using var client = new ScriptedClient(new VerificationResult(7, 1, "records", SealedRecords: 3));

        var report = await new ServiceGateway(client, "scripted", client).VerifyAsync("records", CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                "verified 7 blob(s) at level records; 1 failure(s)",
                "sealed   3 record(s) — structure verified; content verification needs a restore grant (ADR-0042). Not damage.",
            },
            report.Lines.ToArray());
    }

    [TestMethod]
    public async Task ACheckThroughTheService_NamesEachFinding_AndEndsWithHowManyProblems()
    {
        await using var client = new ScriptedClient(new CheckResult(["blob 0a is short", "journal record 4 is unparseable"]));

        var report = await new ServiceGateway(client, "scripted", client).CheckAsync("digest", CancellationToken.None);

        CollectionAssert.AreEqual(
            new[] { "finding: blob 0a is short", "finding: journal record 4 is unparseable", "check: 2 problem(s)" },
            report.Lines.ToArray());
    }

    [TestMethod]
    public async Task ACheckThroughTheServiceThatFindsNothing_SaysOk()
    {
        await using var client = new ScriptedClient(new CheckResult([]));

        var report = await new ServiceGateway(client, "scripted", client).CheckAsync("digest", CancellationToken.None);

        Assert.AreEqual("check: OK", Assert.ContainsSingle(report.Lines));
    }

    [TestMethod]
    public async Task AVerificationInDirectMode_SaysWhatItRead()
    {
        await _cli.InitAsync();

        var verify = await _cli.RunAsync("verify");

        Assert.AreEqual(0, verify.ExitCode, verify.All);
        CollectionAssert.Contains(Lines(verify.Output), "verified 0 blob(s) at level FooterAndDigest; 0 failure(s)", verify.All);
    }

    [TestMethod]
    public async Task ACheckInDirectMode_SaysWhatEachPartHolds_AndEndsOk()
    {
        await _cli.InitAsync();

        var check = await _cli.RunAsync("check");

        Assert.AreEqual(0, check.ExitCode, check.All);
        CollectionAssert.AreEqual(
            new[]
            {
                "blobs      0 verified at FooterAndDigest",
                "journal    0 record(s), 0 unparseable, 0 live intent(s); skew margin 24 h",
                "catalogue  absent (rebuildable cache — run `rebuild-index` to materialise it)",
                "check: OK",
            },
            Lines(check.Output).Where(line => !line.StartsWith("mode:", StringComparison.Ordinal)).ToArray(),
            check.All);
    }

    [TestMethod]
    public async Task ACheckInDirectMode_OfARepositoryBackedUp_CountsTheCataloguesFindings()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        var backup = await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Assert.AreEqual(0, backup.ExitCode, backup.All);

        var check = await _cli.RunAsync("check");

        Assert.AreEqual(0, check.ExitCode, check.All);
        CollectionAssert.Contains(Lines(check.Output), "catalogue  0 damage finding(s)", check.All);
    }

    private static string[] Lines(string output) =>
        output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Answers every request with <paramref name="answer"/>.</summary>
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
