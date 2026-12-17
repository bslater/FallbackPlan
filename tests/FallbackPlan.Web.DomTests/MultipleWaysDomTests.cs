using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.TextSpacingDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-third rule of NFR-UX-001's automated audit, WCAG 2.2's multiple
/// ways (2.4.5): every view of the console is reached two ways. One is the bar,
/// which every view shows. The other is the view's own address, which the
/// browser keeps: opened straight, opened before signing in, reloaded, and
/// stepped through with back and forward, each address shows its view, says
/// in the bar that it is the one on show, and titles the page by it
/// (ADR-0036 Amendment 51).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class MultipleWaysDomTests
{
    private static readonly (string View, string Name)[] Named =
    [
        ("overview", "Overview"), ("snapshots", "Snapshots"), ("jobs", "Jobs"), ("notices", "Notices"),
        ("config", "Configuration"), ("maintenance", "Maintenance"), ("diagnostics", "Diagnostics"),
    ];

    [TestMethod]
    public async Task EveryView_OpensFromItsOwnAddress()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();

        foreach (var (view, name) in Named)
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#{view}");
            await ExpectShownAsync(page, view, name);
            await page.CloseAsync();
        }
    }

    [TestMethod]
    public async Task EveryViewsAddress_OpenedBeforeSigningIn_ShowsThatView_OnceSignedIn()
    {
        await using var harness = await DomHarness.StartAsync();
        var signedIn = false;
        var ready = Service(NowMs);
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand when !signedIn => Wire.Describe("ready"),
            LoginCommand => Login(),
            _ when !signedIn => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            _ => ready(command),
        };
        await using var context = await BrowserSession.NewContextAsync();

        foreach (var (view, name) in Named)
        {
            signedIn = false;
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#{view}");
            await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Sign in");
            await page.FillAsync("#signin-user", "owner");
            await page.FillAsync("#signin-pass", "a local dev password");
            await page.ClickAsync("#signin-go");
            await ExpectShownAsync(page, view, name);
            await page.CloseAsync();
        }

        ServiceResult Login()
        {
            signedIn = true;
            return new SessionResult("tok-1", "owner", "owner", (long)NowMs + 3_600_000, (long)NowMs + 28_800_000);
        }
    }

    [TestMethod]
    public async Task EveryView_ReloadedInItsTab_IsShownAgain()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        foreach (var (view, name) in Named)
        {
            await page.Locator($"#nav a[data-view=\"{view}\"]").ClickAsync();
            await ExpectShownAsync(page, view, name);
            await page.ReloadAsync();
            await ExpectShownAsync(page, view, name);
        }
    }

    [TestMethod]
    public async Task BackAndForward_StepThroughTheViewsVisited_InTheOrderVisited()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ExpectShownAsync(page, "overview", "Overview");

        foreach (var (view, name) in Named.Skip(1))
        {
            await page.Locator($"#nav a[data-view=\"{view}\"]").ClickAsync();
            await ExpectShownAsync(page, view, name);
        }

        foreach (var (view, name) in Named.Reverse().Skip(1))
        {
            await page.GoBackAsync();
            await ExpectShownAsync(page, view, name);
        }

        foreach (var (view, name) in Named.Skip(1))
        {
            await page.GoForwardAsync();
            await ExpectShownAsync(page, view, name);
        }
    }

    /// <summary>
    /// Waits until <paramref name="view"/> is the one view on show, the bar
    /// says it is, and the page is titled by its name.
    /// </summary>
    private static async Task ExpectShownAsync(IPage page, string view, string name)
    {
        await Expect(page.Locator($"#view-{view}")).ToBeVisibleAsync();
        await Expect(page.Locator(".view:not([hidden])")).ToHaveCountAsync(1);
        await Expect(page.Locator("#nav a[aria-current=\"page\"]")).ToHaveAttributeAsync("data-view", view);
        await Expect(page).ToHaveTitleAsync(new Regex($"^{name} — FallbackPlan"));
    }
}
