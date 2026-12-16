using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The eleventh rule of NFR-UX-001's automated audit, WCAG 2.2's focus order
/// (2.4.3): the keyboard moves through the console in the order it reads, left
/// to right and down the page, in every view at 1 280 and at 320 pixels wide,
/// through the dialogs, at every step of the new-set wizard and at every screen
/// of the restore wizard to its result, and no control is put ahead of that
/// order (ADR-0036 Amendments 11 and 47). The check is shown to find a move up
/// the page, a move back to the left along a line, even between controls in
/// parts that draw no box, a group the layout lifts above and to the right of
/// the controls before it and a control a tabindex puts ahead, and to pass a
/// line, a line that wraps, a column beside another that begins higher than its
/// foot and a control held inside another. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TabOrderDomTests
{
    private const string Focusable = "button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), textarea, [tabindex]:not([tabindex=\"-1\"])";

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task EveryView_TabsInTheOrderItReads(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context);

        var backward = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            backward.AddRange((await TabOrder.AheadAsync(page)).Select(found => $"{view}: {found}"));
            backward.AddRange((await TabOrder.BackwardAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(backward, string.Join(Environment.NewLine, backward));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheDialogs_TabInTheOrderTheyRead(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var backward = new List<string>();
        async Task<IPage> InAsync(string view)
        {
            var page = await OpenAsync(harness, context);
            await page.EvaluateAsync($"location.hash = '#{view}'");
            return page;
        }

        async Task JudgeAsync(IPage page, string where)
        {
            var dialog = page.Locator("#dialog");
            backward.AddRange((await TabOrder.AheadAsync(page)).Select(found => $"{where}: {found}"));
            backward.AddRange(
                (await TabOrder.BackwardAsync(page, dialog.Locator(Focusable).Filter(new() { Visible = true }).First))
                    .Select(found => $"{where}: {found}"));
        }

        var settings = await InAsync("config");
        await settings.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(settings.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        await JudgeAsync(settings, "settings");
        await settings.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(settings.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        await JudgeAsync(settings, "schedule");

        var destination = await InAsync("config");
        await destination.ClickAsync("[data-action=\"dest-add-local\"]");
        await JudgeAsync(destination, "destination");
        await destination.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(destination.Locator("#dest-browser")).ToContainTextAsync(".cache");
        await JudgeAsync(destination, "picker");

        var run = await InAsync("jobs");
        await run.ClickAsync("#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]");
        await Expect(run.GetByRole(AriaRole.Dialog)).ToContainTextAsync("what this run did");
        await JudgeAsync(run, "run");

        var listing = await InAsync("snapshots");
        await listing.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await listing.FillAsync("#gate-passphrase", Wire.Passphrase);
        await listing.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(listing.Locator("#dialog")).ToContainTextAsync("notes.txt");
        await JudgeAsync(listing, "listing");

        Assert.IsEmpty(backward, string.Join(Environment.NewLine, backward));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheNewSetWizard_TabsInTheOrderItReads_AtEveryStep(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var backward = new List<string>();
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

            var first = page.Locator("#dialog").Locator(Focusable).Filter(new() { Visible = true }).First;
            backward.AddRange((await TabOrder.BackwardAsync(page, first)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(backward, string.Join(Environment.NewLine, backward));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheRestoreWizard_TabsInTheOrderItReads_AtEveryScreen(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(TextSpacingDomTests.NowMs));
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var backward = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            backward.AddRange((await TabOrder.AheadAsync(page)).Select(found => $"{screen}: {found}"));
            var first = page.Locator("#dialog").Locator(Focusable).Filter(new() { Visible = true }).First;
            backward.AddRange((await TabOrder.BackwardAsync(page, first)).Select(found => $"{screen}: {found}"));
        });

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(backward, string.Join(Environment.NewLine, backward));
    }

    [TestMethod]
    public async Task TheCheck_FindsATabThatGoesBackward_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        // The samples sit below every view, which the page re-renders as it
        // polls, and are styled through the object model, as the page's policy
        // refuses style written into markup.
        var counts = await page.EvaluateAsync<int[]>(
            """
            () => {
              const make = (tag, style, ...children) => {
                const element = document.createElement(tag);
                Object.assign(element.style, style);
                element.append(...children);
                return element;
              };
              const button = (text, style = {}) => {
                const element = make("button", style, text);
                element.type = "button";
                return element;
              };
              const sample = (id, ...children) => {
                const element = make("div", { width: "300px", margin: "8px 0" }, ...children);
                element.id = id;
                return element;
              };
              const probes = make("div", {});
              probes.id = "probes";
              const nested = make("div", { padding: "4px" }, button("inside"));
              nested.tabIndex = 0;
              const ahead = button("ahead");
              ahead.id = "probe-ahead";
              ahead.tabIndex = 3;
              probes.append(
                // Read forward: along a line, onto the next line of a row that
                // wraps, up into a column beside the last that begins higher
                // than its foot, and into a control held inside the last.
                sample("probe-line", button("one"), button("two"), button("three")),
                sample("probe-wraps", make("div", { display: "flex", flexWrap: "wrap", width: "120px" },
                  button("one", { width: "55px" }), button("two", { width: "55px" }), button("three", { width: "55px" }))),
                sample("probe-columns", make("div", { display: "flex", gap: "8px" },
                  make("div", { display: "flex", flexDirection: "column", paddingTop: "40px" }, button("left one"), button("left two")),
                  make("div", { display: "flex", flexDirection: "column" }, button("right one"), button("right two")))),
                sample("probe-nested", nested),
                // Read backward: a group the layout lifts above the group
                // before it and to the right of its last control, as a top bar
                // that wraps its sections onto a line of their own can; a line
                // laid out right to left; and the same line with each control
                // in a part that draws no box of its own.
                sample("probe-lifted", make("div", { display: "flex", flexWrap: "wrap" },
                  make("div", { order: "3", flexBasis: "100%" }, button("one"), button("two")),
                  make("div", { marginLeft: "auto" }, button("lifted")))),
                sample("probe-reversed", make("div", { display: "flex", flexDirection: "row-reverse", justifyContent: "flex-end" },
                  button("first"), button("second"))),
                sample("probe-unboxed", make("div", { display: "flex", flexDirection: "row-reverse", justifyContent: "flex-end" },
                  make("span", { display: "contents" }, button("first")), make("span", { display: "contents" }, button("second")))),
                ahead);
              document.body.append(probes);
              return [...probes.children].filter((element) => element.id !== "probe-ahead")
                .map((element) => element.querySelectorAll("button, [tabindex]").length);
            }
            """);

        string[] samples = ["probe-line", "probe-wraps", "probe-columns", "probe-nested", "probe-lifted", "probe-reversed", "probe-unboxed"];
        var found = new Dictionary<string, IReadOnlyList<string>>();
        for (var index = 0; index < samples.Length; index++)
        {
            var first = page.Locator($"#{samples[index]}").Locator("button, [tabindex]").First;
            found[samples[index]] = await TabOrder.BackwardOverAsync(page, first, counts[index] - 1);
        }

        var ahead = await TabOrder.AheadAsync(page);

        Assert.IsEmpty(found["probe-line"], string.Join(Environment.NewLine, found["probe-line"]));
        Assert.IsEmpty(found["probe-wraps"], string.Join(Environment.NewLine, found["probe-wraps"]));
        Assert.IsEmpty(found["probe-columns"], string.Join(Environment.NewLine, found["probe-columns"]));
        Assert.IsEmpty(found["probe-nested"], string.Join(Environment.NewLine, found["probe-nested"]));
        Assert.Contains("goes up", Assert.ContainsSingle(found["probe-lifted"]), StringComparison.Ordinal);
        Assert.Contains("goes back to the left", Assert.ContainsSingle(found["probe-reversed"]), StringComparison.Ordinal);
        Assert.Contains("goes back to the left", Assert.ContainsSingle(found["probe-unboxed"]), StringComparison.Ordinal);
        Assert.Contains("button#probe-ahead: tabindex 3", Assert.ContainsSingle(ahead), StringComparison.Ordinal);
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
