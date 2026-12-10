using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Beside the tick that asks for a volume snapshot, the console says what
/// each of the set's roots would get, before anything is saved (FR-SNP-018,
/// ADR-0072 Amendment 8): one line per root, naming the root, its volume's
/// filesystem and mount point, and what that volume offers. Ticked, each line
/// says whether captures will be through a volume snapshot or live, and why
/// live, in the service's words; unticked, a line says only what is offered,
/// and why none is where none is. The draft it asks about says what the tick
/// shows, so ticking asks again. The summary's other settings and the
/// new-set wizard's last step both show it, and an older service's answer,
/// which reports nothing, shows nothing.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class VolumeSnapshotReportDomTests
{
    private const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";
    private const string NoHelper = "no snapshot helper is installed; captures will be live";
    private const string NotIdentified = "the volume this root is on could not be identified; captures will be live";

    private static readonly BackupRootDescriptor[] Roots = [new("/srv/db"), new("/home/me"), new("/mnt/lost")];

    [TestMethod]
    public async Task OtherSettings_Ticked_SayOfEachRootWhetherItWillBeReadThroughAVolumeSnapshot_OrLiveAndWhy()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(
            Wire.Set() with { Roots = Roots, CaptureThroughVolumeSnapshot = true },
            asked:
            [
                new RootVolumeDescriptor("/srv/db", "/srv", "btrfs", "btrfs", ThroughVolumeSnapshot: true, LiveBecause: null),
                new RootVolumeDescriptor("/home/me", "/", "ext4", null, ThroughVolumeSnapshot: false, LiveBecause: Ext4),
                new RootVolumeDescriptor("/mnt/lost", null, "unknown", null, ThroughVolumeSnapshot: false, LiveBecause: NotIdentified),
            ]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenOtherSettingsAsync(harness, context);

        var lines = page.Locator("[data-root-volume]");
        await Expect(lines).ToHaveCountAsync(3);
        await Expect(lines.Nth(0)).ToHaveTextAsync(
            "/srv/db — btrfs at /srv, which offers a Btrfs volume snapshot: captures will be through a volume snapshot.");
        await Expect(lines.Nth(1)).ToHaveTextAsync($"/home/me — ext4 at /, which offers no volume snapshot: {Ext4}.");
        await Expect(lines.Nth(2)).ToHaveTextAsync($"/mnt/lost — {NotIdentified}.");
        await Expect(page.Locator("[data-root-volume][data-live]")).ToHaveCountAsync(2);

        var asked = await harness.ReceivedAsync<ValidateSetDraftCommand>();
        Assert.IsTrue(asked.CaptureThroughVolumeSnapshot, "the draft says what the tick shows");
        CollectionAssert.AreEquivalent(new[] { "/srv/db", "/home/me", "/mnt/lost" }, asked.Roots!.ToArray());
    }

    [TestMethod]
    public async Task OtherSettings_Unticked_SayWhatEachVolumeOffers_AndTicking_AsksAgain_AndSaysWhatItWouldGive()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(
            Wire.Set() with { Roots = Roots[..2], CaptureThroughVolumeSnapshot = false },
            asked:
            [
                new RootVolumeDescriptor("/srv/db", "/srv", "btrfs", "btrfs", ThroughVolumeSnapshot: false, LiveBecause: NoHelper),
                new RootVolumeDescriptor("/home/me", "/", "ext4", null, ThroughVolumeSnapshot: false, LiveBecause: Ext4),
            ],
            notAsked:
            [
                new RootVolumeDescriptor("/srv/db", "/srv", "btrfs", "btrfs", ThroughVolumeSnapshot: null, LiveBecause: null),
                new RootVolumeDescriptor("/home/me", "/", "ext4", null, ThroughVolumeSnapshot: null, LiveBecause: Ext4),
            ]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenOtherSettingsAsync(harness, context);

        var lines = page.Locator("[data-root-volume]");
        await Expect(lines).ToHaveCountAsync(2);
        await Expect(lines.Nth(0)).ToHaveTextAsync("/srv/db — btrfs at /srv, which offers a Btrfs volume snapshot.");
        await Expect(lines.Nth(1)).ToHaveTextAsync($"/home/me — ext4 at /, which offers no volume snapshot: {Ext4}.");
        await Expect(page.Locator("[data-root-volume][data-live]")).ToHaveCountAsync(0, new() { Timeout = 1_000 });
        Assert.IsFalse((await harness.ReceivedAsync<ValidateSetDraftCommand>()).CaptureThroughVolumeSnapshot);

        await page.CheckAsync("#set-capture-volume-snapshot");

        await harness.ReceivedAsync<ValidateSetDraftCommand>(draft => draft.CaptureThroughVolumeSnapshot == true);
        await Expect(lines.Nth(0)).ToHaveTextAsync($"/srv/db — btrfs at /srv, which offers a Btrfs volume snapshot: {NoHelper}.");
        await Expect(page.Locator("[data-root-volume][data-live]")).ToHaveCountAsync(2);
    }

    [TestMethod]
    public async Task TheNewSetWizardsLastStep_ShowsWhatEachRootWouldGet_BesideTheTick()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(
            set: null,
            asked: [new RootVolumeDescriptor("/data", "/data", "btrfs", "btrfs", ThroughVolumeSnapshot: true, LiveBecause: null)],
            notAsked: [new RootVolumeDescriptor("/data", "/data", "btrfs", "btrfs", ThroughVolumeSnapshot: null, LiveBecause: null)]);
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

        var line = page.Locator("[data-root-volume]");
        await Expect(line).ToHaveTextAsync("/data — btrfs at /data, which offers a Btrfs volume snapshot.");

        await page.CheckAsync("#set-capture-volume-snapshot");

        await Expect(line).ToHaveTextAsync(
            "/data — btrfs at /data, which offers a Btrfs volume snapshot: captures will be through a volume snapshot.");
    }

    [TestMethod]
    public async Task AnOlderServicesAnswer_ReportsNothing_AndNothingIsShown()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(Wire.Set() with { CaptureThroughVolumeSnapshot = true }, asked: null);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenOtherSettingsAsync(harness, context);

        await harness.ReceivedAsync<ValidateSetDraftCommand>();
        await Expect(page.Locator("#set-capture-volume-snapshot")).ToBeCheckedAsync();
        await Expect(page.Locator("[data-root-volume]")).ToHaveCountAsync(0, new() { Timeout = 1_000 });
    }

    private static Func<ServiceCommand, ServiceResult> Service(
        BackupSetDescriptor? set,
        IReadOnlyList<RootVolumeDescriptor>? asked,
        IReadOnlyList<RootVolumeDescriptor>? notAsked = null) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListDestinationsCommand => new DestinationsResult([new("dest-1", "vault", "local-path", "/backups", null, null)]),
            ListBackupSetsCommand => new BackupSetsResult(set is null ? [] : [set]),
            BrowseFoldersCommand { Path: null } => new FolderListingResult(
                null, null, [new FolderDescriptor("data", "/data", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
            ValidateSetDraftCommand draft => new SetDraftValidationResult(
                [], [], RootVolumes: draft.CaptureThroughVolumeSnapshot == true ? asked : notAsked),
            UpsertBackupSetCommand => new ConfigurationChangeResult(["The set is saved."]),
            _ => new AcknowledgedResult(),
        };

    private static async Task<IPage> OpenOtherSettingsAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"sec-other\"]");
        return page;
    }
}
