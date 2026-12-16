using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The first rule of NFR-UX-001's automated audit, WCAG 2.2's name, role, value
/// (4.1.2): every control the console shows, and every dialog it opens, has an
/// accessible name, as the browser's own accessibility tree computes it
/// (ADR-0036 Amendment 1). Each view is visited with something in it, and so is
/// every step of the new-set wizard, every screen of the restore wizard to its
/// result (ADR-0036 Amendment 47) and an existing set's schedule. A dialog is
/// named by its title. The check is shown to find an unnamed control of each
/// kind the console has: a button, one disabled, a time field, a list and a
/// dialog, and to pass over one kept from assistive technology. This does not
/// establish NFR-UX-002, and is not the whole of NFR-UX-001: contrast, keyboard
/// order and the manual audit stay open.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class AccessibleNameDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_NamesEveryControlItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs")).ToBeVisibleAsync();

        var unnamed = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            unnamed.AddRange((await AccessibilityTree.UnnamedAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(unnamed, string.Join(Environment.NewLine, unnamed));
    }

    [TestMethod]
    public async Task TheNewSetWizard_IsNamedByItsTitle_AndNamesEveryControl_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var unnamed = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("New backup set");
            unnamed.AddRange((await AccessibilityTree.UnnamedAsync(page)).Select(found => $"{section}: {found}"));

            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(unnamed, string.Join(Environment.NewLine, unnamed));
    }

    [TestMethod]
    public async Task TheRestoreWizard_IsNamedByItsTitle_AndNamesEveryControl_AtEveryScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(TextSpacingDomTests.NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var unnamed = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            var title = await page.Locator("#dialog-title").TextContentAsync();
            Assert.IsFalse(string.IsNullOrWhiteSpace(title), $"{screen}: the dialog has no title");
            await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync(
                string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            unnamed.AddRange((await AccessibilityTree.UnnamedAsync(page)).Select(found => $"{screen}: {found}"));
        });

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(unnamed, string.Join(Environment.NewLine, unnamed));
    }

    [TestMethod]
    public async Task AnExistingSetsSchedule_NamesItsIntervalsAndTimes()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        var summary = await AccessibilityTree.UnnamedAsync(page);
        Assert.IsEmpty(summary, string.Join(Environment.NewLine, summary));

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Schedule");
        var schedule = await AccessibilityTree.UnnamedAsync(page);
        Assert.IsEmpty(schedule, string.Join(Environment.NewLine, schedule));

        // Each is named for what it sets, so the two intervals and the two
        // times are told apart by ear.
        await Expect(page.GetByLabel("Back up every", new() { Exact = true })).ToHaveIdAsync("sched-n");
        await Expect(page.GetByLabel("Backup interval unit", new() { Exact = true })).ToHaveIdAsync("sched-unit");
        await Expect(page.GetByLabel("Back up daily at", new() { Exact = true })).ToHaveIdAsync("sched-time");
        await Expect(page.GetByLabel("Walk in full every", new() { Exact = true })).ToHaveIdAsync("fw-n");
        await Expect(page.GetByLabel("Full walk interval unit", new() { Exact = true })).ToHaveIdAsync("fw-unit");
        await Expect(page.GetByLabel("Walk in full daily at", new() { Exact = true })).ToHaveIdAsync("fw-time");
    }

    [TestMethod]
    public async Task TheCheck_FindsAnUnnamedControl_OfEveryKindTheConsoleHas()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        await Expect(Controls(page, "diagnostics")).ToBeVisibleAsync();
        var before = await AccessibilityTree.UnnamedAsync(page);
        Assert.IsEmpty(before, string.Join(Environment.NewLine, before));

        await page.EvaluateAsync(
            """
            () => {
              document.querySelector("#view-diagnostics").insertAdjacentHTML("beforeend",
                `<button type="button" id="probe-button"></button>
                 <button type="button" id="probe-disabled" disabled></button>
                 <div aria-hidden="true"><button type="button" id="probe-hidden"></button></div>
                 <input type="time" id="probe-time">
                 <select id="probe-list"><option>one</option></select>`);
              const probe = document.createElement("dialog");
              probe.id = "probe-dialog";
              probe.innerHTML = "<p>no title</p>";
              document.body.append(probe);
              probe.show();
            }
            """);

        var unnamed = await AccessibilityTree.UnnamedAsync(page);
        foreach (var id in new[] { "probe-button", "probe-disabled", "probe-time", "probe-list", "probe-dialog" })
        {
            _ = Assert.ContainsSingle(unnamed.Where(found => found.Contains($"id=\"{id}\"", StringComparison.Ordinal)));
        }

        // A control kept from assistive technology is not announced, so it
        // has nothing to be named for.
        Assert.IsFalse(unnamed.Any(found => found.Contains("probe-hidden", StringComparison.Ordinal)));
        Assert.HasCount(5, unnamed);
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
            ListJobsCommand => new JobsResult(
                [new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null)]),
            ListNoticesCommand => new NoticesResult(
                [new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            BrowseFoldersCommand { Path: null } => new FolderListingResult(
                null, null, [new FolderDescriptor("data", "/data", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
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
