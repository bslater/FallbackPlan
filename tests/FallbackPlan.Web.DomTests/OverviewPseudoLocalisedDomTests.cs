using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Overview view's frame read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 6): a browser asking for <c>qps-ploc</c> reads the view's
/// heading and lead, waiting for the service's first answer, with no set
/// configured, the background window open and shut, and the background limits
/// on reads, on two destinations' transfers and on the processors, with no word
/// cut short and none the page wrote in English. What the service says a window
/// or a limit is, as text, is the service's; the machine's, a set's and a
/// destination's name are names. With all of it moved (Amendment 8) the view is
/// read in the words' language, the language the page is declared in (ADR-0237
/// Amendment 26), and named by a word, and no part inside marks itself. A
/// browser naming no language reads the same frame in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class OverviewPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    /// <summary>
    /// The view as a person reads it: its words on show, each line apart from
    /// the next, and each name a control or region is given.
    /// </summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-overview"); const shown = view.cloneNode(true);
          for (const end of shown.querySelectorAll("br")) end.replaceWith(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>What the service said a window or a limit is, and the names the view prints.</summary>
    private static readonly string[] Supplied =
        [Owner, "vm", "docs", "vault", "offsite", "22:00–06:00", "4 MiB/s", "2 MiB/s", "1 MiB/s", "25%"];

    private static StatusResult Status(ulong now, bool sets, bool open, bool limited) => new(
        "vm",
        sets
            ? [new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [])]
            : [],
        now - 120_000,
        [],
        new BackgroundWindowDescriptor("22:00–06:00", open, now + 4 * 3_600_000),
        limited
            ? new BackgroundLimitsDescriptor(
                new ByteRateDescriptor("4 MiB/s", 4 << 20),
                [new DestinationTransferLimitDescriptor("vault", "2 MiB/s", 2 << 20),
                 new DestinationTransferLimitDescriptor("offsite", "1 MiB/s", 1 << 20)],
                new CpuShareDescriptor("25%", 25))
            : null);

    private static Func<ServiceCommand, ServiceResult> Answers(Func<ServiceResult> status) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        GetStatusCommand => status(),
        _ => new AcknowledgedResult(),
    };

    [TestMethod]
    public async Task TheOverviewsFrame_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ServiceResult status = new AcknowledgedResult();
        harness.Clients.Client.Respond = Answers(() => status);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var said = new List<(string Verb, string Line)>();

        var waiting = await context.NewPageAsync();
        await waiting.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(waiting.Locator("#view-overview .card.empty")).ToBeVisibleAsync();
        said.AddRange((await waiting.EvaluateAsync<string[]>(ViewScript)).Select(line => ("waiting", line)));

        status = Status(now, sets: false, open: true, limited: true);
        var none = await context.NewPageAsync();
        await none.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(none.Locator("#view-overview .card.empty a[href=\"#config\"]")).ToBeVisibleAsync();
        said.AddRange((await none.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none", line)));

        status = Status(now, sets: true, open: false, limited: false);
        var sets = await context.NewPageAsync();
        await sets.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(sets.Locator("#view-overview details.set")).ToHaveCountAsync(1);
        said.AddRange((await sets.EvaluateAsync<string[]>(ViewScript)).Select(line => ("sets", line)));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-overview-nowhere"), Supplied));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(sets.Locator("#view-overview")), ignoreCase: true, CultureInfo.InvariantCulture);
        await Expect(sets.Locator("#view-overview [lang]")).ToHaveCountAsync(0);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(sets), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheOverviewsFrame_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ServiceResult status = new AcknowledgedResult();
        harness.Clients.Client.Respond = Answers(() => status);

        await using var context = await BrowserSession.NewContextAsync();

        var waiting = await context.NewPageAsync();
        await waiting.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(waiting.Locator("#view-overview h2")).ToHaveTextAsync("Overview");
        await Expect(waiting.Locator("#view-overview .card.empty")).ToHaveTextAsync("⏳Waiting for the service's first answer…");

        status = Status(now, sets: false, open: true, limited: true);
        var none = await context.NewPageAsync();
        await none.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(none.Locator("#view-overview .view-sub")).ToHaveTextAsync(
            "Observed 2 min ago on vm Background window 22:00–06:00 — open, shuts in 4 h. Background work is limited — reads to 4 MiB/s, transfers to 'vault' to 2 MiB/s, transfers to 'offsite' to 1 MiB/s, CPU to 25% of this machine's processors.");
        await Expect(none.Locator("#view-overview .card.empty")).ToHaveTextAsync(
            "🗂 No backup sets are configured yet. Create one under Configuration — add a destination first; every set needs at least one.");
        await Expect(none.Locator("#view-overview .card.empty a[href=\"#config\"]")).ToHaveTextAsync("Configuration");

        status = Status(now, sets: true, open: false, limited: false);
        var sets = await context.NewPageAsync();
        await sets.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(sets.Locator("#view-overview .view-sub")).ToHaveTextAsync(
            "Per set, per destination — as the service derives it. Observed 2 min ago. Background window 22:00–06:00 — shut, opens in 4 h.");
        await Expect(sets.Locator("#view-overview .view-sub strong")).ToHaveTextAsync("shut");
        Assert.IsNull(await sets.Locator("#view-overview h2").GetAttributeAsync("lang"));
        Assert.IsNull(await sets.Locator("#view-overview .view-sub").GetAttributeAsync("lang"));
    }
}
