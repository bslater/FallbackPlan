using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The page that asks for its key, the sign-in screen and the setup ceremony,
/// read in the pseudo-localised culture (NFR-UX-002, ADR-0237 Amendment 21): a
/// browser asking for <c>qps-ploc</c> opens the console without its key; meets
/// the first account's screen and has the account refused by the service, the
/// sign-in refused in its words and answered in none, the console process
/// dropping it and the screen held while it works; meets the sign-in screen;
/// walks setup's three steps with the meter answering each band and not
/// answering at all, and a confirmation that does not match; has the passphrase
/// refused by the console process in its words and in none, dropped and held;
/// on the account step has a password the console finds wanting, one that is
/// the passphrase and a confirmation that does not match, then the account
/// refused by the service in its words and in none, the console process
/// dropping it, answering the service is not listening in its words and in
/// none, failing in its words and in none and refusing the page's key, and
/// held; and ends setup both with an account to create and without. No word is
/// cut short and none is English the page wrote. What the service and the
/// console process say is their own; a command, a status code and what the
/// console prints are as they came. Each gate, each report and each toast said
/// from the words is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26), and nothing inside it marks itself; a
/// toast wholly the service's or the console process's words is read in the
/// words' language too, as a service at 1.117 and its console answer in the
/// words' language (ADR-0238 §4). Each heading, line, label, button, title and
/// toast said from the words is one word whole. A browser naming no language
/// reads the same parts in English, unmarked. This does not establish
/// FR-USR-001, which <see cref="SetupCeremonyDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class GatesPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, label, button, h1, h3, .rst-step")) line.append(" ");
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>The lines of a part said from the words, and the words in bold inside them, each of which is one word whole.</summary>
    private const string WholeParts =
        ":is(h1, h3, b, .gate-card > p, .setup-facts li, .setup-band, #setup-match p, .check-row, label, button)";

    private const string StrongPassphrase = "Vault-Door-19-Kestrel-Harbour";

    private const string OwnerPassword = "Owner-Pass-42";

    private const string Refusal = "that name is taken";

    private const string LoginRefusal = "that account and password do not match";

    private const string ConsoleSays = "the console could not reach the service";

    private const string Broken = "the console's command channel closed";

    private const string ConsoleDetail = "that passphrase is too short";

    private const string Finding = "add a second digit";

    private const string PasswordFinding = "use at least ten characters";

    private const string Line = "This installation is set up.";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, LoginRefusal, ConsoleSays, Broken, ConsoleDetail, Finding, PasswordFinding, Line, "fallbackplan-web", "console", "500",
    ];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        /// <summary>What the installation is: set up and needing its first account (<c>first</c>), set up with accounts (<c>signin</c>), or not yet set up.</summary>
        public string Mode { get; set; } = "setup";

        public bool Provisioned { get; set; }

        /// <summary>Whether provisioning leaves the installation ready with no first account to create.</summary>
        public bool StraightToReady { get; set; }

        public string? Owner { get; set; }

        public bool CreateRefused { get; set; }

        /// <summary>How the service answers a sign-in: <c>refused</c>, <c>sessionless</c>, or with a session.</summary>
        public string? Login { get; set; }

        /// <summary>How the console process answers an account's creation or a sign-in itself, or null to let it answer.</summary>
        public string? Console { get; set; }

        /// <summary>How the console process answers the passphrase's setting itself, or null to let it answer.</summary>
        public string? Setup { get; set; }

        /// <summary>Held, the service answers no provisioning, account or sign-in until it is released.</summary>
        public TaskCompletionSource? Held { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(Service service) => command =>
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (command is ProvisionInstallationCommand or CreateUserCommand or LoginCommand)
        {
            service.Held?.Task.Wait(TimeSpan.FromSeconds(30));
        }

        return command switch
        {
            DescribeServiceCommand when service.Mode == "signin" => Wire.Describe("ready") with { ContractVersion = "1.115" },
            DescribeServiceCommand when service.Mode == "first" => Wire.Describe("users_required") with { ContractVersion = Wire.Contract },
            DescribeServiceCommand => Wire.Describe(
                !service.Provisioned ? "setup_required"
                : service.StraightToReady || service.Owner is not null ? "ready" : "users_required",
                signedInUser: service.Owner) with { ContractVersion = Wire.Contract },
            _ when service.Mode == "signin" => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in.")
            {
                SessionRefusal = SessionRefusal.NotSignedIn,
            },
            ProvisionInstallationCommand => Provision(service),
            CreateUserCommand when service.CreateRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
            CreateUserCommand create => Create(service, create.Name, now),
            LoginCommand when service.Login == "refused" => new ServiceError(ServiceErrorReason.Refused, LoginRefusal),
            LoginCommand when service.Login == "sessionless" => new AcknowledgedResult(),
            LoginCommand login => new SessionResult("tok-1", login.User, "Owner", now + 3_600_000, now + 28_800_000),
            GetStatusCommand => new StatusResult("vm", [], (ulong)now, []),
            ListBackupSetsCommand => new BackupSetsResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            _ => new AcknowledgedResult(),
        };
    };

    private static ConfigurationChangeResult Provision(Service service)
    {
        service.Provisioned = true;
        return new ConfigurationChangeResult([Line]);
    }

    private static UserListResult Create(Service service, string name, long now)
    {
        if (service.Mode == "setup") service.Owner = name;
        return new UserListResult([new UserDescriptor(name, "Owner", now, IsOwner: true)]);
    }

    private static Task AnswerAsync(IRoute route, int status, object? body) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status, ContentType = "application/json", Body = body is null ? "" : JsonSerializer.Serialize(body),
        });

    /// <summary>The console process's answer to an account's creation or a sign-in, as the test has set it to give it, or its own.</summary>
    private static async Task CommandAsync(IRoute route, Service service)
    {
        var asked = route.Request.PostData ?? "";
        var console = asked.Contains("\"command\":\"create_user\"", StringComparison.Ordinal)
            || asked.Contains("\"command\":\"login\"", StringComparison.Ordinal) ? service.Console : null;
        switch (console)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "said":
                await AnswerAsync(route, 503, new Dictionary<string, string> { ["kind"] = "service_unreachable", ["message"] = ConsoleSays });
                return;
            case "silent":
                await AnswerAsync(route, 503, null);
                return;
            case "broken":
                await AnswerAsync(route, 500, new Dictionary<string, string> { ["message"] = Broken });
                return;
            case "mute":
                await AnswerAsync(route, 500, null);
                return;
            case "token":
                await AnswerAsync(route, 401, null);
                return;
            default:
                await AnswerAsync(route, 200, new Dictionary<string, string> { ["result"] = "error" });
                return;
        }
    }

    /// <summary>The console process's answer to the passphrase's setting, as the test has set it to give it, or its own.</summary>
    private static async Task SetupAsync(IRoute route, Service service)
    {
        switch (service.Setup)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "weak":
                await AnswerAsync(route, 200, new Dictionary<string, string> { ["outcome"] = "weak", ["detail"] = ConsoleDetail });
                return;
            default:
                await AnswerAsync(route, 200, new Dictionary<string, string> { ["outcome"] = "refused" });
                return;
        }
    }

    private static string Candidate(IRoute route) =>
        JsonDocument.Parse(route.Request.PostData ?? "{}").RootElement.GetProperty("candidate").GetString() ?? "";

    /// <summary>The meter's verdict on a passphrase, a band for each of the walk's candidates, or no answer at all.</summary>
    private static async Task StrengthAsync(IRoute route)
    {
        var candidate = Candidate(route);
        if (candidate == "unreached")
        {
            await route.AbortAsync();
            return;
        }

        var (band, score) = candidate switch { "a" => ("too_short", 5), "ab" => ("weak", 30), "abc" => ("fair", 60), _ => ("strong", 90) };
        var acceptable = band == "strong";
        await AnswerAsync(route, 200, new { band, score, acceptable, findings = acceptable ? Array.Empty<string>() : [Finding] });
    }

    /// <summary>The account policy's verdict on a password: wanting for one, acceptable for any other.</summary>
    private static async Task PasswordAsync(IRoute route)
    {
        var acceptable = Candidate(route) != "short";
        await AnswerAsync(route, 200, new { acceptable, findings = acceptable ? Array.Empty<string>() : [PasswordFinding] });
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness, Service service)
    {
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/command", route => CommandAsync(route, service));
        await page.RouteAsync("**/api/setup", route => SetupAsync(route, service));
        await page.RouteAsync("**/api/passphrase-strength", StrengthAsync);
        await page.RouteAsync("**/api/password-check", PasswordAsync);
        await page.GotoAsync(harness.TokenedUrl);
        return page;
    }

    /// <summary>Holds a line said from the words to one word, whatever its holes hold, so none of its sentences is joined to the next outside the words.</summary>
    private static void WholeWord(string said)
    {
        Assert.StartsWith("\u27e6", said, StringComparison.Ordinal);
        var depth = 0;
        for (var at = 0; at < said.Length; at++)
        {
            depth += said[at] == '\u27e6' ? 1 : said[at] == '\u27e7' ? -1 : 0;
            if (depth == 0) Assert.AreEqual(said.Length - 1, at, $"the word that opens '{said}' closes before its end");
        }
    }

    /// <summary>The one toast on show, its words and its Dismiss, let go once read; one wholly an answer is marked whole too, from a service at 1.117.</summary>
    private static async Task<string> ToastAsync(IPage page, bool pseudo, bool fromTheWords = true)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(1);
        if (pseudo && fromTheWords)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture);
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
            WholeWord(await shown.Locator(".toast-text").TextContentAsync() ?? "");
        }
        else if (pseudo)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture,
                "a toast wholly the service's or the console process's answer is in the words' language");
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
        }
        else
        {
            Assert.IsNull(await shown.GetAttributeAsync("lang"));
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
        }
        var said = await shown.TextContentAsync() ?? "";
        await shown.Locator(".toast-dismiss").ClickAsync();
        await Expect(shown).ToHaveCountAsync(0);
        return said;
    }

    /// <summary>Walks every gate, reading each part at <paramref name="read"/>, and returns the titles and toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IBrowserContext context, DomHarness harness, Service service, bool pseudo,
        Func<IPage, string, string, Task> read)
    {
        var said = new List<string>();
        async Task TitleAsync(IPage page)
        {
            var title = await page.TitleAsync();
            if (pseudo) WholeWord(title);
            said.Add(title);
        }

        var keyless = await context.NewPageAsync();
        await keyless.GotoAsync($"{harness.Console.BaseAddress}");
        await read(keyless, "the key", "#gate");
        await TitleAsync(keyless);
        await keyless.CloseAsync();

        service.Mode = "first";
        var first = await OpenAsync(context, harness, service);
        await Expect(first.Locator("#signin-go")).ToBeVisibleAsync();
        await TitleAsync(first);
        await read(first, "first account", "#signin");
        var go = first.Locator("#signin-go");
        async Task SignInAsync(string part)
        {
            await first.FillAsync("#signin-user", "owner");
            await first.FillAsync("#signin-pass", OwnerPassword);
            await go.ClickAsync();
            await Expect(go).ToBeEnabledAsync();
            await Expect(first.Locator("#signin-said p")).ToHaveCountAsync(1);
            await read(first, part, "#signin");
        }
        service.CreateRefused = true;
        await SignInAsync("first account, refused");
        service.CreateRefused = false;
        service.Login = "refused";
        await SignInAsync("first account, not signed in");
        service.Login = "sessionless";
        await SignInAsync("first account, nothing said");
        service.Console = "dropped";
        await SignInAsync("first account, dropped");
        service.Console = null;
        service.Held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await first.FillAsync("#signin-user", "owner");
        await first.FillAsync("#signin-pass", OwnerPassword);
        await go.ClickAsync();
        await Expect(go).ToBeDisabledAsync();
        await read(first, "first account, working", "#signin");
        service.Held.SetResult();
        service.Held = null;
        await Expect(go).ToBeEnabledAsync();
        await first.CloseAsync();
        service.Login = null;

        service.Mode = "signin";
        var again = await OpenAsync(context, harness, service);
        await Expect(again.Locator("#signin-go")).ToBeVisibleAsync();
        await TitleAsync(again);
        await read(again, "sign in", "#signin");
        await again.CloseAsync();

        service.Mode = "setup";
        var page = await OpenAsync(context, harness, service);
        await Expect(page.Locator("#setup-ack")).ToBeVisibleAsync();
        await TitleAsync(page);
        await read(page, "setup, what this is", "#setup");
        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
        await TitleAsync(page);
        await read(page, "setup, passphrase", "#setup");
        await page.FillAsync("#setup-pass", "unreached");
        said.Add(await ToastAsync(page, pseudo));
        foreach (var (candidate, band) in new[] { ("a", "too_short"), ("ab", "weak"), ("abc", "fair"), (StrongPassphrase, "strong") })
        {
            await page.FillAsync("#setup-pass", candidate);
            await Expect(page.Locator($"#setup-meter .meter-{band}")).ToHaveCountAsync(1);
            await read(page, $"setup, {band}", "#setup");
        }
        await page.FillAsync("#setup-confirm", "x");
        await Expect(page.Locator("#setup-match p")).ToHaveCountAsync(1);
        await read(page, "setup, not matching", "#setup");
        await page.FillAsync("#setup-confirm", StrongPassphrase);
        var finish = page.Locator("[data-action=\"setup-finish\"]");
        foreach (var (answer, fromTheWords) in new[] { ("weak", false), ("refused", true), ("dropped", true) })
        {
            await Expect(finish).ToBeEnabledAsync();
            service.Setup = answer;
            await finish.ClickAsync();
            said.Add(await ToastAsync(page, pseudo, fromTheWords));
        }
        service.Setup = null;
        await Expect(finish).ToBeEnabledAsync();
        service.Held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await finish.ClickAsync();
        await Expect(finish).ToBeDisabledAsync();
        await read(page, "setup, setting", "#setup");
        service.Held.SetResult();
        service.Held = null;

        await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
        await TitleAsync(page);
        await read(page, "setup, account", "#setup");
        var rules = page.Locator("#setup-account-rules li");
        await page.FillAsync("#setup-user", "owner");
        await page.FillAsync("#setup-user-pass", "short");
        await Expect(rules).ToHaveTextAsync([PasswordFinding]);
        await read(page, "setup, account, wanting", "#setup");
        await page.FillAsync("#setup-user-pass", StrongPassphrase);
        await Expect(rules).ToHaveCountAsync(1);
        await Expect(rules).Not.ToHaveTextAsync([PasswordFinding]);
        await read(page, "setup, account, the passphrase", "#setup");
        await page.FillAsync("#setup-user-pass", OwnerPassword);
        await Expect(rules).ToHaveCountAsync(0);
        await page.FillAsync("#setup-user-confirm", "x");
        await Expect(rules).ToHaveCountAsync(1);
        await read(page, "setup, account, not matching", "#setup");
        await page.FillAsync("#setup-user-confirm", OwnerPassword);
        var create = page.Locator("[data-action=\"setup-create-user\"]");
        await Expect(create).ToBeEnabledAsync();
        service.CreateRefused = true;
        await create.ClickAsync();
        said.Add(await ToastAsync(page, pseudo, fromTheWords: false));
        service.CreateRefused = false;
        foreach (var (console, fromTheWords) in new[]
                 {
                     ("nothing", true), ("dropped", true), ("said", false), ("silent", true), ("broken", false), ("mute", true), ("token", true),
                 })
        {
            await Expect(create).ToBeEnabledAsync();
            service.Console = console;
            await create.ClickAsync();
            said.Add(await ToastAsync(page, pseudo, fromTheWords));
        }
        service.Console = null;

        // The key refused, the page stands behind the gate that asks for it,
        // and a person opens the console again by its address; the walk lets
        // the gate down instead, so the account step can go on.
        await page.EvaluateAsync("() => { document.getElementById('gate').hidden = true; }");
        await Expect(create).ToBeEnabledAsync();
        service.Held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await create.ClickAsync();
        await Expect(create).ToBeDisabledAsync();
        await read(page, "setup, account, creating", "#setup");
        service.Held.SetResult();
        service.Held = null;
        await read(page, "setup, complete", "#report");
        await page.CloseAsync();

        service.Provisioned = false;
        service.StraightToReady = true;
        service.Owner = null;
        var straight = await OpenAsync(context, harness, service);
        await straight.CheckAsync("#setup-ack");
        await straight.ClickAsync("[data-action=\"setup-begin\"]");
        await straight.FillAsync("#setup-pass", StrongPassphrase);
        await straight.FillAsync("#setup-confirm", StrongPassphrase);
        await straight.ClickAsync("[data-action=\"setup-finish\"]");
        await read(straight, "setup, complete with no account to create", "#report");
        await straight.CloseAsync();
        return said;
    }

    [TestMethod]
    public async Task TheGates_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(IPage page, string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(region), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
            foreach (var line in await region.Locator(WholeParts).AllTextContentsAsync()) WholeWord(line.Trim());
            Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture, part);
        }

        said.AddRange((await WalkAsync(context, harness, service, pseudo: true, ReadAsync)).Select(line => ("title or toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-gates-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
    }

    [TestMethod]
    public async Task TheGates_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        await using var context = await BrowserSession.NewContextAsync();
        const string First = "Create the first account";

        async Task ReadAsync(IPage page, string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            var signInSaid = region.Locator("#signin-said");
            var rules = region.Locator("#setup-account-rules li");
            var finish = region.Locator("[data-action=\"setup-finish\"]");
            var create = region.Locator("[data-action=\"setup-create-user\"]");
            switch (part)
            {
                case "the key":
                    await Expect(region.Locator("h1")).ToHaveTextAsync("This console needs its key");
                    await Expect(region.Locator("p")).ToHaveTextAsync(
                    [
                        "Every run of fallbackplan-web prints a URL carrying a fresh access token. Open the console through that URL — the "
                        + "address alone is deliberately not enough, so a stray page on this machine cannot read your backups.",
                        "Look for the line starting console in the terminal that launched it.",
                    ]);
                    await Expect(region.Locator("code")).ToHaveTextAsync(["fallbackplan-web", "console"]);
                    break;
                case "first account":
                    await Expect(region.Locator("h1")).ToHaveTextAsync(First);
                    await Expect(region.Locator("p.muted")).ToHaveTextAsync(
                        "This installation is set up and has no accounts yet. The first account is its owner: it cannot be deleted, and "
                        + "for now only it may add or remove other accounts. Until one exists, anyone who can reach this service is "
                        + "indistinguishable from anyone else.");
                    await Expect(region.Locator("p.muted b")).ToHaveTextAsync("owner");
                    await Expect(region.Locator("label")).ToHaveTextAsync(["Account name", "Password"]);
                    await Expect(region.Locator("#signin-go")).ToHaveTextAsync(First);
                    await Expect(signInSaid).ToHaveTextAsync("");
                    break;
                case "first account, refused":
                    await Expect(signInSaid).ToHaveTextAsync(Refusal);
                    break;
                case "first account, not signed in":
                    await Expect(signInSaid).ToHaveTextAsync(LoginRefusal);
                    break;
                case "first account, nothing said":
                    await Expect(signInSaid).ToHaveTextAsync("That did not work.");
                    break;
                case "first account, dropped":
                    await Expect(signInSaid).ToHaveTextAsync("The console process stopped answering.");
                    break;
                case "first account, working":
                    await Expect(region.Locator("#signin-go")).ToHaveTextAsync("Working…");
                    await Expect(signInSaid).ToHaveTextAsync("");
                    break;
                case "sign in":
                    await Expect(region.Locator("h1")).ToHaveTextAsync("Sign in");
                    await Expect(region.Locator("p.muted")).ToHaveTextAsync(
                        "This service knows who is acting. Signing in is what makes a restore attributable to a person and lets one "
                        + "person be revoked without affecting anybody else.");
                    await Expect(region.Locator("label")).ToHaveTextAsync(["Account name", "Password"]);
                    await Expect(region.Locator("#signin-go")).ToHaveTextAsync("Sign in");
                    break;
                case "setup, what this is":
                    await Expect(region.Locator(".rst-step")).ToHaveTextAsync(["What this is", "Passphrase", "Account"]);
                    await Expect(region.Locator("h1")).ToHaveTextAsync("Set up this installation");
                    await Expect(region.Locator(".setup-card > p")).ToHaveTextAsync(
                    [
                        "FallbackPlan is not protecting anything yet. It needs one passphrase, and everything else follows from it.",
                        "Write it down and put it somewhere safe before you continue. A password manager, or paper somewhere only you "
                        + "can reach.",
                    ]);
                    await Expect(region.Locator(".setup-facts li")).ToHaveTextAsync(
                    [
                        "The passphrase is the master key for this installation. Every key protecting your backups is derived from it.",
                        "It is never stored — not on this machine, not in the backup, not anywhere. This service will be able to add to "
                        + "your backup history and see its structure, but it will never be able to read your files back.",
                        "It can never be changed. There is no reset and no export.",
                        "If you lose it, every backup this installation ever makes is permanently unrecoverable. Nobody can recover it "
                        + "for you — not us, not support, not with the machine in front of them.",
                    ]);
                    await Expect(region.Locator(".setup-facts b")).ToHaveTextAsync(
                    [
                        "The passphrase is the master key for this installation.", "It is never stored", "It can never be changed.",
                        "If you lose it, every backup this installation ever makes is permanently unrecoverable.",
                    ]);
                    await Expect(region.Locator(".check-row")).ToHaveTextAsync(
                        "I understand that losing this passphrase loses the backup, permanently.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Choose the passphrase"]);
                    break;
                case "setup, passphrase":
                    await Expect(region.Locator(".rst-step")).ToHaveTextAsync(["What this is ✓", "Passphrase", "Account"]);
                    await Expect(region.Locator(".rst-step [role=\"img\"]")).ToHaveAttributeAsync("aria-label", "done");
                    await Expect(region.Locator("h1")).ToHaveTextAsync("Choose the passphrase");
                    await Expect(region.Locator(".setup-card > p")).ToHaveTextAsync(
                    [
                        "At least 16 characters, with an uppercase letter, two digits and a special character. Several unrelated words "
                        + "you will remember beat a short string of symbols you will not.",
                    ]);
                    await Expect(region.Locator("label")).ToHaveTextAsync(["Passphrase", "The same passphrase, again"]);
                    await Expect(region.Locator("#setup-pass")).ToHaveAttributeAsync("placeholder", "the passphrase for this installation");
                    await Expect(region.Locator("#setup-confirm")).ToHaveAttributeAsync("placeholder", "the same passphrase, again");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["‹ Back", "Set the passphrase"]);
                    await Expect(region.Locator("#setup-found")).ToHaveTextAsync("");
                    break;
                case "setup, too_short":
                case "setup, weak":
                case "setup, fair":
                    var band = part["setup, ".Length..].Replace('_', ' ');
                    await Expect(region.Locator(".setup-band")).ToHaveTextAsync($"Strength: {band} — refused.");
                    await Expect(region.Locator(".setup-findings li")).ToHaveTextAsync([Finding]);
                    break;
                case "setup, strong":
                    await Expect(region.Locator(".setup-band")).ToHaveTextAsync("Strength: strong — accepted.");
                    await Expect(region.Locator(".setup-findings li")).ToHaveCountAsync(0);
                    break;
                case "setup, not matching":
                    await Expect(region.Locator("#setup-match")).ToHaveTextAsync("These do not match. Type the same passphrase in both fields.");
                    break;
                case "setup, setting":
                    await Expect(finish).ToHaveTextAsync("Setting…");
                    break;
                case "setup, account":
                    await Expect(region.Locator(".rst-step")).ToHaveTextAsync(["What this is ✓", "Passphrase ✓", "Account"]);
                    await Expect(region.Locator("h1")).ToHaveTextAsync(First);
                    await Expect(region.Locator(".setup-card > p")).ToHaveTextAsync(
                    [
                        "The installation is set up. Actions on it are recorded against a person, so it needs its owner account — this one.",
                    ]);
                    await Expect(region.Locator("label")).ToHaveTextAsync(
                    [
                        "Account name",
                        "Password — at least 10 characters, with an uppercase letter, two digits and a special character; not the "
                        + "installation passphrase",
                        "Confirm password",
                    ]);
                    await Expect(create).ToHaveTextAsync("Create User");
                    break;
                case "setup, account, wanting":
                    await Expect(rules).ToHaveTextAsync([PasswordFinding]);
                    break;
                case "setup, account, the passphrase":
                    await Expect(rules).ToHaveTextAsync(["The password must not be the installation passphrase. Choose another password."]);
                    break;
                case "setup, account, not matching":
                    await Expect(rules).ToHaveTextAsync(["The two passwords do not match. Type the same password in both fields."]);
                    break;
                case "setup, account, creating":
                    await Expect(create).ToHaveTextAsync("Creating…");
                    break;
                default:
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Setup complete");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Line);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Close"]);
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "This console needs its key — FallbackPlan",
                $"{First} — FallbackPlan",
                "Sign in — FallbackPlan",
                "Set up this installation — FallbackPlan",
                "Choose the passphrase — FallbackPlan",
                "The passphrase meter could not be reached; 'Set the passphrase' stays off until it answers.Dismiss",
                $"{ConsoleDetail}Dismiss",
                "Setup did not complete.Dismiss",
                "The console process stopped answering.Dismiss",
                $"{First} — FallbackPlan",
                $"{Refusal}Dismiss",
                "The account was not created.Dismiss",
                "The console process stopped answering.Dismiss",
                $"{ConsoleSays}Dismiss",
                "The service is not listening.Dismiss",
                $"{Broken}Dismiss",
                "The console answered 500.Dismiss",
                "Token refused.Dismiss",
            },
            await WalkAsync(context, harness, service, pseudo: false, ReadAsync));
    }
}
