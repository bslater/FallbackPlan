using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The console's shell read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 §6), with the language of its parts (WCAG 3.1.2, ADR-0036
/// Amendment 57): a browser asking for <c>qps-ploc</c> reads the link past the
/// bar and the bar itself in it, the sections' names, the connection's words
/// reachable, held and unreachable, and each control's name, with no word cut
/// short and none the page wrote in English. The page is declared in the
/// words' language, and no part said from them carries a mark of its own
/// (ADR-0237 Amendment 26). A browser naming no language reads them in
/// English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed partial class ShellPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    /// <summary>
    /// The link past the bar and the bar as a person reads them: the words on
    /// show and each name a control or region is given in place of words.
    /// </summary>
    private const string ShellScript =
        """
        () => [document.querySelector(".skip-link"), document.querySelector(".topbar")].flatMap(part =>
          [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))])
        """;

    private static Func<ServiceCommand, ServiceResult> Ready() => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        _ => new AcknowledgedResult(),
    };

    [TestMethod]
    public async Task TheShell_IsSaidInTheLanguageTheBrowserAsksFor_ThePageDeclaredInIt_AndNoPartMarkingItself()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready();

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var said = new List<(string Verb, string Line)>();
        var conn = page.Locator("#conn");
        await Expect(conn).ToHaveClassAsync(Ok());
        await Expect(page.Locator("#signed-in")).ToHaveTextAsync(Owner);
        said.AddRange((await page.EvaluateAsync<string[]>(ShellScript)).Select(line => ("reachable", line)));

        await page.ClickAsync("#hold-updates");
        await Expect(page.Locator("#hold-updates")).ToHaveAttributeAsync("aria-pressed", "true");
        said.Add(("held", (await page.Locator("#conn-text").TextContentAsync())!));
        await page.ClickAsync("#hold-updates");
        await Expect(conn).ToHaveClassAsync(Ok());

        harness.Clients.Unreachable = true;
        await Expect(conn).ToHaveClassAsync(Bad());
        said.Add(("unreachable", (await page.Locator("#conn-text").TextContentAsync())!));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-shell-nowhere"), ["FallbackPlan", Owner]));
        Assert.HasCount(3, said.Select(entry => entry.Verb).Distinct());

        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
        foreach (var part in new[] { ".topbar", ".skip-link" })
        {
            Assert.IsNull(await page.Locator(part).GetAttributeAsync("lang"), part);
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(part)), ignoreCase: true, CultureInfo.InvariantCulture, part);
        }
        await Expect(page.Locator("body [lang]")).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task TheShell_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready();

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        await Expect(page.Locator("#conn-text")).ToHaveTextAsync("service reachable");
        await Expect(page.Locator("#nav a[data-view=jobs]")).ToHaveAccessibleNameAsync(new Regex("^Jobs"));
        await Expect(page.Locator("#nav")).ToHaveAccessibleNameAsync("Sections");
        await Expect(page.Locator("#theme-toggle")).ToHaveAttributeAsync("title", "Switch theme");
        Assert.IsNull(await page.Locator(".topbar").GetAttributeAsync("lang"));
        Assert.IsNull(await page.Locator(".skip-link").GetAttributeAsync("lang"));
        Assert.AreEqual("en", await PageLanguage.OfPageAsync(page));
    }

    [GeneratedRegex(@"\bok\b")]
    private static partial Regex Ok();

    [GeneratedRegex(@"\bbad\b")]
    private static partial Regex Bad();
}
