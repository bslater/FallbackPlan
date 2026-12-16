using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The seventh rule of NFR-UX-001's automated audit, WCAG 2.2's reflow
/// (1.4.10): in a window 320 CSS pixels wide, what 1 280 pixels shows at four
/// times the size, nothing in the console needs scrolling across, apart from
/// a table in a box of its own, and nothing is cut off at an edge (ADR-0036
/// Amendment 7). The restore wizard is walked from its passphrase to its
/// result (ADR-0036 Amendment 46). This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ReflowDomTests
{
    private const int Width = 320;

    private const int Height = 640;

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_FitsAWindow320PixelsWide()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);

        var unfit = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task EveryView_FitsAWindow320PixelsWide_UnderTheBannerSayingTheServiceStoppedAnswering()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        harness.Clients.Unreachable = true;
        await Expect(page.Locator("#stale-banner")).ToBeVisibleAsync();

        var unfit = (await Reflow.UnfitAsync(page)).ToList();
        var banner = await page.Locator("#stale-banner").BoundingBoxAsync();
        var bar = await page.Locator(".topbar").BoundingBoxAsync();
        await page.EvaluateAsync("() => window.scrollTo(0, document.scrollingElement.scrollHeight)");
        var scrolledBanner = await page.Locator("#stale-banner").BoundingBoxAsync();

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
        Assert.IsNotNull(banner);
        Assert.IsNotNull(bar);
        Assert.IsNotNull(scrolledBanner);
        Assert.AreEqual(bar.Y + bar.Height, scrolledBanner.Y, 1, "the banner stays just below the top bar as the page scrolls");
    }

    [TestMethod]
    public async Task TheNewSetWizard_FitsAWindow320PixelsWide_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var unfit = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await Expect(step).ToContainTextAsync("data");
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task TheRestoreWizard_FitsAWindow320PixelsWide_AtEveryScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);

        var unfit = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
            unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"{screen}: {found}")));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task AnExistingSetsSettings_AndSchedule_FitAWindow320PixelsWide()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        var unfit = (await Reflow.UnfitAsync(page)).Select(found => $"settings: {found}").ToList();

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"schedule: {found}"));

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task ASnapshotsListing_FitsAWindow320PixelsWide()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#snapshots'");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();
        var unfit = (await Reflow.UnfitAsync(page)).Select(found => $"passphrase: {found}").ToList();

        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("notes.txt");
        unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"listing: {found}"));

        await dialog.Locator("[data-action=\"browse-to\"][data-path=\"photos\"]").ClickAsync();
        await Expect(dialog).ToContainTextAsync("beach.jpg");
        unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"folder: {found}"));

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task ARunsDetails_FitAWindow320PixelsWide()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#jobs'");
        await page.ClickAsync("#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToContainTextAsync("what this run did");

        var unfit = await Reflow.UnfitAsync(page);

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task TheOverview_FitsAWindow320PixelsWide_WhileARunIsUnderWay()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        harness.Clients.Client.Emit(new JobProgress(
            "job-1", JobState.Packing, FilesSeen: 90, FilesDone: 90, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 90, BytesStored: 90, TotalFiles: 100, TotalBytes: 100));
        await Expect(page.Locator("#view-overview .set-live .detail")).ToContainTextAsync("90 of 100 files");

        var unfit = await Reflow.UnfitAsync(page);
        var row = await page.Locator("#view-overview .set-live").BoundingBoxAsync();
        var meter = await page.Locator("#view-overview .set-live .meter").BoundingBoxAsync();

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
        Assert.IsNotNull(row);
        Assert.IsNotNull(meter);
        Assert.IsGreaterThanOrEqualTo(row.Width / 2, meter.Width, "the meter keeps at least half its row, its caption giving way beneath it");
    }

    [TestMethod]
    public async Task TheFolderPicker_FitsAWindow320PixelsWide()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        var unfit = (await Reflow.UnfitAsync(page)).Select(found => $"destination: {found}").ToList();
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"picker: {found}"));

        await picker.Locator("[data-action=\"picker-to\"][data-path=\"/data\"]").ClickAsync();
        await Expect(picker).ToContainTextAsync("docs");
        unfit.AddRange((await Reflow.UnfitAsync(page)).Select(found => $"picker folder: {found}"));

        Assert.IsEmpty(unfit, string.Join(Environment.NewLine, unfit));
    }

    [TestMethod]
    public async Task TheCheck_FindsWhatDoesNotFit_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);

        // The samples sit below every view, which the page re-renders as it
        // polls, and are styled through the object model, as the page's policy
        // refuses style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const make = (tag, id, style, text) => {
                const element = document.createElement(tag);
                if (id) element.id = id;
                Object.assign(element.style, style);
                if (text !== undefined) element.textContent = text;
                return element;
              };
              const button = (id, width) => {
                const element = make("button", id, { display: "block", width, height: "30px", padding: "0", margin: "0", whiteSpace: "nowrap" }, "go");
                element.type = "button";
                return element;
              };
              const clip = (id, ...content) => {
                const element = make("div", id, { width: "100px", overflow: "hidden" });
                element.append(...content);
                return element;
              };
              const scroller = (id, content) => {
                const element = make("div", id, { width: "200px", overflowX: "auto" });
                element.append(content);
                return element;
              };
              const table = make("table", null, { width: "400px" });
              table.append(make("tr", null, {}));
              table.rows[0].append(make("td", null, {}, "a cell of a wide table"));
              const fixed = button("probe-fixed", "80px");
              Object.assign(fixed.style, { position: "fixed", left: "280px", top: "0" });
              const fixedInBox = button("probe-fixed-in-box", "150px");
              Object.assign(fixedInBox.style, { position: "fixed", left: "100px", top: "40px" });
              const probes = make("div", "probes", { width: "300px" });
              probes.append(
                // Inside the box that cuts it off: fits.
                clip("probe-fits-box", button("probe-fits", "80px")),
                // Wider than the box that cuts it off: reported.
                clip("probe-cut-box", button("probe-cut", "150px")),
                // A box that scrolls across, holding no table: reported.
                scroller("probe-scroller", make("div", null, { width: "400px" }, "words in a wide box")),
                // A box that scrolls its own words across: reported.
                make("div", "probe-own-scroller", { width: "200px", overflowX: "auto", whiteSpace: "nowrap" },
                  "words of its own that run on well past the edge of the box that holds them"),
                // A box that scrolls across holding a table: the criterion's exception.
                scroller("probe-table-scroller", table),
                // Held past the window's edge where scrolling cannot reach it: reported,
                // though the page does not scroll across.
                fixed,
                // Fixed to the window inside a box that cuts its content off, and
                // past that box but not the window: the box does not hold it, so
                // it fits.
                clip("probe-fixed-in-box-holder", fixedInBox));
              document.body.append(probes);
            }
            """);

        static List<string> Probes(IEnumerable<string> found) =>
            [.. found.Where(line => line.Contains("#probe", StringComparison.Ordinal))];

        var found = await Reflow.UnfitAsync(page);
        var probes = Probes(found);
        Assert.HasCount(4, probes, string.Join(Environment.NewLine, found));
        Assert.StartsWith("scrolls across | ", Assert.ContainsSingle(probes.Where(line => line.EndsWith("#probe-own-scroller", StringComparison.Ordinal))));
        var scrolls = Assert.ContainsSingle(probes.Where(line => line.EndsWith("#probe-scroller", StringComparison.Ordinal)));
        Assert.AreEqual("scrolls across | 400 wide in 200", scrolls[..scrolls.LastIndexOf(" | ", StringComparison.Ordinal)]);
        var cut = Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-cut |", StringComparison.Ordinal)));
        Assert.StartsWith("cut off | reaches ", cut);
        var fixedPast = Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-fixed |", StringComparison.Ordinal)));
        Assert.StartsWith("cut off | reaches 360 past 320 | ", fixedPast);
        Assert.IsFalse(found.Any(line => line.StartsWith("the page scrolls across", StringComparison.Ordinal)), string.Join(Environment.NewLine, found));

        // Behind an open modal dialog, nothing is judged one by one.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.id = "probe-modal";
              modal.textContent = "a dialog that fits";
              document.body.append(modal);
              modal.showModal();
            }
            """);
        Assert.IsEmpty(Probes(await Reflow.UnfitAsync(page)));
        await page.EvaluateAsync("() => document.getElementById('probe-modal').remove()");

        // Wider than the window: the page scrolls across.
        await page.EvaluateAsync(
            """
            () => {
              const wide = document.createElement("div");
              wide.id = "probe-wide";
              wide.style.width = "400px";
              wide.style.height = "1px";
              document.body.append(wide);
            }
            """);
        var page400 = await Reflow.UnfitAsync(page);
        Assert.Contains(
            line => line.StartsWith("the page scrolls across | ", StringComparison.Ordinal)
                && line.EndsWith(" wide in a window 320 wide", StringComparison.Ordinal),
            page400,
            string.Join(Environment.NewLine, page400));
    }

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool expectSet = true)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        if (expectSet)
        {
            await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        }
        else
        {
            await Expect(page.Locator("#theme-toggle")).ToBeVisibleAsync();
        }

        return page;
    }

    /// <summary>The first control a view shows, once it has rendered.</summary>
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        InstallationOwner.Sees(command => command switch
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
                                "vault", "local-path", "in-sync", now, null, "independent", "verified"),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? [Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand { Path: "photos" } => new DirectoryResult(
                "photos", [new DirectoryEntryDescriptor("beach.jpg", "file", 2048, now, "same")]),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ]),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor(".cache", "/.cache", true, false)],
                []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            ListJobsCommand => new JobsResult(
                [
                    new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null),
                    new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null),
                ]),
            ListNoticesCommand => new NoticesResult(
                [new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        "Service listening on the local binding"),
                ],
                NextSequence: 2,
                Dropped: false),
            _ => new AcknowledgedResult(),
        });
}
