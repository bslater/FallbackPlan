using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The third rule of NFR-UX-001's automated audit, WCAG 2.2's non-text contrast
/// (1.4.11) and focus visible (2.4.7): every field the console shows can be
/// told from what is around it, by an edge or a fill that stands 3:1 from it,
/// and wherever a keyboard moves focus, what it lands on is shown and shows it
/// has focus, by the browser's own ring or by an outline that stands 3:1 from
/// what is around it (ADR-0036 Amendment 3). Each theme a person can reach is
/// judged: light and dark as the system prefers them, and each again chosen by
/// the console's own toggle. Each view is visited with something in it, and so
/// is every step of the new-set wizard, an existing set's schedule and the
/// passphrase a snapshot's listing asks for, and so is the restore wizard from
/// its passphrase to its result (ADR-0036 Amendment 46). There, every control
/// Tab reaches draws its whole focus ring, which neither the dialog nor any
/// part inside it that clips what it holds cuts away, in a window the wizard
/// fits and in one 600 pixels high (ADR-0036 Amendment 47). The check is shown
/// to find a field with a pale edge, focus with no outline, an outline that
/// does not change, a pale one and focus on something not shown, wherever the
/// walk begins, and to pass a field found by its fill or by its one strong
/// edge, a disabled field, one behind an open modal dialog, the browser's own
/// ring and an outline that stands out. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class NonTextContrastDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task EveryView_ShowsItsFields_AndWhereFocusIs(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);

        var unseen = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            unseen.AddRange(await JudgeAsync(page, view));
        }

        Assert.IsEmpty(unseen, string.Join(Environment.NewLine, unseen));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task TheNewSetWizard_ShowsItsFields_AndWhereFocusIs_AtEveryStep(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var unseen = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            unseen.AddRange(await JudgeAsync(page, section));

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

        Assert.IsEmpty(unseen, string.Join(Environment.NewLine, unseen));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task TheRestoreWizard_ShowsItsFields_AndWhereFocusIs_AtEveryScreen(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);

        var unseen = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen => unseen.AddRange(await JudgeAsync(page, screen)));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(unseen, string.Join(Environment.NewLine, unseen));
    }

    [TestMethod]
    [DataRow(1000, DisplayName = "a window the wizard fits")]
    [DataRow(600, DisplayName = "a window short enough that the screens scroll")]
    public async Task TheRestoreWizard_DrawsTheWholeFocusRing_OfEveryControlTheKeyboardReaches_AtEveryScreen(int windowHeight)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync(1280, windowHeight);
        var page = await OpenAsync(harness, context, "light");

        var reached = new List<string>();
        var clipped = new List<string>();
        var scrolled = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            if (await page.Locator("#dialog").EvaluateAsync<bool>("dialog => dialog.scrollHeight > dialog.clientHeight + 1"))
            {
                scrolled.Add(screen);
            }

            await FocusRing.WalkAsync(page, "#dialog", screen, reached, clipped);
        });

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        if (windowHeight < 1000)
        {
            Assert.Contains("plan", scrolled, "the short window did not make the plan scroll");
        }

        Assert.Contains("passphrase: rst-passphrase", reached, string.Join(Environment.NewLine, reached));
        Assert.Contains("plan: rst-run-go", reached, string.Join(Environment.NewLine, reached));
        Assert.IsEmpty(clipped, string.Join(Environment.NewLine, clipped));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task AnExistingSetsSettings_AndSchedule_ShowTheirFields_AndWhereFocusIs(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        var unseen = (await JudgeAsync(page, "settings")).ToList();

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        unseen.AddRange(await JudgeAsync(page, "schedule"));

        Assert.IsEmpty(unseen, string.Join(Environment.NewLine, unseen));
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    [DataRow("light by the toggle")]
    [DataRow("dark by the toggle")]
    public async Task ThePassphraseASnapshotsListingAsksFor_IsEnteredWhereItCanBeSeen(string theme)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(SystemScheme(theme));
        var page = await OpenAsync(harness, context, theme);
        await page.EvaluateAsync("location.hash = '#snapshots'");
        await page.Locator("[data-action=\"browse\"]").First.ClickAsync();
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();

        var unseen = await JudgeAsync(page, "passphrase");
        Assert.IsEmpty(unseen, string.Join(Environment.NewLine, unseen));
    }

    [TestMethod]
    public async Task TheCheck_FindsAFieldOrAFocusThatCannotBeSeen_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(ColorScheme.Light);
        var page = await OpenAsync(harness, context, "light");
        await page.EvaluateAsync("location.hash = '#diagnostics'");
        await Expect(Controls(page, "diagnostics")).ToBeVisibleAsync();

        // On white: #e0e0d8 is 1.33:1, #949494 3.03:1 and #767676 4.54:1. The
        // samples sit outside every view, which the page re-renders as it
        // polls. They are styled through the object model, as the page's
        // policy refuses style written into markup, and a style for focus
        // alone is a sheet the page adopts.
        await page.EvaluateAsync(
            """
            () => {
              const sample = (tag, id, style, text) => {
                const element = document.createElement(tag);
                element.id = id;
                if (text) element.textContent = text;
                Object.assign(element.style, style);
                return element;
              };
              const field = (id, style) => {
                const element = sample("input", id, { padding: "4px", ...style });
                element.type = "text";
                element.setAttribute("aria-label", id);
                return element;
              };
              const button = (id, style) => {
                const element = sample("button", id, style, id);
                element.type = "button";
                return element;
              };
              const disabled = field("probe-field-disabled", { border: "1px solid #e0e0d8", background: "#ffffff" });
              disabled.disabled = true;
              const probes = sample("div", "probes", { background: "#ffffff", padding: "8px" });
              probes.append(
                field("probe-field-pale", { border: "1px solid #e0e0d8", background: "#ffffff" }),
                field("probe-field-edged", { border: "1px solid #767676", background: "#ffffff" }),
                field("probe-field-filled", { border: "none", background: "#949494" }),
                field("probe-field-underlined", { border: "1px solid #e0e0d8", borderBottom: "2px solid #767676", background: "#ffffff" }),
                disabled,
                button("probe-ring", {}),
                button("probe-no-ring", { outline: "none" }),
                button("probe-always-ring", { outline: "2px solid #767676" }),
                button("probe-pale-ring", {}),
                button("probe-strong-ring", {}),
                button("probe-invisible", { opacity: "0" }));
              document.body.append(probes);
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(
                "#probe-pale-ring:focus-visible { outline: 2px solid #e0e0d8; outline-offset: 1px; }" +
                "#probe-strong-ring:focus-visible { outline: 2px solid #767676; outline-offset: 1px; }");
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
            }
            """);

        static List<string> Probes(IEnumerable<string> found) =>
            [.. found.Where(line => line.Contains("#probe", StringComparison.Ordinal))];

        var fields = Probes(await NonTextContrast.FieldsBelowAsync(page));
        var field = Assert.ContainsSingle(fields, string.Join(Environment.NewLine, fields));
        Assert.StartsWith("1.33 < 3", field, StringComparison.Ordinal);
        Assert.Contains("#probe-field-pale", field, StringComparison.Ordinal);

        // Tab goes on from where focus last was, so a walk begun there has to
        // pass the end of the page and come round to reach the rest.
        await page.ClickAsync("#probe-strong-ring");
        var focus = Probes(await NonTextContrast.FocusUnseenAsync(page));
        string Of(string id) => Assert.ContainsSingle(focus.Where(line => line.Contains($"#{id} ", StringComparison.Ordinal)));
        Assert.HasCount(4, focus, string.Join(Environment.NewLine, focus));
        Assert.StartsWith("no outline", Of("probe-no-ring"), StringComparison.Ordinal);
        Assert.StartsWith("unchanged", Of("probe-always-ring"), StringComparison.Ordinal);
        Assert.StartsWith("1.33 < 3", Of("probe-pale-ring"), StringComparison.Ordinal);
        Assert.StartsWith("unseen", Of("probe-invisible"), StringComparison.Ordinal);

        // While a modal dialog is open, only what it holds can be reached.
        await page.EvaluateAsync(
            """
            () => {
              const dialog = document.createElement("dialog");
              dialog.id = "probe-modal";
              const inside = document.createElement("input");
              inside.id = "probe-field-in-modal";
              inside.type = "text";
              inside.setAttribute("aria-label", "probe-field-in-modal");
              Object.assign(inside.style, { border: "1px solid #e0e0d8", background: "#ffffff" });
              Object.assign(dialog.style, { background: "#ffffff" });
              dialog.append(inside);
              document.body.append(dialog);
              dialog.showModal();
            }
            """);
        var modal = Probes(await NonTextContrast.FieldsBelowAsync(page));
        Assert.Contains("#probe-field-in-modal", Assert.ContainsSingle(modal, string.Join(Environment.NewLine, modal)), StringComparison.Ordinal);
    }

    /// <summary>Every field and every focus <paramref name="state"/> shows that cannot be seen.</summary>
    private static async Task<IEnumerable<string>> JudgeAsync(IPage page, string state)
    {
        var fields = await NonTextContrast.FieldsBelowAsync(page);
        var focus = await NonTextContrast.FocusUnseenAsync(page);
        return fields.Concat(focus).Select(found => $"{state}: {found}");
    }

    private static ColorScheme SystemScheme(string theme) =>
        theme is "light" or "dark by the toggle" ? ColorScheme.Light : ColorScheme.Dark;

    /// <summary>
    /// Opens the console in <paramref name="theme"/>. A theme chosen by the
    /// toggle starts from the other one, so the toggle is what sets it.
    /// </summary>
    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, string theme, bool expectSet = true)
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
