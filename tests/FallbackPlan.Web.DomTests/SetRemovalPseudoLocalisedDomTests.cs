using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Removing a set, read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 25): a browser asking for <c>qps-ploc</c> asks to remove a set and
/// reads its confirmation; has the removal refused twice; removes the set and
/// reads what the service did; and has the configuration's lists refused as the
/// page reads them again, a refusal for which the page names nothing that was
/// asked. No word is cut short and none is English the page wrote. The set's
/// name, the name typed to confirm and what the service says are as they came.
/// The confirmation and the report are read in the words' language, the
/// language the page is declared in (ADR-0237 Amendment 26), and nothing inside
/// them marks itself; each toast is read in the words' language, its count with
/// it. Each heading, line, label and button said from the words is one word
/// whole, and so is each toast and its count. A browser naming no language
/// reads the same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SetRemovalPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, button, h3, label, pre")) line.append(" ");
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A part as the English twin reads it, its whitespace closed up, with each name a control in it is given after it.</summary>
    private const string ShownScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, button, h3, label, pre")) line.append(" ");
          const named = [...part.querySelectorAll("[title], [aria-label]")].map(el => el.getAttribute("title") ?? el.getAttribute("aria-label"));
          return [shown.textContent.replace(/\s+/g, " ").trim(), ...named].join(" | "); }
        """;

    /// <summary>The words of each line said from the words.</summary>
    private const string LinesScript = "selector => [...document.querySelectorAll(selector)].map(line => line.textContent.trim())";

    /// <summary>The lines of a part said from the words, each of which is one word whole.</summary>
    private const string WholeParts = ":is(h3, .dlg-sub, label, .dlg-actions button)";

    /// <summary>A toast's own words without its count, and its count.</summary>
    private const string ToastScript =
        """
        toast => { const said = toast.querySelector(".toast-text").cloneNode(true); const times = said.querySelector(".toast-times");
          times?.remove(); return [said.textContent.trim(), times?.textContent.trim() ?? ""]; }
        """;

    private const string Refusal = "the set has a job in flight";

    private const string NoLists = "the configuration cannot be read now";

    private const string Removed = "docs: removed from the configuration";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied = [NoLists, Removed, Refusal, "docs"];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool RemovalRefused { get; set; }

        public bool ListsRefused { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand when service.ListsRefused => new ServiceError(ServiceErrorReason.Refused, NoLists),
        ListDestinationsCommand => new DestinationsResult([]),
        DeleteBackupSetCommand when service.RemovalRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
        DeleteBackupSetCommand => new ConfigurationChangeResult([Removed]),
        _ => new AcknowledgedResult(),
    };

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

    /// <summary>The one toast on show, its words, its count and its Dismiss, let go once read.</summary>
    private static async Task<string> ToastAsync(IPage page, bool pseudo)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(1);
        if (pseudo)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture);
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
            var (words, times) = await shown.EvaluateAsync<string[]>(ToastScript) is [var text, var count] ? (text, count) : ("", "");
            WholeWord(words);
            if (times.Length > 0) WholeWord(times);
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

    /// <summary>Walks a set's removal, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read)
    {
        var said = new List<string>();
        await page.ClickAsync("[data-action=\"cfg-delete-set\"][data-name=\"docs\"]");
        await read("remove", "#remove-set");
        await page.FillAsync("#confirm-word", "docs");
        service.RemovalRefused = true;
        await page.ClickAsync("#delete-set-go");
        await Expect(page.Locator("#toasts .toast")).ToHaveCountAsync(1);
        await page.ClickAsync("#delete-set-go");
        await Expect(page.Locator("#toasts .toast-times")).ToBeVisibleAsync();
        said.Add(await ToastAsync(page, pseudo));
        service.RemovalRefused = false;
        service.ListsRefused = true;
        await page.ClickAsync("#delete-set-go");
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await read("removed", "#report");
        said.Add(await ToastAsync(page, pseudo));
        service.ListsRefused = false;
        await page.ClickAsync("#report [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
        return said;
    }

    private static async Task<(IBrowserContext Context, IPage Page, Service Service)> OpenAsync(DomHarness harness, string? culture)
    {
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service);
        var context = culture is null ? await BrowserSession.NewContextAsync() : await BrowserSession.NewContextAsync(culture);
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("[data-action=\"cfg-delete-set\"][data-name=\"docs\"]")).ToBeVisibleAsync();
        return (context, page, service);
    }

    [TestMethod]
    public async Task RemovingASet_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service) = await OpenAsync(harness, "qps-ploc");
        await using var owned = context;
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(region), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
            foreach (var line in await page.EvaluateAsync<string[]>(LinesScript, $"{selector} {WholeParts}")) WholeWord(line);
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(said, Path.Combine(Path.GetTempPath(), "fbp-set-removal-nowhere"), Supplied);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task RemovingASet_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service) = await OpenAsync(harness, null);
        await using var owned = context;

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            Assert.AreEqual(Expected(part), await page.EvaluateAsync<string>(ShownScript, selector), part);
        }

        var toasts = await WalkAsync(page, service, pseudo: false, ReadAsync);
        CollectionAssert.AreEqual(ExpectedToasts, toasts.Select(line => line.Trim()).ToArray(), string.Join(" | ", toasts));
    }

    private static readonly string[] ExpectedToasts =
    [
        "The service refused to remove the set: the set has a job in flight (2 times)Dismiss",
        "The service refused: the configuration cannot be read nowDismiss",
    ];

    /// <summary>A part as the English twin reads it at <paramref name="part"/>.</summary>
    private static string Expected(string part) => part switch
    {
        "remove" => "Remove backup set This removes 'docs' from the configuration only. Its records on this machine and every destination's copies remain on disk — deleting data is retention's job, never a config edit's. Type docs to confirm Cancel Remove from configuration",
        "removed" => "Backup set removed docs: removed from the configuration Close",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "a part the walk does not read"),
    };
}
