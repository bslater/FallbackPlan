using FallbackPlan.Cli;
using FallbackPlan.Restore;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The words a restore's outcome and its items' outcomes are said in (FR-RST-004,
/// NFR-UX-002, ADR-0031 Amendment 97): one word for each, whether the receipt
/// was kept here or listed by the service, and a direct restore's summary
/// says its outcome in the same word. An outcome no word is known for is said
/// as it was recorded.
/// </summary>
[TestClass]
public sealed class RestoreOutcomeWordsTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    [DataRow(RestoreOutcome.Complete, "complete")]
    [DataRow(RestoreOutcome.Partial, "partial")]
    [DataRow(RestoreOutcome.Failed, "failed")]
    [DataRow(RestoreOutcome.Cancelled, "cancelled")]
    public void AnOutcome_IsSaidInOneWord_HoweverItWasRecorded(RestoreOutcome outcome, string word)
    {
        Assert.AreEqual(word, RestoreReceiptReport.OutcomeWord(outcome.ToString()), "as a receipt kept here records it");
        Assert.AreEqual(word, RestoreReceiptReport.OutcomeWord(word), "as the service describes it");
    }

    [TestMethod]
    public void AnOutcomeNoWordIsKnownFor_IsSaidAsRecorded() =>
        Assert.AreEqual("rolled-back", RestoreReceiptReport.OutcomeWord("rolled-back"));

    [TestMethod]
    [DataRow("restored")]
    [DataRow("skipped")]
    [DataRow("failed")]
    [DataRow("degraded")]
    public void AnItemsOutcome_IsSaidInItsWord(string recorded) =>
        Assert.AreEqual(recorded, RestoreReceiptReport.ItemOutcomeWord(recorded));

    [TestMethod]
    public void AnItemsOutcomeNoWordIsKnownFor_IsSaidAsRecorded() =>
        Assert.AreEqual("moved", RestoreReceiptReport.ItemOutcomeWord("moved"));

    [TestMethod]
    public async Task ADirectRestore_SaysItsOutcomeInItsWord_WithWhatBecameOfItsFiles()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        Assert.AreEqual(0, (await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"))).ExitCode);
        var snapshot = (await _cli.RunAsync("snapshots")).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0].Split(' ')[0];
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var run = await _cli.RunAsync("restore", snapshot, "--output", destination);

        Assert.AreEqual(0, run.ExitCode, run.All);
        Assert.Contains(
            $"restore complete: 2 file(s) to {destination}; 0 failure(s), 0 skipped, 0 degraded{Environment.NewLine}",
            run.Output,
            StringComparison.Ordinal);
    }

    public void Dispose() => _cli.Dispose();
}
