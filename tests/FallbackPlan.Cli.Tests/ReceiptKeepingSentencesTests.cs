using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the command line says of the restore receipts a service keeps, and
/// of letting them go, read whole line by line (NFR-UX-002, ADR-0031
/// Amendment 80): that it keeps none, how many it keeps or the newest of how
/// many, a receipt that does not read, each receipt let go and how many, one
/// whose run says nothing of when it ended, and how many whose run ended
/// within the days asked stay.
/// </summary>
[TestClass]
public sealed class ReceiptKeepingSentencesTests
{
    private const string Old = "0123456789abcdef";
    private const string Young = "1123456789abcdef";
    private const string Undated = "2123456789abcdef";

    [TestMethod]
    public async Task AServiceKeepingNone_SaysSo()
    {
        var said = await ListedAsync(new RestoreReceiptsResult([], 0));

        Assert.AreEqual("No restore receipt is kept by the service.", Assert.ContainsSingle(said));
    }

    [TestMethod]
    public async Task AServiceKeepingOne_SaysWhereItsRunWroteAndHowManyItKeeps()
    {
        var said = await ListedAsync(new RestoreReceiptsResult([Receipt(Old, 1)], 1));

        CollectionAssert.Contains(said, "  written to /srv/restored");
        Assert.AreEqual("1 restore receipt kept by the service.", said[^1]);
    }

    [TestMethod]
    public async Task AServiceKeepingMoreThanItShows_SaysTheNewestOfHowMany()
    {
        var said = await ListedAsync(new RestoreReceiptsResult([Receipt(Old, 1)], 3));

        Assert.AreEqual("The newest 1 of 3 restore receipts kept by the service.", said[^1]);
    }

    [TestMethod]
    public async Task AReceiptThatDoesNotRead_SaysWhy()
    {
        var said = await ListedAsync(new RestoreReceiptsResult(
            [new RestoreReceiptDescriptor(Old, null, null, null, null, 0, 0, 0, 0, 0, Problem: "the file is cut short")], 1));

        CollectionAssert.AreEqual(
            new[] { $"{Old}  unreadable: the file is cut short", "1 restore receipt kept by the service." },
            said);
    }

    [TestMethod]
    public async Task AReceiptLetGo_IsSaid()
    {
        await using var client = new ScriptedClient(new RestoreReceiptsResult([], 0));
        using var output = new StringWriter();

        Assert.AreEqual(0, await RestoreReceiptReport.LetGoThroughServiceAsync(output, client, Old, CancellationToken.None));

        Assert.AreEqual($"let go the receipt of run {Old} the service kept", Assert.ContainsSingle(Lines(output)));
    }

    [TestMethod]
    public async Task EveryReceiptLetGo_IsSaidEach_AndHowMany()
    {
        await using var client = new ScriptedClient(new RestoreReceiptsResult([Receipt(Old, 1), Receipt(Young, 2)], 2));
        using var output = new StringWriter();

        Assert.AreEqual(0, await RestoreReceiptReport.LetGoAllThroughServiceAsync(output, client, null, CancellationToken.None));

        CollectionAssert.AreEqual(
            new[]
            {
                $"let go the receipt of run {Old} the service kept",
                $"let go the receipt of run {Young} the service kept",
                "let go 2 restore receipts the service kept",
            },
            Lines(output));
    }

    [TestMethod]
    public async Task ReceiptsLetGoByAge_SayWhichStayAndWhy()
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var client = new ScriptedClient(new RestoreReceiptsResult(
            [Receipt(Old, 1_700_000_000_000), Receipt(Young, now - 3_600_000), Receipt(Undated, null)], 3));
        using var output = new StringWriter();

        Assert.AreEqual(0, await RestoreReceiptReport.LetGoAllThroughServiceAsync(output, client, 30, CancellationToken.None));

        CollectionAssert.AreEqual(
            new[]
            {
                $"let go the receipt of run {Old} the service kept",
                $"the receipt of run {Undated} does not say when its run ended, so it stays",
                "let go 1 restore receipt the service kept",
                "1 restore receipt whose run ended within 30 days stays",
            },
            Lines(output));
    }

    private static RestoreReceiptDescriptor Receipt(string run, ulong? endedAt) =>
        new(run, "complete", endedAt, new string('e', 32), "/srv/restored", 1, 0, 0, 0, 0);

    private static async Task<string[]> ListedAsync(RestoreReceiptsResult listed)
    {
        await using var client = new ScriptedClient(listed);
        using var output = new StringWriter();
        Assert.AreEqual(0, await RestoreReceiptReport.WriteServiceKeptAsync(output, client, null, CancellationToken.None));
        return Lines(output);
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Lists <paramref name="listed"/> and lets any receipt go.</summary>
    private sealed class ScriptedClient(RestoreReceiptsResult listed) : IFallbackPlanClient
    {
        public ContractVersion ServiceContractVersion => ContractVersion.Current;

        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ServiceResult>(command is ListRestoreReceiptsCommand ? listed : new AcknowledgedResult());

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<JobProgressEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
