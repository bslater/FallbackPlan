using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-second rule of NFR-UX-001's automated audit, WCAG 2.2's page
/// titled (2.4.2), with the language of the page (3.1.1): the page's title
/// says which screen is on show, so a tab, a window list or a screen reader
/// arriving at the page tells one screen from another, and one machine's
/// console from another's (ADR-0036 Amendment 26). Each view titles the page
/// by its name and the machine it runs on, once the machine has answered,
/// and an address naming no view by the overview it shows. Sign-in, the
/// first account's creation, each step of set-up and the screen asking for
/// the console's key title the page by their heading, and signing in and out
/// moves the title with the screen. The page says it is in English. This does
/// not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class PageTitleDomTests
{
    private static readonly (string View, string Name)[] Views =
    [
        ("overview", "Overview"), ("snapshots", "Snapshots"), ("jobs", "Jobs"), ("notices", "Notices"),
        ("config", "Configuration"), ("maintenance", "Maintenance"), ("diagnostics", "Diagnostics"),
    ];

    private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_TitlesThePage_ByItsName_AndTheMachineItRunsOn()
    {
        await using var harness = await DomHarness.StartAsync();
        var ready = Ready(machine: "vault-host");
        var statusAsked = 0;
        // Only the first status answers: the console asks again every few
        // seconds, and a title that followed that answer rather than the view
        // chosen would pass a wait as long as the poll.
        harness.Clients.Client.Respond = command =>
            command is GetStatusCommand && Interlocked.Increment(ref statusAsked) > 1
                ? new ServiceError(ServiceErrorReason.Unavailable, "The status is not ready.")
                : ready(command);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        foreach (var (view, name) in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(page).ToHaveTitleAsync($"{name} — FallbackPlan on vault-host");
        }
    }

    [TestMethod]
    public async Task AnAddressNamingNoView_IsTitledByTheOverviewItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(machine: "vault-host");
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#nowhere");

        await Expect(page.Locator("#view-overview")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Overview — FallbackPlan on vault-host");
    }

    [TestMethod]
    public async Task BeforeTheMachineHasAnswered_AViewIsTitledWithoutIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new ServiceError(ServiceErrorReason.Unavailable, "The status is not ready."),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");

        await Expect(page.Locator("#view-jobs")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Jobs — FallbackPlan");
    }

    [TestMethod]
    public async Task SigningIn_AndOut_MovesTheTitleWithTheScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        var signedIn = false;
        var ready = Ready(machine: "vault-host");
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => signedIn
                ? Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = "1.100" }
                : Wire.Describe("ready") with { ContractVersion = "1.100" },
            LoginCommand => Login(),
            LogoutCommand => Logout(),
            _ when !signedIn => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            _ => ready(command),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Sign in");
        await Expect(page).ToHaveTitleAsync("Sign in — FallbackPlan");

        await page.FillAsync("#signin-user", "owner");
        await page.FillAsync("#signin-pass", "a local dev password");
        await page.ClickAsync("#signin-go");
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync("owner");
        await Expect(page).ToHaveTitleAsync("Overview — FallbackPlan on vault-host");

        await page.ClickAsync("#sign-out");
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Sign in — FallbackPlan");

        ServiceResult Login()
        {
            signedIn = true;
            return new SessionResult("tok-1", "owner", "owner", NowMs + 3_600_000, NowMs + 28_800_000);
        }

        ServiceResult Logout()
        {
            signedIn = false;
            return new AcknowledgedResult();
        }
    }

    [TestMethod]
    public async Task CreatingTheFirstAccount_TitlesThePageSo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("users_required"),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Create the first account");
        await Expect(page).ToHaveTitleAsync("Create the first account — FallbackPlan");
    }

    [TestMethod]
    public async Task SettingUp_TitlesThePage_ByEachStep_ForwardAndBack()
    {
        await using var harness = await DomHarness.StartAsync();
        var provisioned = false;
        harness.Clients.Client.Respond = command =>
        {
            switch (command)
            {
                case DescribeServiceCommand:
                    return Wire.Describe(provisioned ? "users_required" : "setup_required");
                case ProvisionInstallationCommand:
                    provisioned = true;
                    return new ConfigurationChangeResult(["This installation is set up."]);
                default:
                    return new AcknowledgedResult();
            }
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#setup-ack")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Set up this installation — FallbackPlan");

        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Choose the passphrase — FallbackPlan");

        await page.ClickAsync("[data-action=\"setup-back\"]");
        await Expect(page).ToHaveTitleAsync("Set up this installation — FallbackPlan");
        await page.ClickAsync("[data-action=\"setup-begin\"]");

        await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
        await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
        await page.ClickAsync("[data-action=\"setup-finish\"]");
        await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("Create the first account — FallbackPlan");
    }

    [TestMethod]
    public async Task OpenedWithoutItsKey_TheConsoleIsTitledByWhatItAsks()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(machine: "vault-host");
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl.Split('?')[0]);

        await Expect(page.Locator("#gate")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync("This console needs its key — FallbackPlan");
    }

    [TestMethod]
    public async Task ThePage_SaysItIsInEnglish()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready(machine: "vault-host");
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("html")).ToHaveAttributeAsync("lang", new Regex("^en(-|$)"));
    }

    private static Func<ServiceCommand, ServiceResult> Ready(string machine) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(machine, [], (ulong)NowMs, []),
            ListBackupSetsCommand => new BackupSetsResult([]),
            ListSnapshotsCommand => new SnapshotsResult([]),
            ListJobsCommand => new JobsResult([]),
            ListNoticesCommand => new NoticesResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListPairingsCommand => new PairingsResult([]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            _ => new AcknowledgedResult(),
        };
}
