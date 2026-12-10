using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The console lets a set ask that its backups capture through a volume
/// snapshot, and says why a set's last backup read live (FR-SNP-018, ADR-0072
/// Amendment 7). The setting is a tick among a set's other settings, off for
/// a new set, with a line saying what it does and that it needs the snapshot
/// helper. The set's summary says it where it is made. An edit always sends
/// what it shows, never the silence that keeps whatever stands, and the
/// new-set wizard's last step takes it. A set's card on the overview gives
/// each reason its last backup read live, and says nothing where it gave
/// none.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class VolumeSnapshotDomTests
{
    private const string NoHelper = "no snapshot helper is installed; captures will be live";

    private static DestinationDescriptor Vault =>
        new("dest-1", "vault", "local-path", "/backups", null, null);

    [TestMethod]
    public async Task AnExistingSet_ItsOtherSettingsTickIt_AndTheSummarySaysSo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set() with { CaptureThroughVolumeSnapshot = false }]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);
        await Expect(page.Locator("#set-summary")).Not.ToContainTextAsync("volume snapshot");

        await page.ClickAsync("[data-action=\"sec-other\"]");
        await Expect(page.Locator("#set-capture-volume-snapshot")).Not.ToBeCheckedAsync();
        await page.CheckAsync("#set-capture-volume-snapshot");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await Expect(page.Locator("#set-summary")).ToContainTextAsync("captured through a volume snapshot");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.IsTrue(upsert.Set.CaptureThroughVolumeSnapshot);
    }

    [TestMethod]
    public async Task AnExistingSetThatAsks_Unticked_SendsFalse()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set() with { CaptureThroughVolumeSnapshot = true }]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);
        await Expect(page.Locator("#set-summary")).ToContainTextAsync("captured through a volume snapshot");

        await page.ClickAsync("[data-action=\"sec-other\"]");
        await Expect(page.Locator("#set-capture-volume-snapshot")).ToBeCheckedAsync();
        await page.UncheckAsync("#set-capture-volume-snapshot");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await Expect(page.Locator("#set-summary")).Not.ToContainTextAsync("volume snapshot");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.IsFalse(upsert.Set.CaptureThroughVolumeSnapshot);
    }

    [TestMethod]
    public async Task TheTick_SaysWhatItDoes_AndThatItNeedsTheSnapshotHelper()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set()]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);

        await page.ClickAsync("[data-action=\"sec-other\"]");

        await Expect(page.Locator("[data-volume-snapshot-help]")).ToHaveTextAsync(
            "Ticked, backups read this set's folders through a volume snapshot, so a file written during a backup is "
            + "captured as one moment; this needs the snapshot helper running, and where none can be taken a backup "
            + "reads the folders live and says why.");
        await Expect(page.Locator("label:has(#set-capture-volume-snapshot)")).ToContainTextAsync(
            "capture through a volume snapshot");
    }

    [TestMethod]
    public async Task AnEditThatLeavesTheSettingAlone_SendsWhatTheSetHas()
    {
        // The editor shows the setting, so it says what it shows: a rename
        // carries the set's own, true or false, never the silence of null.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets:
        [
            Wire.Set() with { CaptureThroughVolumeSnapshot = true },
            Wire.Set("photos", new string('b', 32)),
        ]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);
        await page.ClickAsync("[data-action=\"sec-name\"]");
        await page.FillAsync("#set-name", "documents");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        Assert.IsTrue((await harness.ReceivedAsync<UpsertBackupSetCommand>()).Set.CaptureThroughVolumeSnapshot);

        var photos = await OpenSummaryAsync(harness, context, "photos");
        await photos.ClickAsync("[data-action=\"sec-name\"]");
        await photos.FillAsync("#set-name", "pictures");
        await photos.ClickAsync("[data-action=\"sec-save\"]");
        await photos.ClickAsync("[data-action=\"set-confirm-all\"]");
        var renamed = await harness.ReceivedAsync<UpsertBackupSetCommand>(upsert => upsert.Set.Name == "pictures");
        Assert.IsFalse(renamed.Set.CaptureThroughVolumeSnapshot, "a set that names none does not ask, and says so");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TheNewSetWizard_OffersItUnticked_AndTakesItOnItsLastStep(bool tick)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        await page.FillAsync("#set-name", "docs");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");

        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "other");
        await Expect(page.Locator("#set-capture-volume-snapshot")).Not.ToBeCheckedAsync();
        if (tick)
        {
            await page.CheckAsync("#set-capture-volume-snapshot");
        }

        await page.ClickAsync("[data-action=\"wiz-create\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.AreEqual(tick, upsert.Set.CaptureThroughVolumeSnapshot, "a new set sends what the tick shows, off unless ticked");
    }

    [TestMethod]
    public async Task Overview_ASetsCard_SaysWhyItsLastBackupReadLive_AndOneThatGaveNoReasonSaysNothing()
    {
        const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], CapturesThroughVolumeSnapshot: true, ReadLiveBecause: [NoHelper, Ext4]),
                    new BackupSetStatusDescriptor(
                        "photos", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], CapturesThroughVolumeSnapshot: true),
                ],
                (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var docs = page.Locator("details.set[data-set=\"docs\"]");
        await docs.Locator("summary").ClickAsync();
        var lines = docs.Locator("[data-read-live]");
        await Expect(lines).ToHaveCountAsync(2);
        await Expect(lines.Nth(0)).ToHaveTextAsync(
            $"The last backup read live rather than through a volume snapshot: {NoHelper}.");
        await Expect(lines.Nth(1)).ToHaveTextAsync(
            $"The last backup read live rather than through a volume snapshot: {Ext4}.");

        var photos = page.Locator("details.set[data-set=\"photos\"]");
        await photos.Locator("summary").ClickAsync();
        await Expect(photos.Locator("[data-read-live]")).ToHaveCountAsync(0);
    }

    private static Func<ServiceCommand, ServiceResult> Service(IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListDestinationsCommand => new DestinationsResult([Vault]),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? []),
            BrowseFoldersCommand { Path: null } => new FolderListingResult(
                null, null, [new FolderDescriptor("data", "/data", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            UpsertBackupSetCommand => new ConfigurationChangeResult(["The set is saved."]),
            _ => new AcknowledgedResult(),
        };

    private static async Task<IPage> OpenSummaryAsync(DomHarness harness, IBrowserContext context, string name = "docs")
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync($"[data-action=\"cfg-edit-set\"][data-name=\"{name}\"]");
        await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
        return page;
    }
}
