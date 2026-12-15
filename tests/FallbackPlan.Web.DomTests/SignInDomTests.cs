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
        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Sign in");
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
        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Create the first account");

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
