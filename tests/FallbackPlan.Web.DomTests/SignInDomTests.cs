using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The sign-in arc (ADR-0045) walked by real keystrokes: the first-account
/// screen, the session the page then presents on every command, and the way
/// out. This gate shared the inertness hazard with setup — it is the screen
/// the invisible "Setup complete" modal froze — so its fields accepting real
/// input is part of what is under test. A service's contract version is a
/// number on each side of the point, so the console asks a service at 1.100
/// to be signed in to as it asks one at 1.16 (ADR-0045, its 2026-12 amendment).
/// Signing out draws the screen afresh, naming nobody (ADR-0036 Amendment 18).
/// From contract 1.115 the console knows a refusal for want of a session by
/// its mark, whatever its words (FR-USR-001, ADR-0045's 2026-12 amendment on
/// the wire), and by its words only from a service older than that.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SignInDomTests
{
    [TestMethod]
    public async Task AServicePastContractOneNinetyNine_ThatRefusesTheUnsignedIn_KeepsTheSignInScreen()
    {
        // As text, "1.100" sorts before "1.16"; as a version it comes after.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();

        // Signed out, the console asks the service again every thirty
        // seconds. Its answer, at 1.100 with nobody signed in, keeps the
        // sign-in up: the console was refused, and nothing since says it may
        // act as nobody.
        // A refusal after it would put the screen back at once, so what is
        // watched is whether it ever went away.
        await page.EvaluateAsync(
            "() => { window.signInHidden = false; new MutationObserver(() => { "
            + "if (document.getElementById('signin').hidden) window.signInHidden = true; })"
            + ".observe(document.getElementById('signin'), { attributes: true }); }");
        var answered = page.WaitForResponseAsync(response =>
            response.Url.EndsWith("/api/command", StringComparison.Ordinal)
            && (response.Request.PostData?.Contains("describe_service", StringComparison.Ordinal) ?? false));
        await page.Clock.RunForAsync(31_000);
        await answered;
        await Task.Delay(500);
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
        Assert.IsFalse(await page.EvaluateAsync<bool>("() => window.signInHidden"), "the sign-in screen went away and came back");
    }

    [TestMethod]
    public async Task AServiceAtOneFifteen_IsSignedInTo_ByTheRefusalsMark_WhateverItsWords()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.115" },
            _ => new ServiceError(ServiceErrorReason.Refused, "Cette connexion ne s'est pas identifiée.")
            {
                SessionRefusal = SessionRefusal.NotSignedIn,
            },
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
    }

    [TestMethod]
    public async Task ALapsedSessionAtOneFifteen_IsForgotten_ByTheRefusalsMark_WhateverItsWords()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            ResumeSessionCommand => new ServiceError(ServiceErrorReason.Refused, "Cette session n'est plus valable.")
            {
                SessionRefusal = SessionRefusal.NotCurrent,
            },
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.115" },
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();

        // The event stream forgets a lapsed session by a signal of its own,
        // whatever the words; held off, the answer's mark is the only way.
        await page.RouteAsync("**/api/events**", route => route.AbortAsync());
        await page.AddInitScriptAsync(
            """
            if (!sessionStorage.getItem("seeded")) {
              sessionStorage.setItem("seeded", "1");
              sessionStorage.setItem("fbp-session", "session-1");
            }
            """);
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
        Assert.IsNull(
            await page.EvaluateAsync<string?>("() => sessionStorage.getItem('fbp-session')"),
            "the page kept presenting a session the service called lapsed");
    }

    [TestMethod]
    public async Task AServiceAtOneFifteen_WhoseRefusalOnlySaysTheWords_DoesNotBringUpTheSignIn()
    {
        // A service at 1.115 marks the gate's refusals, so an unmarked one is
        // some other refusal, whatever it happens to say.
        await using var harness = await DomHarness.StartAsync();
        var refusing = false;
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = "1.115" },
            _ when Volatile.Read(ref refusing) => new ServiceError(
                ServiceErrorReason.Refused, "This connection has not signed in."),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync("owner");
        await page.EvaluateAsync(
            "() => { window.signInShown = false; new MutationObserver(() => { "
            + "if (!document.getElementById('signin').hidden) window.signInShown = true; })"
            + ".observe(document.getElementById('signin'), { attributes: true }); }");

        Volatile.Write(ref refusing, true);
        var refused = page.WaitForResponseAsync(response =>
            response.Url.EndsWith("/api/command", StringComparison.Ordinal)
            && !(response.Request.PostData?.Contains("describe_service", StringComparison.Ordinal) ?? true));
        await page.Clock.RunForAsync(31_000);
        await refused;
        await Task.Delay(500);

        Assert.IsFalse(
            await page.EvaluateAsync<bool>("() => window.signInShown"),
            "an unmarked refusal from a 1.115 service brought up the sign-in screen");
    }

    [TestMethod]
    public async Task AServiceAtOneFifteen_WhoseResumeOnlySaysNotCurrent_KeepsTheSession()
    {
        // The words of a lapsed session, unmarked, from a service that marks
        // a lapsed one: some other refusal, so the session is kept.
        await using var harness = await DomHarness.StartAsync();
        var refusing = false;
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = "1.115" },
            ResumeSessionCommand when Volatile.Read(ref refusing) => new ServiceError(
                ServiceErrorReason.Refused, "This session is not current; sign in again."),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/events**", route => route.AbortAsync());
        await page.AddInitScriptAsync(
            """
            if (!sessionStorage.getItem("seeded")) {
              sessionStorage.setItem("seeded", "1");
              sessionStorage.setItem("fbp-session", "session-1");
            }
            """);
        await page.Clock.InstallAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync("owner");

        Volatile.Write(ref refusing, true);
        var refused = page.WaitForResponseAsync(response =>
            response.Url.EndsWith("/api/command", StringComparison.Ordinal)
            && !(response.Request.PostData?.Contains("describe_service", StringComparison.Ordinal) ?? true));
        await page.Clock.RunForAsync(31_000);
        await refused;
        await Task.Delay(500);

        Assert.AreEqual(
            "session-1",
            await page.EvaluateAsync<string?>("() => sessionStorage.getItem('fbp-session')"),
            "an unmarked refusal from a 1.115 service made the page forget its session");
    }

    [TestMethod]
    public async Task SigningOut_ShowsTheSignInScreenAfresh_NamingNobody()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        var signedIn = false;
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => signedIn
                ? Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = "1.100" }
                : Wire.Describe("ready") with { ContractVersion = "1.100" },
            LoginCommand => Login(),
            LogoutCommand => Logout(),
            _ when !signedIn => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Sign in");
        await page.FillAsync("#signin-user", "owner");
        await page.FillAsync("#signin-pass", "a local dev password");
        await page.ClickAsync("#signin-go");
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync("owner");

        // The screen the next person meets names nobody: it is drawn afresh,
        // not kept from the last sign-in with the last person's name in it.
        await page.ClickAsync("#sign-out");
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
        Assert.AreEqual("", await page.InputValueAsync("#signin-user"));

        ServiceResult Login()
        {
            signedIn = true;
            return new SessionResult("tok-1", "owner", "owner", now + 3_600_000, now + 28_800_000);
        }

        ServiceResult Logout()
        {
            signedIn = false;
            return new AcknowledgedResult();
        }
    }

    [TestMethod]
    public async Task FirstAccount_CreateSignInAndOut_CarriesTheSessionInBetween()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var harness = await DomHarness.StartAsync();
        var signedIn = false;
        harness.Clients.Client.Respond = command =>
        {
            switch (command)
            {
                case DescribeServiceCommand:
                    return signedIn ? Wire.Describe("ready", signedInUser: "owner") : Wire.Describe("users_required");
                case CreateUserCommand:
                    return new AcknowledgedResult();
                case LoginCommand:
                    signedIn = true;
                    return new SessionResult("tok-1", "owner", "owner", now + 3_600_000, now + 28_800_000);
                case LogoutCommand:
                    signedIn = false;
                    return new AcknowledgedResult();
                default:
                    return new AcknowledgedResult();
            }
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        // users_required shows the first-account variant of the gate. The
        // heading, specifically — the submit button repeats the same words,
        // so the bare text would match two elements.
        await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Create the first account");

        await page.FillAsync("#signin-user", "owner");
        await page.FillAsync("#signin-pass", "a local dev password");
        await page.ClickAsync("#signin-go");

        // Creation precedes login, and login mints the session.
        await harness.ReceivedAsync<CreateUserCommand>(created => created.Name == "owner");
        await harness.ReceivedAsync<LoginCommand>(login => login.User == "owner");

        // The gate yields, the chrome names who is acting…
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync("owner");

        // …and every subsequent exchange presents the session: the console
        // injects resume_session ahead of each relayed command.
        var resumed = await harness.ReceivedAsync<ResumeSessionCommand>();
        Assert.AreEqual("tok-1", resumed.Token);

        await page.ClickAsync("#sign-out");
        await harness.ReceivedAsync<LogoutCommand>();
        await Expect(page.Locator("#signin")).ToBeVisibleAsync();
    }
}
