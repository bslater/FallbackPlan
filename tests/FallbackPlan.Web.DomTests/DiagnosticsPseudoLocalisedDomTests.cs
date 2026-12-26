using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Diagnostics view read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 4): a browser asking for <c>qps-ploc</c> reads the level
/// card with overrides in force, where the records go with a durable file and
/// with the ring alone, the bundle with its warning on paths, the records with
/// one dropped before them, the view cleared, and the view before the service
/// has answered, with no word cut short and none the page wrote in English. A
/// level's, a category's and a setting's name are the configuration's
/// spellings; a record's message and its exception are the log's; a record's
/// time is the browser's own formatting. The view is read in the words'
/// language, the language the page is declared in (ADR-0237 Amendment 26). A
/// browser naming no language reads the same view in English, unmarked. A
/// record's template is marked as said in English, and what fills its holes and
/// its exception's message as of a language not known; a record from a service
/// before 1.122, which says the two as one, is marked whole as of a language
/// not known (ADR-0238 Amendment 6).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class DiagnosticsPseudoLocalisedDomTests
{
    private const string Owner = "owner";

    /// <summary>
    /// The view as a person reads it: its words on show, each choice of a list
    /// and each line apart from the next, and each name a control or region is
    /// given.
    /// </summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-diagnostics");
          const shown = view.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.append(" ");
          for (const end of shown.querySelectorAll("br")) end.replaceWith(" ");
          return [shown.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>Each record's time as the browser formatted it, which is the platform's to say.</summary>
    private const string TimesScript =
        """() => [...document.querySelectorAll("#view-diagnostics .records tbody tr > td:nth-child(2)")].map(el => el.textContent.trim())""";

    /// <summary>
    /// The configuration's spellings the view prints as written, and what the
    /// log said; a longer name before the shorter one it begins with, so each
    /// is set aside whole.
    /// </summary>
    private static readonly string[] Spellings =
    [
        "trace", "debug", "information", "warning", "error", "critical", "none", "config.json", "ring_capacity",
        "FallbackPlan.Agent.AgentHost", "FallbackPlan.Repository.Packing", "FallbackPlan.Repository", "FallbackPlan.Agent",
        "Service listening on the local binding", "A pack could not be sealed", "System.IO.IOException", "The disk is full.",
    ];

    private static DiagnosticsResult Durable() => new(
        "information",
        new Dictionary<string, string> { ["FallbackPlan.Repository"] = "debug", ["FallbackPlan.Agent"] = "trace" },
        DurableSink: true, RetainFiles: 5, MaximumFileBytes: 8 * 1024 * 1024,
        RingCapacity: 2048, OldestSequence: 0, NextSequence: 3);

    private static DiagnosticsResult RingOnly() => new(
        "warning", new Dictionary<string, string>(),
        DurableSink: false, RetainFiles: 0, MaximumFileBytes: 0,
        RingCapacity: 1, OldestSequence: 2, NextSequence: 3);

    private static LogRecordsResult Records(long now) => new(
        [
            new LogRecordDescriptor(1, now - 60_000, "information", 3730, "FallbackPlan.Agent.AgentHost", "Service listening on the local binding"),
            new LogRecordDescriptor(2, now, "error", 4120, "FallbackPlan.Repository.Packing", "A pack could not be sealed",
                ExceptionType: "System.IO.IOException", ExceptionMessage: "The disk is full."),
        ],
        NextSequence: 3, Dropped: true);

    private static Func<ServiceCommand, ServiceResult> Answers(Func<ServiceResult> diagnostics, long now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        GetDiagnosticsCommand => diagnostics(),
        ReadLogCommand read => read.SinceSequence == 0 ? Records(now) : new LogRecordsResult([], read.SinceSequence, Dropped: false),
        _ => new AcknowledgedResult(),
    };

    [TestMethod]
    public async Task TheDiagnosticsView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ServiceResult diagnostics = Durable();
        harness.Clients.Client.Respond = Answers(() => diagnostics, now);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        var view = page.Locator("#view-diagnostics");
        await Expect(view.Locator(".records tbody tr")).ToHaveCountAsync(2);
        await Expect(view.Locator(".dropped")).ToBeVisibleAsync();

        var said = new List<(string Verb, string Line)>();
        var names = new List<string>([Owner, .. Spellings]);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("records", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(TimesScript));

        await page.CheckAsync("#diag-bundle-paths");
        await Expect(page.Locator("#diag-bundle-warning")).ToBeVisibleAsync();
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("paths", line)));

        await page.ClickAsync("[data-action=\"clear-log\"]");
        await Expect(view.Locator(".records tbody tr")).ToHaveCountAsync(0);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("cleared", line)));

        diagnostics = RingOnly();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        await Expect(page.Locator("#diag-level")).ToHaveValueAsync("warning");
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("ring", line)));

        diagnostics = new AcknowledgedResult();
        var waiting = await context.NewPageAsync();
        await waiting.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        await Expect(waiting.Locator("#view-diagnostics h2")).ToBeVisibleAsync();
        await Expect(waiting.Locator("#diag-level option")).ToHaveCountAsync(7);
        said.AddRange((await waiting.EvaluateAsync<string[]>(ViewScript)).Select(line => ("waiting", line)));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-diagnostics-nowhere"), names));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(view), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Each part a record's message cell marks with a language, as the
    /// language it is marked with and its text, in the order it is drawn.
    /// </summary>
    private const string MarksScript =
        """
        cell => [...cell.querySelectorAll("[lang]")].map(marked => `${marked.getAttribute("lang")}|${marked.textContent}`)
        """;

    private const string Denied = "Accès refusé.";

    private static LogRecordsResult PartedRecords(long now) => new(
        [
            new LogRecordDescriptor(1, now - 60_000, "information", 3730, "FallbackPlan.Agent.AgentHost",
                "Service listening on 127.0.0.1:7443",
                Parts: [new LogMessagePart("Service listening on ", "en"), new LogMessagePart("127.0.0.1:7443", null)]),
            new LogRecordDescriptor(2, now - 30_000, "warning", 4242, "FallbackPlan.Filesystem.Local",
                $"could not list /srv/a ({Denied}) [System.UnauthorizedAccessException: {Denied}]",
                ExceptionType: "System.UnauthorizedAccessException", ExceptionMessage: Denied,
                Parts:
                [
                    new LogMessagePart("could not list ", "en"), new LogMessagePart("/srv/a", null),
                    new LogMessagePart(" (", "en"), new LogMessagePart(Denied, null), new LogMessagePart(")", "en"),
                ]),
            new LogRecordDescriptor(3, now, "error", 4120, "FallbackPlan.Repository.Packing",
                "A pack could not be sealed [System.IO.IOException: The disk is full.]",
                ExceptionType: "System.IO.IOException", ExceptionMessage: "The disk is full."),
        ],
        NextSequence: 4, Dropped: false);

    [TestMethod]
    public async Task ARecordsWords_AreMarkedAsSaidInEnglish_AndWhatFillsThemAndItsException_AsOfALanguageNotKnown()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
            GetDiagnosticsCommand => Durable(),
            ReadLogCommand read => read.SinceSequence == 0 ? PartedRecords(now) : new LogRecordsResult([], read.SinceSequence, Dropped: false),
            _ => new AcknowledgedResult(),
        };

        // Newest first: the older service's record, then the parted ones.
        string[][] pseudo =
        [
            ["|A pack could not be sealed [System.IO.IOException: The disk is full.]", "|The disk is full."],
            ["en|could not list ", "|/srv/a", "en| (", $"|{Denied}", "en|)", $"|{Denied}"],
            ["en|Service listening on ", "|127.0.0.1:7443"],
        ];
        string[][] english =
        [
            ["|A pack could not be sealed [System.IO.IOException: The disk is full.]", "|The disk is full."],
            ["|/srv/a", $"|{Denied}", $"|{Denied}"],
            ["|127.0.0.1:7443"],
        ];

        foreach (var (language, marks) in new[] { ("qps-ploc", pseudo), (null, english) })
        {
            await using var context = language is null
                ? await BrowserSession.NewContextAsync()
                : await BrowserSession.NewContextAsync(language);
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
            var cells = page.Locator("#view-diagnostics .records tbody tr > td:nth-child(6)");
            await Expect(cells).ToHaveCountAsync(3);

            for (var row = 0; row < marks.Length; row++)
            {
                CollectionAssert.AreEqual(
                    marks[row], await cells.Nth(row).EvaluateAsync<string[]>(MarksScript), $"{language ?? "en"}, row {row}");
            }

            // A parted record's exception is shown once, on its own line.
            await Expect(cells.Nth(1)).ToHaveTextAsync(
                $"could not list /srv/a ({Denied})System.UnauthorizedAccessException: {Denied}");
        }
    }

    [TestMethod]
    public async Task TheDiagnosticsView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        ServiceResult diagnostics = Durable();
        harness.Clients.Client.Respond = Answers(() => diagnostics, now);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        var view = page.Locator("#view-diagnostics");
        await Expect(view.Locator(".records tbody tr")).ToHaveCountAsync(2);

        await Expect(view.Locator("h2")).ToHaveTextAsync("Diagnostics");
        await Expect(view).ToHaveAccessibleNameAsync("Diagnostics");
        await Expect(view.Locator(".view-sub")).ToHaveTextAsync(
            "The engineer's view, not the operator's — anything you must act on is a notice, and a log line is never the fix for a missing one.");
        await Expect(view.Locator("h3")).ToHaveTextAsync(["🎚 Level", "📦 Where the records go", "🧰 Diagnostic bundle", "📜 Records"]);
        await Expect(view).ToContainTextAsync(
            "Takes effect immediately and lasts until the service stops; config.json's level applies again after a restart.");
        await Expect(view.Locator("label[for=\"diag-level\"]")).ToHaveTextAsync("Default level");
        await Expect(view.Locator("label[for=\"diag-category\"]")).ToHaveTextAsync("Category override (optional, longest prefix wins)");
        await Expect(view.Locator("[data-action=\"set-log-level\"]")).ToHaveTextAsync("Apply");
        await Expect(view).ToContainTextAsync("In force now: FallbackPlan.Repository → debug, FallbackPlan.Agent → trace");
        await Expect(view.Locator("[role=img][aria-label=\"at\"]")).ToHaveCountAsync(2);
        await Expect(view.Locator("tr:has(th:text-is(\"Durable file\"))")).ToContainTextAsync("yes — 5 kept, 8.0 MiB each");
        await Expect(view.Locator("tr:has(th:text-is(\"Ring\"))")).ToContainTextAsync("2048 records, sequences 0–3");
        await Expect(view).ToContainTextAsync("The service does not say where the file is:");
        await Expect(view).ToContainTextAsync("One file to send to whoever is helping you:");
        await Expect(view.Locator("label.check-row")).ToHaveTextAsync("Include file and folder paths");
        await Expect(page.Locator("#diag-bundle-warning")).ToContainTextAsync("The bundle will include plaintext paths:");
        await Expect(view.Locator("[data-action=\"export-diagnostics\"]")).ToHaveTextAsync("Download diagnostic bundle");
        await Expect(view.Locator("label[for=\"diag-filter\"]")).ToHaveTextAsync("Show");
        await Expect(view.Locator("#diag-filter option")).ToHaveTextAsync(
            ["everything the ring holds", "trace and above", "debug and above", "information and above", "warning and above",
             "error and above", "critical and above"]);
        await Expect(view.Locator("[data-action=\"clear-log\"]")).ToHaveTextAsync("Clear this view");
        await Expect(view.Locator(".dropped")).ToHaveTextAsync(
            "Records were dropped before what you can see — the service logged faster than this page was reading. Raise ring_capacity, or leave this view open.");
        await Expect(view.Locator(".records thead th")).ToHaveTextAsync(["#", "When", "Level", "Event", "Category", "Message"]);
        await Expect(view.Locator(".records tbody tr").First).ToContainTextAsync("A pack could not be sealedSystem.IO.IOException: The disk is full.");

        await page.ClickAsync("[data-action=\"clear-log\"]");
        await Expect(view.Locator(".records")).ToContainTextAsync("Nothing at this level yet.");

        diagnostics = RingOnly();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        await Expect(view.Locator("tr:has(th:text-is(\"Durable file\"))")).ToContainTextAsync("no — the ring is all there is");
        await Expect(view.Locator("tr:has(th:text-is(\"Ring\"))")).ToContainTextAsync("1 record, sequences 2–3");

        diagnostics = new AcknowledgedResult();
        var waiting = await context.NewPageAsync();
        await waiting.GotoAsync($"{harness.TokenedUrl}#diagnostics");
        await Expect(waiting.Locator("#view-diagnostics")).ToContainTextAsync("Waiting for the service.");
        Assert.IsNull(await view.GetAttributeAsync("lang"));
    }
}
