using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The tenth rule of NFR-UX-001's automated audit, from WCAG 2.2's focus
/// order (2.4.3): whatever a keyboard does inside one of the console's
/// dialogs that leaves the dialog open, focus is left inside the dialog, on
/// the control pressed if the dialog's new screen has it and otherwise on
/// that screen's first control, never on the page itself (ADR-0036
/// Amendment 10). And its twelfth: a screen opened over another, each
/// section of a set's settings and the step that confirms a material edit,
/// gives focus back to the control that opened it when it gives way, by
/// Cancel, Save or Back to editing, and the confirm step takes focus as it
/// takes the dialog over (ADR-0036 Amendment 12).
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FocusInDialogDomTests
{
    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    private const string Focused =
        """
        () => {
          const element = document.activeElement;
          if (!element || element === document.body) return "nowhere";
          const where = document.getElementById("dialog").contains(element) ? "" : "outside the dialog: ";
          return where + element.tagName.toLowerCase() + (element.id ? "#" + element.id : "")
            + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
              .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("");
        }
        """;

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryActionADialogOffers_TakenFromTheKeyboard_LeavesFocusInTheDialog()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var lost = new List<string>();
        var tried = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var opener = 0; opener < openers; opener++)
            {
                if (!await OpenFromAsync(page, view, opener))
                {
                    continue;
                }

                var openerName = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(opener));
                var controls = await page.Locator("#dialog [data-action]").CountAsync();
                await CloseAsync(page);
                for (var index = 0; index < controls; index++)
                {
                    if (!await OpenFromAsync(page, view, opener))
                    {
                        break;
                    }

                    var control = page.Locator("#dialog [data-action]").Nth(index);
                    if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync()
                        || await control.EvaluateAsync<bool>("(element, selector) => element.matches(selector)", Closers))
                    {
                        await CloseAsync(page);
                        continue;
                    }

                    var name = await NameAsync(control);
                    await control.FocusAsync();
                    await page.Keyboard.PressAsync("Enter");
                    await SettleAsync(page);
                    tried++;
                    if (await page.Locator("#dialog").IsVisibleAsync())
                    {
                        var focused = await page.EvaluateAsync<string>(Focused);
                        if (focused == "nowhere" || focused.StartsWith("outside", StringComparison.Ordinal))
                        {
                            lost.Add($"{view} {openerName} → {name}: {focused}");
                        }
                    }

                    await CloseAsync(page);
                }
            }
        }

        Assert.IsEmpty(lost, $"of {tried} actions, focus left outside the dialog after:" + Environment.NewLine + string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task TheNewSetWizard_WalkedFromTheKeyboard_KeepsFocusOnTheButtonPressed()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"cfg-add-set\"]"));
        await page.FillAsync("#set-name", "photos");

        await PressAsync(page, page.Locator("#dialog [data-action=\"wiz-next\"]"));
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "sources");
        Assert.AreEqual("button[data-action=\"wiz-next\"]", await page.EvaluateAsync<string>(Focused), "Next, drawn again on the next step");

        // With nothing ticked the step holds, and Next, held while the draft
        // was checked, has focus back.
        await PressAsync(page, page.Locator("#dialog [data-action=\"wiz-next\"]"));
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "sources");
        Assert.AreEqual("button[data-action=\"wiz-next\"]", await page.EvaluateAsync<string>(Focused), "Next, after the step held");

        await PressAsync(page, page.Locator("#dialog [data-action=\"wiz-back\"]"));
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "name");
        Assert.AreEqual("input#set-name", await page.EvaluateAsync<string>(Focused), "the first step gives its own field focus");
    }

    [TestMethod]
    public async Task AScreenThatTakesTheDialogOver_GivesFocusToItsFirstControl()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]"));

        await PressAsync(page, page.Locator("#dialog [data-action=\"sec-schedule\"]"));
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        Assert.IsTrue(await page.EvaluateAsync<bool>(FirstControlHasFocus), await page.EvaluateAsync<string>(Focused));
    }

    [TestMethod]
    public async Task EachSectionOfASetsSettings_GivingWay_GivesFocusBackToTheButtonThatOpenedIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]"));

        var elsewhere = new List<string>();
        foreach (var section in new[] { "name", "schedule", "locations", "exclusions", "destinations", "retention", "other" })
        {
            foreach (var leave in new[] { "sec-cancel", "sec-save" })
            {
                var opener = page.Locator($"#dialog [data-action=\"sec-{section}\"]");
                await PressAsync(page, opener);
                await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
                await PressAsync(page, page.Locator($"#dialog [data-action=\"{leave}\"]"));
                await Expect(opener).ToBeVisibleAsync();
                if (!await opener.EvaluateAsync<bool>("element => element === document.activeElement"))
                {
                    elsewhere.Add($"{section}, {leave}: {await page.EvaluateAsync<string>(Focused)}");
                }
            }
        }

        Assert.IsEmpty(elsewhere, string.Join(Environment.NewLine, elsewhere));
    }

    [TestMethod]
    public async Task TheConfirmStep_TakesFocus_AndGivesItBackToConfirm_WhenEditingResumes()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]"));
        await PressAsync(page, page.Locator("#dialog [data-action=\"sec-exclusions\"]"));
        await page.FillAsync("#rule-new", "*.iso");
        await PressAsync(page, page.Locator("#dialog [data-action=\"rule-add-raw\"]"));
        await PressAsync(page, page.Locator("#dialog [data-action=\"sec-save\"]"));

        // A new rule is a material edit, so Confirm opens the step that states
        // it, and the comparison the service answers draws that step again.
        var confirm = page.Locator("#dialog [data-action=\"set-confirm-all\"]");
        await PressAsync(page, confirm);
        await Expect(page.Locator("#set-confirm")).ToContainTextAsync("could not be compared");
        await SettleAsync(page);
        Assert.IsTrue(
            await page.Locator("#set-confirm").EvaluateAsync<bool>("panel => panel.contains(document.activeElement)"),
            await page.EvaluateAsync<string>(Focused));

        await PressAsync(page, page.Locator("#dialog [data-action=\"set-save-back\"]"));
        await Expect(confirm).ToBeVisibleAsync();
        Assert.IsTrue(await confirm.EvaluateAsync<bool>("element => element === document.activeElement"), await page.EvaluateAsync<string>(Focused));
    }

    private const string FirstControlHasFocus =
        """
        () => {
          const dialog = document.getElementById("dialog");
          const first = [...dialog.querySelectorAll("button, a[href], input, select, textarea, [tabindex]")]
            .find(element => !element.disabled && element.tabIndex >= 0 && element.checkVisibility());
          return first !== undefined && document.activeElement === first;
        }
        """;

    private static async Task PressAsync(IPage page, ILocator control)
    {
        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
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

    private static async Task CloseAsync(IPage page)
    {
        for (var attempt = 0; attempt < 3 && await page.Locator("#dialog").IsVisibleAsync(); attempt++)
        {
            var closer = page.Locator("#dialog").Locator(Closers);
            if (await closer.CountAsync() == 0)
            {
                await page.EvaluateAsync("() => { const d = document.getElementById('dialog'); d.close(); d.innerHTML = ''; }");
                break;
            }

            await closer.Last.ClickAsync();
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

    private static Task<string> NameAsync(ILocator control) =>
        control.EvaluateAsync<string>(
            """
            element => element.tagName.toLowerCase()
              + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
                .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("")
            """);

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    private static Func<ServiceCommand, ServiceResult> Service(
        ulong now, HashSet<string> acknowledged, int liveJobs = 1, TimeSpan verifyTakes = default) =>
        InstallationOwner.Sees(command =>
        {
            switch (command)
            {
                case VerifyCommand:
                    Thread.Sleep(verifyTakes);
                    return new AcknowledgedResult();
                case DescribeServiceCommand:
                    return Wire.Describe("ready", signedInUser: "owner");
                case GetStatusCommand:
                    return new StatusResult(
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
                        []);
                case ListBackupSetsCommand:
                    return new BackupSetsResult([Wire.Set()]);
                case ListSnapshotsCommand:
                    return new SnapshotsResult([Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]);
                case ListJobsCommand:
                    return new JobsResult(
                        [
                            new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null),
                            .. Enumerable.Range(1, liveJobs).Select(n =>
                                new JobDescriptor($"job-{n}", Wire.SetId, JobState.Packing, now, now, null, null)),
                        ]);
                case AcknowledgeNoticeCommand ack:
                    lock (acknowledged)
                    {
                        acknowledged.Add(ack.Id);
                    }

                    return new AcknowledgedResult();
                case ListNoticesCommand:
                    lock (acknowledged)
                    {
                        return new NoticesResult(
                            [.. new[]
                            {
                                new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null),
                                new NoticeDescriptor("n-2", "destination-offline:vault", "A destination has been away.", now, null),
                            }.Where(notice => !acknowledged.Contains(notice.Id))]);
                    }

                case ListDestinationsCommand:
                    return new DestinationsResult([new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]);
                case GetServiceSettingsCommand:
                    return new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2);
                case GetDiagnosticsCommand:
                    return new DiagnosticsResult(
                        "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5,
                        MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2);
                case ReadLogCommand:
                    return new LogRecordsResult(
                        [
                            new LogRecordDescriptor(
                                1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                                "Service listening on the local binding"),
                        ],
                        NextSequence: 2,
                        Dropped: false);
                default:
                    return new AcknowledgedResult();
            }
        });
}
