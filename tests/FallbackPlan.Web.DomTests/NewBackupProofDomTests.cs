using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Where a destination's proof of new backups stands, on its card on the
/// overview (FR-VER-003, contract 1.91, ADR-0199 Amendment 2): the backup it
/// was last proven through, and a proof under way said as progress, how many
/// of the backup's blobs are proven of how many it needs. A destination the
/// service reports no proof for draws no row, never one proven through
/// nothing. A drill's stated limit that its backup was not yet proven
/// there is drawn beside the files it restored, never as sealed content
/// (ADR-0199 Amendment 8). A proof under way says at least how many more
/// passes it needs (contract 1.95, ADR-0199 Amendment 14); a failed one says
/// none. From contract 1.116 the row says whether a drill's limit is the
/// sealed content, whatever language it is in, and the console reads the
/// limit's words only where the row does not say (FR-DRL-002, ADR-0054
/// Amendment 13).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class NewBackupProofDomTests
{
    private const string Earlier = "0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a";
    private const string Newest = "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b";

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task AProofUnderWay_IsDrawnAsProgress_BesideTheBackupProvenBeforeIt()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 3, BlobsLeft: 7));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("Proven backup", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(vault.GetByText("checking the backup of", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("3 of 10 blobs proven", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("proven before it", new() { Exact = false })).ToBeVisibleAsync();

        var cloud = page.Locator("details.dest[data-dest=\"docs|cloud\"]");
        await cloud.Locator("> summary").ClickAsync();
        await Expect(cloud.GetByText("Failure domain")).ToBeVisibleAsync();
        await Expect(cloud.GetByText("Proven backup", new() { Exact = true })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AProofUnderWay_SaysAtLeastHowManyMorePassesItNeeds()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 3, BlobsLeft: 7, PassesLeft: 4));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 of 10 blobs proven · at least 4 more passes", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task AProofOnePassFromItsEnd_SaysOneMorePass()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 8, BlobsLeft: 2, PassesLeft: 1));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("8 of 10 blobs proven · at least 1 more pass ·", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(null)]
    public async Task AProofWithNoPassesToCount_SaysNoneRatherThanZero(int? passes)
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 10, BlobsLeft: 0, PassesLeft: passes));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("10 of 10 blobs proven", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("more pass", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AFailedProof_SaysNoPassesLeft()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 3, BlobsLeft: 7, FailedBlob: "blobs/data/ab/cd", PassesLeft: 4));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.Locator("b.bad", new() { HasText = "failed its check" })).ToBeVisibleAsync();
        await Expect(vault.GetByText("more pass", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task ADestinationProvenThroughABackup_SaysWhich_AndThatNothingIsBeingChecked()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("Proven backup", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(vault.GetByText("the backup of", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("checking", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AFailedProof_IsDrawnAsAFailure_NamingTheBlob_BesideWhatStillStands()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000,
            BlobsProven: 3, BlobsLeft: 7, FailedBlob: "blobs/data/ab/cd"));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.Locator("b.bad", new() { HasText = "failed its check" })).ToBeVisibleAsync();
        await Expect(vault.GetByText("blobs/data/ab/cd did not prove", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("proven before it", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("checking the backup of", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AFirstProofUnderWay_SaysNoBackupIsProvenThereYet()
    {
        await using var harness = await StartAsync(new NewBackupProofDescriptor(
            null, null, ProvingSnapshotId: Newest, ProvingCapturedAt: NowMs - 3_600_000, BlobsProven: 0, BlobsLeft: 12));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("0 of 12 blobs proven", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("no backup proven here yet", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ADrillThatStatesItsBackupWasNotYetProven_IsDrawnAsTheFilesItRestored_NeverAsSealedContent()
    {
        // ADR-0199 Amendment 8: the drill's stated limit is drawn as its own
        // words beside what the drill did. Only a write-only set's drill
        // proves to the sealed content, and only it is called that.
        const string NotYetProven = "The backup drilled, the backup of 2026-11-21 09:00 UTC (0b0b0b0b), was not yet proven here: "
            + "its check had proven 3 of 10 blobs; the newest backup proven here was the backup of 2026-11-20 14:03 UTC (0a0a0a0a).";
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000, ProvingSnapshotId: Newest, BlobsProven: 3, BlobsLeft: 7),
            drill: (3, NotYetProven));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) restored", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("was not yet proven here", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("sealed content", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AWriteOnlySetsDrill_IsStillDrawnAsProvedToTheSealedContent()
    {
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000),
            drill: (3, "content sealed: this set is write-only, so the service could prove the road back only as far as the sealed content."));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) proved to the sealed content", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ADrillTheRowCallsSealed_InAnotherLanguage_IsDrawnAsProvedToTheSealedContent()
    {
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000),
            drill: (3, "contenu scellé : cet ensemble est en écriture seule."), contentSealed: true);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) proved to the sealed content", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ADrillTheRowCallsOtherwise_WhoseWordsOpenAsSealed_IsDrawnAsTheFilesItRestored()
    {
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000),
            drill: (3, "content sealed: words that happen to open this way."), contentSealed: false);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) restored", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText("proved to the sealed content", new() { Exact = false })).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task ADrillsRead_IsSaidBesideTheFilesItProved_AndNothingWhereTheRowKeptNone()
    {
        // ADR-0054 Amendment 8: the pair's row says what its last drill read,
        // in the console's byte units.
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000),
            drill: (3, "content sealed: this set is write-only, so the service could prove the road back only as far as the sealed content."),
            drillReadBytes: 1_863);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) proved to the sealed content, read 1.8 KiB", new() { Exact = false })).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ADrillWhoseRowKeptNoRead_SaysOnlyWhatItProved()
    {
        await using var harness = await StartAsync(
            new NewBackupProofDescriptor(Earlier, NowMs - 86_400_000),
            drill: (3, "content sealed: this set is write-only, so the service could prove the road back only as far as the sealed content."));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
        await vault.Locator("> summary").ClickAsync();
        await Expect(vault.GetByText("3 file(s) proved to the sealed content", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(vault.GetByText(", read ", new() { Exact = false })).ToHaveCountAsync(0);
    }

    private static async Task<DomHarness> StartAsync(
        NewBackupProofDescriptor proof, (int Files, string Limit)? drill = null, long? drillReadBytes = null, bool? contentSealed = null)
    {
        var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", NowMs, null, "independent", "verified",
                                FilesHeld: 400, FilesTotal: 400, HoldsNewest: true, NewBackupProof: proof,
                                DrilledAt: drill is null ? null : NowMs - 60_000, DrillFiles: drill?.Files ?? 0,
                                DrillLimit: drill?.Limit, DrillReadBytes: drillReadBytes, DrillContentSealed: contentSealed),
                            new DestinationStatusDescriptor(
                                "cloud", "s3", "in-sync", NowMs, null, "offsite", "verified",
                                FilesHeld: 400, FilesTotal: 400, HoldsNewest: true),
                        ]),
                ],
                NowMs,
                []),
            ListJobsCommand => new JobsResult([]),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };

        return harness;
    }

    private static async Task<Microsoft.Playwright.IPage> OpenAsync(
        Microsoft.Playwright.IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs")).ToBeVisibleAsync();
        return page;
    }
}
