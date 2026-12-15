using System.Collections.Concurrent;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// NFR-UX-001's automated audit, WCAG 2.2's timing adjustable (2.2.1), for
/// the time limit the console's session carries (ADR-0036 Amendment 35). The
/// service lets a session go that nothing has used for eight hours (ADR-0045
/// §5). A page on show uses its session every few seconds, but one hidden
/// behind another tab asks for nothing it shows, so its session lapsed under
/// a person who had only stepped away. A page hidden now renews its session
/// well inside the eight hours, and stops twenty hours after the person's
/// last key or click, under the criterion's twenty-hour exception. This does
/// not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SessionTimeLimitDomTests
{
    /// <summary>How long the service keeps a session nothing uses.</summary>
    private static readonly TimeSpan SessionIdle = TimeSpan.FromHours(8);

    /// <summary>The criterion's longest limit, after which a session may go.</summary>
    private static readonly TimeSpan TwentyHours = TimeSpan.FromHours(20);

    /// <summary>
    /// How far the clock moves at a time: less than the console's renewals
    /// are apart, so each comes due on its own move.
    /// </summary>
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(20);

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task APageHiddenBehindAnother_KeepsItsSession_ThoughItAsksForNothingItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await HideAsync(page);
        sent.Clear();
        var (from, to, uses) = await RunAsync(page, TimeSpan.FromHours(12));

        Assert.IsFalse(sent.Any(command => command is GetStatusCommand), "the page went on polling: it was not hidden");
        var longest = LongestUnused(from, to, uses);
        Assert.IsLessThan(SessionIdle, longest, $"the session went {longest} unused with the page hidden");
        var asked = sent.Count(command => command is DescribeServiceCommand);
        Assert.IsLessThanOrEqualTo(13, asked, $"the hidden page asked for the service's description {asked} times in twelve hours");
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("key")]
    public async Task ASessionInAPageLeftHidden_IsLetGo_TwentyHoursAfterThePersonsLastPress(string press)
    {
        await using var harness = await DomHarness.StartAsync();
        Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        // The last press comes fourteen hours after the page opened, so a
        // limit reckoned from the page's opening ends six hours after it, and
        // is told from one reckoned from the press.
        await page.Clock.FastForwardAsync((long)TimeSpan.FromHours(14).TotalMilliseconds);
        if (press == "click")
        {
            await page.Locator("#view-overview").ClickAsync(new() { Position = new() { X = 4, Y = 4 } });
        }
        else
        {
            await page.Keyboard.PressAsync("Shift");
        }

        var pressed = await page.EvaluateAsync<double>("() => Date.now()");
        await HideAsync(page);
        var (_, to, uses) = await RunAsync(page, TimeSpan.FromHours(30));

        var kept = uses.Where(at => at > pressed).DefaultIfEmpty(pressed).Max() - pressed;
        Assert.IsGreaterThanOrEqualTo(
            (TwentyHours - SessionIdle).TotalMilliseconds, kept,
            $"the session was last used {TimeSpan.FromMilliseconds(kept)} after the last {press}, so it lapsed before twenty hours");
        var after = uses.Where(at => at > pressed + TwentyHours.TotalMilliseconds + Step.TotalMilliseconds).ToArray();
        Assert.IsEmpty(
            after, $"the session was still used {TimeSpan.FromMilliseconds(after.FirstOrDefault() - pressed)} after the last {press}");
        Assert.IsGreaterThanOrEqualTo(pressed + TwentyHours.TotalMilliseconds + SessionIdle.TotalMilliseconds, to, "the run ended too soon to tell");
    }

    /// <summary>
    /// Moves the page's clock on by <paramref name="span"/> a
    /// <see cref="Step"/> at a time, and answers the page's times at the start
    /// and end and every time in between it sent a request carrying its
    /// session.
    /// </summary>
    private static async Task<(double From, double To, double[] Uses)> RunAsync(IPage page, TimeSpan span)
    {
        var from = await page.EvaluateAsync<double>("() => Date.now()");
        for (var elapsed = TimeSpan.Zero; elapsed < span; elapsed += Step)
        {
            await page.Clock.FastForwardAsync((long)Step.TotalMilliseconds);
            await page.WaitForTimeoutAsync(150);
        }

        var to = await page.EvaluateAsync<double>("() => Date.now()");
        var uses = await page.EvaluateAsync<double[]>("() => window.sessionUses");
        return (from, to, uses);
    }

    /// <summary>The longest stretch from <paramref name="from"/> to <paramref name="to"/> with no use among <paramref name="uses"/>.</summary>
    private static TimeSpan LongestUnused(double from, double to, double[] uses)
    {
        var longest = 0d;
        var last = from;
        foreach (var at in uses.Where(at => at > from && at <= to).Order())
        {
            longest = Math.Max(longest, at - last);
            last = at;
        }

        return TimeSpan.FromMilliseconds(Math.Max(longest, to - last));
    }

    private static async Task HideAsync(IPage page) =>
        await page.EvaluateAsync(
            """
            () => {
              Object.defineProperty(document, "hidden", { configurable: true, get: () => true });
              Object.defineProperty(document, "visibilityState", { configurable: true, get: () => "hidden" });
              document.dispatchEvent(new Event("visibilitychange"));
            }
            """);

    private static ConcurrentQueue<ServiceCommand> Recorded(DomHarness harness, Func<ServiceCommand, ServiceResult> service)
    {
        var sent = new ConcurrentQueue<ServiceCommand>();
        harness.Clients.Client.Respond = command =>
        {
            sent.Enqueue(command);
            return service(command);
        };
        return sent;
    }

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();

        // The page holds a session from its sign-in, and each request that
        // presents it is noted at the page's own time: the service's clock
        // does not move on with the page's.
        await page.AddInitScriptAsync(
            """
            sessionStorage.setItem("fbp-session", "session-1");
            window.sessionUses = [];
            const send = window.fetch;
            window.fetch = function (resource, init) {
              if (init?.headers?.["X-FallbackPlan-Session"]) window.sessionUses.push(Date.now());
              return send.apply(this, arguments);
            };
            """);
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    private static Func<ServiceCommand, ServiceResult> Service(ulong now) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", now, null, "independent", "verified",
                                BaselineCompletedAt: now - 86_400_000),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now, "snap-2")]),
            ListJobsCommand => new JobsResult([]),
            ListNoticesCommand => new NoticesResult([]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            _ => new AcknowledgedResult(),
        };
}
