using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Notices view read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 1): a browser asking for <c>qps-ploc</c> reads the view's heading,
/// its lead, its buttons for every kind of notice, how long ago each was raised
/// and acknowledged, and both of its empty states in it, with no word cut short
/// and none the page wrote in English. A notice's message is the service's,
/// quoted as it came, and a moment's date is the browser's own formatting. The
/// view is read in the words' language, the language the page is declared in
/// (ADR-0237 Amendment 26). A browser naming no language reads it in English,
/// unmarked. A notice's message is marked with the language the service said it
/// in, where that is not the words', and one kept before notices said a
/// language is marked as of a language not known (ADR-0238 Amendment 2).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class NoticesPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    private const string Repository = "0123456789abcdef0123456789abcdef";

    /// <summary>The view as a person reads it: its words on show and each name a control or region is given.</summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-notices");
          return [view.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>Each moment the browser formatted for a notice's title, which is the platform's to say.</summary>
    private const string DatesScript =
        """() => [...document.querySelectorAll("#view-notices .notice [title]")].map(el => el.getAttribute("title"))""";

    private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static NoticeDescriptor[] Pending(ulong now) =>
    [
        new("n-1", "replica-behind", "Replica 'vault' is behind.", now, null),
        new("n-2", "staging-retirable:set-1", "The staging archive of 'docs' can be retired.", now - 5 * 60_000UL, null),
        new("n-3", "restore-unfinished:run-7", "A restore of 'docs' stopped before it finished.", now - 3 * 3_600_000UL, null),
        new("n-4", "format-upgradable:set-1", "The set 'docs' can move to a newer format.", now - 3 * 86_400_000UL, null),
        new("n-5", $"replica-claimed:{Repository}", "'rebuilt-laptop' claimed a replica.", now, null),
        new("n-6", "files-not-backed-up", "Some files of 'docs' were not backed up.", now, null, SetId: "set-1", NamesWithheld: 3),
    ];

    private static NoticeDescriptor[] Acknowledged(ulong now) =>
    [
        new("n-0", "replica-behind", "Replica 'office' was behind.", now - 2 * 86_400_000UL, now - 3_600_000UL),
    ];

    private static Func<ServiceCommand, ServiceResult> Listing(Func<bool, NoticeDescriptor[]> notices) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner) with { SignedInRole = "Owner" },
        ListNoticesCommand list => new NoticesResult(notices(list.IncludeAcknowledged)),
        _ => new AcknowledgedResult(),
    };

    [TestMethod]
    public async Task TheNoticesView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)NowMs;
        harness.Clients.Client.Respond = Listing(history => history ? [.. Acknowledged(now), .. Pending(now)] : Pending(now));

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#notices");

        var said = new List<(string Verb, string Line)>();
        var names = new List<string>([Owner, .. Pending(now).Select(notice => notice.Message), .. Acknowledged(now).Select(notice => notice.Message)]);
        var rows = page.Locator("#view-notices .notice");
        await Expect(rows).ToHaveCountAsync(Pending(now).Length);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("pending", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(DatesScript));

        await page.ClickAsync("#view-notices [data-action=notice-history]");
        await Expect(rows).ToHaveCountAsync(Pending(now).Length + Acknowledged(now).Length);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("history", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(DatesScript));

        harness.Clients.Client.Respond = Listing(_ => []);
        var empty = page.Locator("#view-notices .card.empty");
        await page.ClickAsync("#view-notices [data-action=notice-history]");
        await Expect(empty).ToBeVisibleAsync();
        var waiting = (await empty.TextContentAsync())!;
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none waiting", line)));
        await page.ClickAsync("#view-notices [data-action=notice-history]");
        await Expect(empty).Not.ToHaveTextAsync(waiting);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none ever", line)));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-notices-nowhere"), names));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator("#view-notices")), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheNoticesView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)NowMs;
        harness.Clients.Client.Respond = Listing(_ => Pending(now));

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#notices");

        var view = page.Locator("#view-notices");
        await Expect(view.Locator("h2")).ToHaveTextAsync("Notices");
        await Expect(view).ToHaveAccessibleNameAsync("Notices");
        await Expect(view.Locator(".notice").Nth(1)).ToContainTextAsync("raised 5 min ago");
        await Expect(view.Locator(".notice").Nth(2)).ToContainTextAsync("raised 3 h ago");
        await Expect(view.Locator(".notice").Nth(3)).ToContainTextAsync("raised 3 d ago");
        await Expect(view.Locator(".notice").Nth(0)).ToContainTextAsync("raised just now");
        await Expect(view.Locator("[data-action=retire-staging]")).ToHaveTextAsync("Retire staging…");
        await Expect(page).ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("^Notices — FallbackPlan"));
        Assert.IsNull(await view.GetAttributeAsync("lang"));
    }

    [TestMethod]
    public async Task ANoticesMessage_IsMarkedWithTheLanguageItWasSaidIn()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)NowMs;
        NoticeDescriptor[] notices =
        [
            new("n-1", "replica-behind:a", "Replica 'vault' is behind.", now, null, Language: "en"),
            // A language tag is alike whatever its case, and a service and its
            // console may not spell one alike.
            new("n-2", "replica-behind:b", "⟦Ŕéþļîçà 'office' ïš ƀéĥîñð.⟧", now, null, Language: "QPS-PLOC"),
            new("n-3", "replica-behind:c", "Replica 'home' is behind.", now, null),
        ];
        harness.Clients.Client.Respond = Listing(_ => notices);

        await using var pseudo = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await pseudo.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#notices");
        var messages = page.Locator("#view-notices .notice .message");
        await Expect(messages).ToHaveCountAsync(notices.Length);
        await Expect(messages.Nth(0)).ToHaveTextAsync(notices[0].Message);
        Assert.AreEqual("en", await messages.Nth(0).GetAttributeAsync("lang"));
        Assert.IsNull(await messages.Nth(1).GetAttributeAsync("lang"));
        Assert.AreEqual("", await messages.Nth(2).GetAttributeAsync("lang"));

        await using var english = await BrowserSession.NewContextAsync();
        page = await english.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#notices");
        messages = page.Locator("#view-notices .notice .message");
        await Expect(messages).ToHaveCountAsync(notices.Length);
        Assert.IsNull(await messages.Nth(0).GetAttributeAsync("lang"));
        Assert.AreEqual("qps-ploc", await messages.Nth(1).GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("", await messages.Nth(2).GetAttributeAsync("lang"));
    }
}
