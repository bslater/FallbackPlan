using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-third rule of NFR-UX-001's automated audit, from WCAG 2.2's
/// no keyboard trap (2.1.2): every dialog the console opens, every screen an
/// action in it moves to, every step of its two wizards and the step that
/// confirms a set's edit can be left from the keyboard without saving or
/// running anything. Escape does not close the console's dialog, so that a
/// draft, a restore's source and an adoption's passphrase are let go of by
/// the dialog's own close; a screen is left by its close or cancel control,
/// or by its way back and then the close or cancel there (ADR-0036
/// Amendment 38). This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class NoKeyboardTrapDomTests
{
    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    private const string WaysBack =
        "[data-action=\"sec-cancel\"], [data-action=\"set-save-back\"], [data-action=\"wiz-back\"], [data-action=\"rst-back\"]";

    private const string Names =
        """
        elements => elements.map(element => element.tagName.toLowerCase()
          + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
            .map(attribute => `[${attribute.name}="${attribute.value}"]`).join(""))
        """;

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static readonly string[] NewSetSteps = ["name", "sources", "destinations", "exclusions", "retention", "other"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryDialogAndEveryScreenItMovesTo_CanBeLeftFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var trapped = new List<string>();
        var screens = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var opener = 0; opener < openers; opener++)
            {
                var at = opener;
                if (!await OpenFromAsync(page, view, at))
                {
                    continue;
                }

                var openerName = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(at));
                var actions = await page.Locator("#dialog [data-action]").EvaluateAllAsync<string[]>(Names);
                screens.Add($"{view} {openerName}");
                if (await TrappedAsync(page) is { } first)
                {
                    trapped.Add($"{view} {openerName}: {first}");
                }

                for (var action = 0; action < actions.Length; action++)
                {
                    if (!await MoveToAsync(page, view, at, action))
                    {
                        continue;
                    }

                    screens.Add($"{view} {openerName} → {actions[action]}");
                    if (await TrappedAsync(page) is { } next)
                    {
                        trapped.Add($"{view} {openerName} → {actions[action]}: {next}");
                    }
                }

                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(50, screens.Count, "too few screens reached to judge:" + Environment.NewLine + string.Join(Environment.NewLine, screens));
        Assert.IsEmpty(trapped, $"of {screens.Count} screens, none of these can be left from the keyboard:" + Environment.NewLine + string.Join(Environment.NewLine, trapped));
    }

    [TestMethod]
    public async Task EveryStepOfTheNewSetWizard_CanBeLeftFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#theme-toggle")).ToBeVisibleAsync();
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();

        var trapped = new List<string>();
        for (var step = 0; step < NewSetSteps.Length; step++)
        {
            await add.ClickAsync();
            for (var at = 0; at < step; at++)
            {
                await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", NewSetSteps[at]);
                await FillNewSetStepAsync(page, NewSetSteps[at]);
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }

            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", NewSetSteps[step]);
            await FillNewSetStepAsync(page, NewSetSteps[step]);
            if (await TrappedAsync(page) is { } found)
            {
                trapped.Add($"{NewSetSteps[step]}: {found}");
            }

            await CloseAsync(page);
        }

        Assert.IsEmpty(trapped, string.Join(Environment.NewLine, trapped));
    }

    [TestMethod]
    public async Task EveryStepOfTheRestoreWizard_CanBeLeftFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var trapped = new List<string>();
        for (var step = 1; step <= 6; step++)
        {
            await ShowAsync(page, "snapshots");
            await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();
            await WalkRestoreWizardAsync(page, step);
            await Expect(page.Locator("#dialog .rst-step[aria-current=\"step\"]")).ToHaveTextAsync(new Regex($"^{step}\\. "));
            if (await TrappedAsync(page) is { } found)
            {
                trapped.Add($"step {step}: {found}");
            }

            await CloseAsync(page);
        }

        Assert.IsEmpty(trapped, string.Join(Environment.NewLine, trapped));
    }

    [TestMethod]
    public async Task TheStepThatConfirmsASetsEdit_CanBeLeftFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-exclusions\"]");
        await page.FillAsync("#rule-new", "*.iso");
        await page.ClickAsync("#dialog [data-action=\"rule-add-raw\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-save\"]");
        await page.ClickAsync("#dialog [data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#set-confirm")).ToBeVisibleAsync();
        await SettleAsync(page);

        Assert.IsNull(await TrappedAsync(page));
    }

    /// <summary>
    /// Null if the open screen can be left from the keyboard without saving
    /// or running anything, and otherwise its title: pressed with Enter, its
    /// close or cancel control closes the dialog, or its way back leads to a
    /// screen that can be left so.
    /// </summary>
    private static async Task<string?> TrappedAsync(IPage page)
    {
        var title = (await page.Locator("#dialog-title").First.TextContentAsync() ?? "untitled").Trim();
        for (var press = 0; press < 8 && await page.Locator("#dialog").IsVisibleAsync(); press++)
        {
            var closer = Reachable(page, Closers);
            var back = Reachable(page, WaysBack);
            var control = await closer.CountAsync() > 0 ? closer.Last : await back.CountAsync() > 0 ? back.Last : null;
            if (control is null)
            {
                return $"\"{title}\"";
            }

            await control.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await SettleAsync(page);
        }

        return await page.Locator("#dialog").IsVisibleAsync() ? $"\"{title}\", still open" : null;
    }

    /// <summary>The open dialog's controls of a kind that the keyboard reaches: shown, enabled and in the tab order.</summary>
    private static ILocator Reachable(IPage page, string selector) =>
        page.Locator("#dialog").Locator(selector)
            .Filter(new() { Visible = true })
            .And(page.Locator("#dialog :is(button, a[href], input, select, textarea, [tabindex]):not([disabled]):not([tabindex^=\"-\"])"));

    /// <summary>
    /// Opens a view's dialog, presses one action in it from the keyboard and
    /// answers whether the dialog is still open, on another screen.
    /// </summary>
    private static async Task<bool> MoveToAsync(IPage page, string view, int opener, int action)
    {
        if (!await OpenFromAsync(page, view, opener))
        {
            return false;
        }

        var control = page.Locator("#dialog [data-action]").Nth(action);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync()
            || await control.EvaluateAsync<int>("element => element.tabIndex") < 0
            || await control.EvaluateAsync<bool>("(element, selector) => element.matches(selector)", Closers))
        {
            return false;
        }

        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
        return await page.Locator("#dialog").IsVisibleAsync();
    }

    private static async Task FillNewSetStepAsync(IPage page, string step)
    {
        switch (step)
        {
            case "name":
                await page.FillAsync("#set-name", "docs");
                break;
            case "sources":
                await Expect(page.Locator("#set-editor")).ToContainTextAsync("data");
                await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                break;
            case "destinations":
                await page.CheckAsync("[data-dest-check=\"vault\"]");
                break;
            default:
                break;
        }
    }

    /// <summary>Walks the restore wizard, opened, to the step of the given number.</summary>
    private static async Task WalkRestoreWizardAsync(IPage page, int step)
    {
        await Expect(page.Locator("#rst-passphrase")).ToBeVisibleAsync();
        if (step == 1)
        {
            return;
        }

        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        if (step == 2)
        {
            return;
        }

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        if (step == 3)
        {
            return;
        }

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        if (step == 4)
        {
            return;
        }

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#rst-output", "/restore/out");
        if (step == 5)
        {
            return;
        }

        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-run-go")).ToBeVisibleAsync();
    }

    /// <summary>Presses a view's control from the keyboard and answers whether a dialog opened.</summary>
    private static async Task<bool> OpenFromAsync(IPage page, string view, int index)
    {
        await CloseAsync(page);
        await ShowAsync(page, view);
        var control = page.Locator($"#view-{view} [data-action]").Nth(index);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync())
        {
            return false;
        }

        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
        return await page.Locator("#dialog").IsVisibleAsync();
    }

    /// <summary>
    /// Closes whatever dialog is open: the test's own tidying between tries,
    /// which falls back to closing it by script and is not a way out it judges.
    /// </summary>
    /// <remarks>
    /// A dialog its own closers leave open is closed by script too, so that a
    /// trap found once is reported once rather than holding every try after it.
    /// </remarks>
    private static async Task CloseAsync(IPage page)
    {
        for (var attempt = 0; attempt < 3 && await page.Locator("#dialog").IsVisibleAsync(); attempt++)
        {
            var closer = page.Locator("#dialog").Locator(Closers).Filter(new() { Visible = true });
            if (await closer.CountAsync() == 0 || !await closer.Last.IsEnabledAsync())
            {
                break;
            }

            await closer.Last.ClickAsync();
            await SettleAsync(page);
        }

        if (await page.Locator("#dialog").IsVisibleAsync())
        {
            await page.EvaluateAsync("() => { const d = document.getElementById('dialog'); d.close(); d.innerHTML = ''; }");
            await SettleAsync(page);
        }
    }

    private static async Task ShowAsync(IPage page, string view)
    {
        if (await page.EvaluateAsync<string>("() => location.hash") != $"#{view}")
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
        }

        await Expect(page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First).ToBeVisibleAsync();
        if (view == "config")
        {
            await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
        }
    }

    /// <summary>Waits until nothing the page started is still under way.</summary>
    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
    }

    private static async Task<string> NameAsync(ILocator control) =>
        (await control.EvaluateAllAsync<string[]>(Names))[0];

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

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
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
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
