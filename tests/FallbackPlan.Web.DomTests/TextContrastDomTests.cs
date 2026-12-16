using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The second rule of NFR-UX-001's automated audit, WCAG 2.2's contrast
/// (minimum), 1.4.3: the console's text stands out from what is behind it by
/// 4.5:1, or 3:1 where it is large, measured from the colours the browser
/// computed (ADR-0036 Amendment 2). It is judged in each theme a person can
/// reach: light and dark as the system prefers them, and each again chosen by
/// the console's own toggle, which sets the theme's colours a second way. Each
/// view is visited with something in it, and so are the states that dim what
/// they show: a notice already acknowledged, a file a snapshot no longer holds,
/// a hidden folder in the folder picker, and a console whose service has
/// stopped answering. So is a snapshot's listing inside a folder, whose path
/// separates its names, and the restore wizard from its passphrase to its
/// result (ADR-0036 Amendment 46). The check is shown to find small and
/// translucent text that falls short, to hold large text to 3:1, to pass over a
/// disabled control and text still moving into place, and to say when a
/// background is an image it cannot read. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TextContrastDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task EveryView_MeetsTheContrastItsTextNeeds(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);

        var below = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            below.AddRange((await TextContrast.BelowAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(below, string.Join(Environment.NewLine, below));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task TheRestoreWizard_MeetsTheContrastItsTextNeeds_AtEveryScreen(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);

        var below = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
            below.AddRange((await TextContrast.BelowAsync(page)).Select(found => $"{screen}: {found}")));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(below, string.Join(Environment.NewLine, below));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task ASnapshotsListing_InsideAFolder_WithAFileItNoLongerHolds_IsReadable(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);
        await page.EvaluateAsync("location.hash = '#snapshots'");
        await page.Locator("[data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#dialog tr.gone")).ToContainTextAsync("old-report.pdf");
        var below = (await TextContrast.BelowAsync(page)).ToList();

        // Inside a folder, the path above the listing separates its names.
        await page.ClickAsync("#dialog tr.rowlink[data-path=\"photos\"]");
        await Expect(page.Locator("#dialog .crumbs .sep")).ToBeVisibleAsync();
        below.AddRange(await TextContrast.BelowAsync(page));

        Assert.IsEmpty(below, string.Join(Environment.NewLine, below));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task AHiddenFolder_InTheFolderPicker_IsListedReadably(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(page.Locator(".picker-row.dim")).ToContainTextAsync(".cache");

        var below = await TextContrast.BelowAsync(page);
        Assert.IsEmpty(below, string.Join(Environment.NewLine, below));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task AConsoleWhoseServiceStoppedAnswering_StaysReadable(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);

        harness.Clients.Unreachable = true;
        await Expect(page.Locator("body")).ToHaveClassAsync(new Regex("\\bstale\\b"));
        await Expect(page.Locator("#stale-banner")).ToBeVisibleAsync();

        var below = await TextContrast.BelowAsync(page);
        Assert.IsEmpty(below, string.Join(Environment.NewLine, below));
    }

    [TestMethod]
    public async Task TheCheck_FindsTextBelowWhatItNeeds_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(ColorScheme.Light);
        var page = await OpenAsync(harness, context, "light");

        // On white: #949494 is 3.03:1 and #767676 is 4.54:1. The samples sit
        // outside every view, which the page re-renders as it polls, and are
        // styled through the object model, since the page's policy refuses a
        // style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const sample = (tag, id, style, text) => {
                const element = document.createElement(tag);
                element.id = id;
                element.textContent = text;
                Object.assign(element.style, style);
                return element;
              };
              const probes = sample("div", "probes", { background: "#ffffff" }, "");
              const disabled = sample("button", "probe-disabled", { color: "#dddddd", background: "#ffffff" }, "inactive");
              disabled.type = "button";
              disabled.disabled = true;
              probes.append(
                sample("p", "probe-small", { color: "#949494", fontSize: "14px" }, "small and pale"),
                sample("p", "probe-enough", { color: "#767676", fontSize: "14px" }, "small and dark enough"),
                sample("p", "probe-large", { color: "#949494", fontSize: "24px" }, "large and pale"),
                sample("p", "probe-bold", { color: "#949494", fontSize: "19px", fontWeight: "700" }, "large because bold"),
                sample("p", "probe-faded", { color: "#000000", opacity: "0.3", fontSize: "14px" }, "faded black"),
                disabled,
                sample("p", "probe-image", { color: "#000000", backgroundImage: "linear-gradient(#ffffff, #eeeeee)" }, "over a gradient"));
              document.body.append(probes);
              const moving = sample("p", "probe-moving", { color: "#949494", fontSize: "14px" }, "still fading in");
              probes.append(moving);
              moving.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 600000 });
            }
            """);

        var below = (await TextContrast.BelowAsync(page)).Where(found => found.Contains("#probe", StringComparison.Ordinal)).ToList();
        string? Of(string id) => below.SingleOrDefault(found => found.Contains($"#{id}", StringComparison.Ordinal));

        Assert.HasCount(3, below, string.Join(Environment.NewLine, below));
        Assert.StartsWith("3.03 < 4.5", Of("probe-small")!, StringComparison.Ordinal);
        Assert.IsNotNull(Of("probe-faded"));
        Assert.StartsWith("unjudged", Of("probe-image")!, StringComparison.Ordinal);
    }

    private static ColorScheme SystemScheme(string theme) =>
        theme is "light" or "dark by the toggle" ? ColorScheme.Light : ColorScheme.Dark;

    /// <summary>
    /// Opens the console in <paramref name="theme"/>. A theme chosen by the
    /// toggle starts from the other one, so the toggle is what sets it.
    /// </summary>
    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, string theme)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        if (theme.EndsWith(" by the toggle", StringComparison.Ordinal))
        {
            await page.ClickAsync("#theme-toggle");
            await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", theme.Split(' ')[0]);
        }

        return page;
    }

    /// <summary>The first control a view shows, once it has rendered.</summary>
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    private static Func<ServiceCommand, ServiceResult> Service(ulong now) =>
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
                                "vault", "local-path", "in-sync", now, null, "independent", "verified",
                                FilesHeld: 400, FilesTotal: 400, HoldsNewest: true),
                            new DestinationStatusDescriptor(
                                "cloud", "s3", "in-sync", now, null, "offsite", "verified",
                                FilesHeld: 400, FilesTotal: 400, HoldsNewest: true,
                                ArchivedMetadata: "repository-format", ArchivedMetadataSince: now - 86_400_000),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ],
                Deleted: ["old-report.pdf"],
                PreviousSnapshotId: "snap-1"),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor(".cache", "/.cache", true, false)],
                []),
            ListJobsCommand => new JobsResult(
                [new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null)]),
            ListNoticesCommand => new NoticesResult(
                [
                    new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null),
                    new NoticeDescriptor("n-0", "drill-overdue:docs", "A drill was overdue.", now - 86_400_000, now - 3_600_000),
                ]),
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
