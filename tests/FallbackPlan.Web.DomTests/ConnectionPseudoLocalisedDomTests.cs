using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the page says when nothing answers, what it titles itself, and what the
/// service settings' save answers, read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 20): a browser asking for <c>qps-ploc</c>
/// reads the banner before any service has answered and after one stopped
/// answering; the page's title on a view, with the machine whose service
/// answers and before it has; a command the console process drops, that it
/// answers the service is not listening in its words and in none, and that it
/// fails in its words and in none; and the service settings saved with the
/// pool's width not a number, refused, said back by the service and saved with
/// nothing said. No word is cut short and none is English the page wrote. What
/// the service and the console process say is their own; a machine's name, a
/// command as the command line spells it and a status code are as they came.
/// The banner and each toast said from the words are read in the words'
/// language, the language the page is declared in (ADR-0237 Amendment 26), and
/// nothing inside them marks itself; a toast wholly the service's or the
/// console process's words is read in the words' language too, as a service at
/// 1.117 and its console answer in the words' language (ADR-0238 §4), and each
/// toast said from the words is one word whole. A browser naming no language
/// reads the same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ConnectionPseudoLocalisedDomTests
{
    private const string Machine = "vault-host";

    private const string Refusal = "the service is read-only now";

    private const string ConsoleSays = "the console could not reach the service";

    private const string Broken = "the console's command channel closed";

    private const string Changed = "Background window is now 22:00-06:00.";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied = [Refusal, ConsoleSays, Broken, Changed, "fallbackplan-agent run", Machine, "500"];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        /// <summary>How the console process answers the next verification itself, or null to let it answer.</summary>
        public string? Console { get; set; }

        public bool Refuses { get; set; }

        public bool SaysNothing { get; set; }

        public bool Answers { get; set; } = true;
    }

    private static Func<ServiceCommand, ServiceResult> Answers(Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = Wire.Contract },
        GetStatusCommand => new StatusResult(Machine, [], (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), []),
        ListBackupSetsCommand => new BackupSetsResult([]),
        ListDestinationsCommand => new DestinationsResult([]),
        GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
        UpdateServiceSettingsCommand when service.Refuses => new ServiceError(ServiceErrorReason.Refused, Refusal),
        UpdateServiceSettingsCommand when service.SaysNothing => new ConfigurationChangeResult([]),
        UpdateServiceSettingsCommand => new ConfigurationChangeResult([Changed]),
        _ => new AcknowledgedResult(),
    };

    /// <summary>The console process's answer to a command, as the test has set it to give it, or its own.</summary>
    private static async Task CommandAsync(IRoute route, Service service)
    {
        if (!service.Answers)
        {
            await route.AbortAsync();
            return;
        }
        var asked = route.Request.PostData ?? "";
        var console = asked.Contains("\"command\":\"verify\"", StringComparison.Ordinal) ? service.Console : null;
        switch (console)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "said":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 503, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = "service_unreachable", ["message"] = ConsoleSays }),
                });
                return;
            case "silent":
                await route.FulfillAsync(new RouteFulfillOptions { Status = 503, Body = "" });
                return;
            case "broken":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 500, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["message"] = Broken }),
                });
                return;
            default:
                await route.FulfillAsync(new RouteFulfillOptions { Status = 500, Body = "" });
                return;
        }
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

    /// <summary>Walks every part, reading each at <paramref name="read"/>, and returns the toasts and titles raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IBrowserContext context, DomHarness harness, Service service, bool pseudo,
        Func<IPage, string, string, Task> read)
    {
        var said = new List<string>();

        service.Answers = false;
        var unanswered = await context.NewPageAsync();
        await unanswered.RouteAsync("**/api/command", route => CommandAsync(route, service));
        await unanswered.GotoAsync($"{harness.TokenedUrl}#overview");
        await read(unanswered, "never answered", "#stale-banner");
        said.Add(await unanswered.TitleAsync());
        await unanswered.CloseAsync();
        service.Answers = true;

        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/command", route => CommandAsync(route, service));
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#view-maintenance [data-action=\"verify\"]")).ToBeVisibleAsync();
        await Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex(Machine));
        said.Add(await page.TitleAsync());

        foreach (var (console, fromTheWords) in new[] { ("dropped", true), ("said", true), ("silent", true), ("broken", false), ("mute", true) })
        {
            service.Console = console;
            await page.ClickAsync("#view-maintenance [data-action=\"verify\"]");
            said.Add(await ToastAsync(page, pseudo, fromTheWords));
            if (console == "dropped") await read(page, "stopped answering", "#stale-banner");
            service.Console = null;
            await Expect(page.Locator("#stale-banner")).ToBeHiddenAsync(new() { Timeout = 15_000 });
        }

        await page.EvaluateAsync("() => { location.hash = '#config'; }");
        await Expect(page.Locator("[data-action=\"svc-settings-save\"]")).ToBeVisibleAsync();
        await page.FillAsync("#svc-max-backups", "two");
        await page.ClickAsync("[data-action=\"svc-settings-save\"]");
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#svc-max-backups", "2");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"svc-settings-save\"]");
        said.Add(await ToastAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"svc-settings-save\"]");
        said.Add(await ToastAsync(page, pseudo, fromTheWords: false));
        service.SaysNothing = true;
        await page.ClickAsync("[data-action=\"svc-settings-save\"]");
        said.Add(await ToastAsync(page, pseudo));
        service.SaysNothing = false;
        return said;
    }

    [TestMethod]
    public async Task WhatThePageSaysWhenNothingAnswers_AndItsTitle_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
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
            var line = (await region.TextContentAsync() ?? "").Trim();
            WholeWord(line);
            said.Add((part, line));
        }

        var walked = await WalkAsync(context, harness, service, pseudo: true, ReadAsync);
        WholeWord(walked[0]);
        WholeWord(walked[1]);
        said.AddRange(walked.Select(line => ("toast or title", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-connection-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
    }

    [TestMethod]
    public async Task WhatThePageSaysWhenNothingAnswers_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        await using var context = await BrowserSession.NewContextAsync();

        async Task ReadAsync(IPage page, string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region).ToHaveTextAsync(part == "never answered"
                ? "No service has answered yet. Start it with `fallbackplan-agent run`, and this page will attach on its own."
                : "Service unreachable — everything below is as of last contact, just now. The console keeps retrying.");
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "Overview — FallbackPlan",
                $"Maintenance — FallbackPlan on {Machine}",
                "Service unreachable — The console process stopped answering.Dismiss",
                $"Service unreachable — {ConsoleSays}Dismiss",
                "Service unreachable — The service is not listening.Dismiss",
                $"{Broken}Dismiss",
                "The console answered 500.Dismiss",
                "The pool's width is a whole number, 1 to 5.Dismiss",
                $"The service refused the settings: {Refusal}Dismiss",
                $"{Changed}Dismiss",
                "Settings saved.Dismiss",
            },
            await WalkAsync(context, harness, service, pseudo: false, ReadAsync));
    }
}
