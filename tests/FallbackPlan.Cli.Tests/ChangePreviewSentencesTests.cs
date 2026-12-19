using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a change preview says through the service, read whole line by line
/// (NFR-UX-002, ADR-0031 Amendment 79): what the set is compared with, how
/// many files are unchanged, each kind of change with its sample and how many
/// more there are, a kind whose names only the passphrase reveals, and how
/// many files would not read.
/// </summary>
[TestClass]
public sealed class ChangePreviewSentencesTests
{
    private static readonly string Baseline = new('b', 32);

    [TestMethod]
    public async Task APreviewAgainstABackup_SaysEachKindOfChange_AndWithholdsNamesItMayNotSay()
    {
        await using var client = new ScriptedClient(new SetChangePreviewResult(
            "docs", Baseline, 1_700_000_000_000, 40,
            New: new ChangeBucketDescriptor(3, ["a.txt", "b.txt"]),
            Updated: new ChangeBucketDescriptor(1, ["c.txt"]),
            MetadataOnly: new ChangeBucketDescriptor(0, []),
            Moved: new ChangeBucketDescriptor(0, []),
            Deleted: new ChangeBucketDescriptor(2, []),
            NoLongerIncluded: new ChangeBucketDescriptor(1, []),
            Failures: 1, SampleLimit: 2, NamesWithheld: true));

        var report = await new ServiceGateway(client, "scripted", client).PreviewSetChangesAsync("docs", 2, CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                $"set 'docs' vs snapshot {Baseline} captured 2023-11-14 22:13:20Z",
                "40 unchanged",
                "3 new",
                "  a.txt",
                "  b.txt",
                "  … and 1 more",
                "1 updated",
                "  c.txt",
                "2 deleted — named only with --passphrase-env",
                "1 no longer included by the rules — named only with --passphrase-env",
                "1 unreadable",
            },
            report.Lines.ToArray());
    }

    [TestMethod]
    public async Task APreviewOfASetNeverBackedUp_SaysSo_AndNamesWhatItMaySay()
    {
        await using var client = new ScriptedClient(new SetChangePreviewResult(
            "docs", null, null, 0,
            New: new ChangeBucketDescriptor(0, []),
            Updated: new ChangeBucketDescriptor(0, []),
            MetadataOnly: new ChangeBucketDescriptor(1, ["m.txt"]),
            Moved: new ChangeBucketDescriptor(1, ["x.txt → y.txt"]),
            Deleted: new ChangeBucketDescriptor(1, ["gone.txt"]),
            NoLongerIncluded: new ChangeBucketDescriptor(2, ["skip/a.tmp"]),
            Failures: 0, SampleLimit: 1));

        var report = await new ServiceGateway(client, "scripted", client).PreviewSetChangesAsync("docs", 1, CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                "set 'docs' has never backed up — everything below is new",
                "0 unchanged",
                "1 metadata-only",
                "  m.txt",
                "1 moved",
                "  x.txt → y.txt",
                "1 deleted",
                "  gone.txt",
                "2 no longer included by the rules",
                "  skip/a.tmp",
                "  … and 1 more",
            },
            report.Lines.ToArray());
    }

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
