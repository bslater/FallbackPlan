using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The eighth rule of NFR-UX-001's automated audit, from WCAG 2.2's focus
/// order (2.4.3): whatever a keyboard does in the console, focus is left
/// somewhere it can go on from. An action that disables, redraws or removes
/// the control that had focus, or a dialog closed after what opened it was
/// drawn again, leaves focus on that control or on the one that took its
/// place, never on the page itself; and focus a person moves away themselves
/// is left where they put it (ADR-0036 Amendment 8). This does not establish
/// NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FocusAfterActionDomTests
{
    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    private const string Focused =
        """
        () => {
          const element = document.activeElement;
          if (!element || element === document.body) return "nowhere";
          return element.tagName.toLowerCase() + (element.id ? "#" + element.id : "")
            + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
              .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("");
        }
        """;

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryActionAViewOffers_TakenFromTheKeyboard_LeavesFocusOnAControl()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var lost = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            var count = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < count; index++)
            {
                await ShowAsync(page, view);
                var control = page.Locator($"#view-{view} [data-action]").Nth(index);
                if (!await control.IsVisibleAsync() || !await control.IsEnabledAsync())
                {
                    continue;
                }

                var name = await NameAsync(control);
                await control.FocusAsync();
                await page.Keyboard.PressAsync("Enter");
                await SettleAsync(page);
                if (await page.Locator("#dialog").IsVisibleAsync())
                {
                    await page.Locator("#dialog").Locator(Closers).Last.FocusAsync();
                    await page.Keyboard.PressAsync("Enter");
                    await SettleAsync(page);
                }

                if (await page.EvaluateAsync<string>(Focused) == "nowhere")
                {
                    lost.Add($"{view}: {name}");
                }
            }
        }

        Assert.IsEmpty(lost, "focus left on the page itself after:" + Environment.NewLine + string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task ARunsDetails_ClosedAfterAJobStartedAboveTheirButton_GiveFocusBackToThatButton()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "jobs");
        var opener = page.Locator("#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]");
        await opener.FocusAsync();
        var first = await opener.ElementHandleAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToContainTextAsync("what this run did");

        // While the dialog is open a second job starts, and the jobs view draws
        // again on its own with that job's controls above the button.
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>(), liveJobs: 2);
        await page.WaitForFunctionAsync("button => !button.isConnected", first, new() { Timeout = 10_000 });
        await Expect(page.Locator("#view-jobs [data-action=\"cancel-job\"]")).ToHaveCountAsync(2);

        // A press on the dialog's own words is no move away from the view.
        var heading = await page.Locator("#dialog h3").BoundingBoxAsync();
        Assert.IsNotNull(heading);
        await page.Mouse.ClickAsync(heading.X + 2, heading.Y + (heading.Height / 2));
        await page.Locator("#dialog").Locator(Closers).Last.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#dialog")).ToBeHiddenAsync();

        Assert.AreEqual("button[data-action=\"job-details\"][data-job=\"job-0\"]", await page.EvaluateAsync<string>(Focused));
    }

    [TestMethod]
    public async Task ANoticeAcknowledged_LeavesFocusOnTheControlThatTookItsPlace()
    {
        var acknowledged = new HashSet<string>();
        await using var harness = await DomHarness.StartAsync();
        // Its own two notices and nothing after them: the owner's claim would
        // follow them and stand where the test needs none left.
        harness.Clients.Client.Respond = Bare(NowMs, acknowledged);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "notices");

        await page.Locator("#view-notices [data-action=\"notice-ack\"][data-id=\"n-1\"]").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#view-notices [data-action=\"notice-ack\"][data-id=\"n-1\"]")).ToHaveCountAsync(0);
        await SettleAsync(page);
        var afterFirst = await page.EvaluateAsync<string>(Focused);

        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#view-notices [data-action=\"notice-ack\"]")).ToHaveCountAsync(0);
        await SettleAsync(page);
        var afterLast = await page.EvaluateAsync<string>(Focused);

        Assert.AreEqual("button[data-action=\"notice-ack\"][data-id=\"n-2\"]", afterFirst, "the next notice takes the place of the one acknowledged");
        Assert.AreEqual("button[data-action=\"notice-history\"]", afterLast, "with no notice left, the control before them takes their place");
    }

    [TestMethod]
    public async Task FocusAPersonMovesAwayWhileAnActionRuns_IsLeftWhereTheyPutIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new HashSet<string>(), verifyTakes: TimeSpan.FromSeconds(2));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "maintenance");
        var verify = page.Locator("#view-maintenance [data-action=\"verify\"]");
        await verify.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(verify).ToHaveClassAsync(new Regex(@"\bbusy\b"));

        // While the check runs, a click on words, which take no focus, is the
        // person's own move away from the control. The view's heading takes
        // focus, from the link past the bar, so the words are the line under it.
        var words = await page.Locator("#view-maintenance .view-sub").BoundingBoxAsync();
        Assert.IsNotNull(words);
        await page.Mouse.ClickAsync(words.X + 2, words.Y + (words.Height / 2));
        await Expect(verify).Not.ToHaveClassAsync(new Regex(@"\bbusy\b"), new() { Timeout = 10_000 });
        await SettleAsync(page);

        Assert.AreEqual("nowhere", await page.EvaluateAsync<string>(Focused));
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
        InstallationOwner.Sees(Bare(now, acknowledged, liveJobs, verifyTakes));

    private static Func<ServiceCommand, ServiceResult> Bare(
        ulong now, HashSet<string> acknowledged, int liveJobs = 1, TimeSpan verifyTakes = default) =>
        command =>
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
        };
}
