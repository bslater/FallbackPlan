using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The snapshot browser, and what a kept plan and a resume say before the
/// restore wizard opens, read in the pseudo-localised culture (NFR-UX-002,
/// ADR-0237 Amendment 24): a browser asking for <c>qps-ploc</c> browses a
/// backup whose folder holds a file changed, a folder new, a link, a special
/// file and an entry of a kind this page has no word for, with a file the
/// backup before it held; opens a folder with nothing in it; steps to the
/// oldest backup, which has none before it to compare against, and to the
/// newest, which has none after it; views a backup the page lists no row for;
/// and is refused a listing. A kept plan of a backup no set here holds, and a
/// resume asked of a service that names no runs and of a run no longer left
/// unfinished, are read too. No word is cut short and none is English the page
/// wrote. A file's and a folder's name, a backup's identity, a date, a time and
/// what the service says are as they came. The browser is read in the words'
/// language, the language the page is declared in (ADR-0237 Amendment 26), and
/// nothing inside it marks itself; each toast said from the words is read in
/// them whole. Each heading, line, label, button and badge said from the words
/// is one word whole. A browser naming no language reads the same parts in
/// English, unmarked. This does not establish FR-SNP-002, which <see
/// cref="ConsoleViewsDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SnapshotBrowserPseudoLocalisedDomTests
{
    /// <summary>The browser as a person reads it: its words on show, each line and cell apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, button, h3, th, td, .badge, .detail")) line.append(" ");
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>The browser as the English twin reads it, its whitespace closed up, with each name a control in it is given after it.</summary>
    private const string ShownScript =
        """
        () => { const part = document.querySelector("#browse"); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, button, h3, th, td, .badge, .detail")) line.append(" ");
          const named = [...part.querySelectorAll("[title], [aria-label]")].map(el => el.getAttribute("title") ?? el.getAttribute("aria-label"));
          return [shown.textContent.replace(/\s+/g, " ").trim(), ...named].join(" | "); }
        """;

    /// <summary>The words of each line said from the words, without the signs beside them that a reader of the words does not hear.</summary>
    private const string LinesScript =
        """
        selector => [...document.querySelectorAll(selector)].map(line => { const heard = line.cloneNode(true);
          heard.querySelectorAll("[aria-hidden=true]").forEach(sign => sign.remove()); return heard.textContent.trim(); })
        """;

    /// <summary>The lines of the browser said from the words, each of which is one word whole.</summary>
    private const string WholeParts = ":is(h3, .dlg-sub, th:not(:empty), .badge, td > .detail, td.detail[colspan=\"4\"], .actions-row button, .dlg-actions button, td > .btn)";

    /// <summary>A date and time as the browser formats them, which is the platform's to say.</summary>
    private const string WhenScript = """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string Refusal = "the service is read-only now";

    private const ulong Day = 86_400_000;

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, "approved.json", "old-report.pdf", "notes.txt", "photos", "latest", "fifo", "door", "snap-elsewhere", "snap-gone",
        "snap-0", "snap-1", "snap-2", "run-x",
    ];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool ListingRefused { get; set; }

        public bool RunsRefused { get; set; }
    }

    /// <summary>The set's backups, newest first, the newest a day old so how long ago each was taken reads the same however long the walk takes.</summary>
    private static SnapshotDescriptor Backup(ulong now, int newer) => Wire.Snapshot(now - ((ulong)(newer + 1) * Day), id: $"snap-{2 - newer}");

    private static Func<ServiceCommand, ServiceResult> Answers(Service service, ulong now) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListSnapshotsCommand => new SnapshotsResult([Backup(now, 0), Backup(now, 1), Backup(now, 2)]),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Backup(now, 0), Backup(now, 1), Backup(now, 2)], []),
        ListRestoreRunsCommand when service.RunsRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
        ListRestoreRunsCommand => new RestoreRunsResult([]),
        ListDirectoryCommand when service.ListingRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
        ListDirectoryCommand { SnapshotId: "snap-1", Path: null } => new DirectoryResult(
            "",
            [
                new DirectoryEntryDescriptor("notes.txt", "file", 42, now - (2 * Day), "changed"),
                new DirectoryEntryDescriptor("photos", "directory", 0, Change: "new"),
                new DirectoryEntryDescriptor("latest", "symlink", 0, Change: "same"),
                new DirectoryEntryDescriptor("fifo", "special", 0),
                new DirectoryEntryDescriptor("door", "door", 0),
            ],
            Deleted: ["old-report.pdf"],
            PreviousSnapshotId: "snap-0"),
        ListDirectoryCommand { SnapshotId: "snap-0" } => new DirectoryResult("", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now - (3 * Day))]),
        ListDirectoryCommand { SnapshotId: "snap-2" } => new DirectoryResult(
            "", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now - Day)], Deleted: ["old-report.pdf"], PreviousSnapshotId: "snap-gone"),
        ListDirectoryCommand listing => new DirectoryResult(listing.Path ?? "", []),
        _ => new AcknowledgedResult(),
    };

    /// <summary>Asks for what a control asks for, as clicking it does.</summary>
    private static async Task AskAsync(IPage page, string action, Dictionary<string, string> data) =>
        await page.EvaluateAsync(
            """
            ([action, data]) => { const ask = document.createElement("button"); ask.dataset.action = action;
              Object.assign(ask.dataset, data); (document.querySelector("#dialog[open]") ?? document.body).append(ask);
              ask.click(); ask.remove(); }
            """,
            new object[] { action, data });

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

    /// <summary>The one toast on show, its words and its Dismiss, let go once read.</summary>
    private static async Task<string> ToastAsync(IPage page, bool pseudo)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(1);
        if (pseudo)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(shown), ignoreCase: true, CultureInfo.InvariantCulture);
            await Expect(shown.Locator("[lang]")).ToHaveCountAsync(0);
            WholeWord(await shown.Locator(".toast-text").TextContentAsync() ?? "");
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

    /// <summary>Walks the browser and what is said before the wizard opens, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, Task> read)
    {
        var said = new List<string>();
        async Task StepAsync(string selector)
        {
            await page.EvaluateAsync("() => { document.getElementById('browse').dataset.stale = ''; }");
            await page.ClickAsync(selector);
            await Expect(page.Locator("#browse:not([data-stale])")).ToHaveCountAsync(1);
        }

        await page.ClickAsync("[data-action=\"browse\"][data-snapshot=\"snap-1\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#browse")).ToBeVisibleAsync();
        await read("browse");
        await StepAsync("#browse td [data-action=\"browse-to\"][data-path=\"photos\"]");
        await read("an empty folder");
        await StepAsync("#browse .actions-row [data-action=\"browse-to\"]:first-child");
        await read("the oldest");
        await StepAsync("#browse .actions-row [data-action=\"browse-to\"]:last-child");
        await StepAsync("#browse .actions-row [data-action=\"browse-to\"]:last-child");
        await read("the newest");
        await StepAsync("#browse tr.gone [data-action=\"browse-to\"]");
        await read("a backup unlisted");
        service.ListingRefused = true;
        await page.ClickAsync("#browse .crumbs [data-action=\"browse-to\"]");
        said.Add(await ToastAsync(page, pseudo));
        service.ListingRefused = false;
        await page.ClickAsync("#browse [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);

        await page.SetInputFilesAsync("#kept-plan-file", new FilePayload
        {
            Name = "approved.json", MimeType = "application/json",
            Buffer = RestoreKeptPlanDomTests.KeptFile(new PlanRestoreCommand("snap-elsewhere", null, OutputDirectory: "/restore/out", Target: "folder")),
        });
        said.Add(await ToastAsync(page, pseudo));
        service.RunsRefused = true;
        await AskAsync(page, "resume-run", new() { ["run"] = "run-x" });
        said.Add(await ToastAsync(page, pseudo));
        service.RunsRefused = false;
        await AskAsync(page, "resume-run", new() { ["run"] = "run-x" });
        said.Add(await ToastAsync(page, pseudo));
        return said;
    }

    private static async Task<(IBrowserContext Context, IPage Page, Service Service, ulong Now)> OpenAsync(DomHarness harness, string? culture)
    {
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(service, now);
        var context = culture is null ? await BrowserSession.NewContextAsync() : await BrowserSession.NewContextAsync(culture);
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("[data-action=\"browse\"][data-snapshot=\"snap-1\"]")).ToBeVisibleAsync();
        return (context, page, service, now);
    }

    /// <summary>When each backup and file the walk shows was taken or changed, as the browser formats it.</summary>
    private static async Task<string[]> WhensAsync(IPage page, ulong now)
    {
        var whens = new List<string>();
        foreach (var daysAgo in new ulong[] { 1, 2, 3 }) whens.Add(await page.EvaluateAsync<string>(WhenScript, (double)(now - (daysAgo * Day))));
        return [.. whens];
    }

    [TestMethod]
    public async Task TheSnapshotBrowser_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, "qps-ploc");
        await using var owned = context;
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part)
        {
            var region = page.Locator("#browse");
            await Expect(region).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(region), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, "#browse")).Select(line => (part, line)));
            foreach (var line in await page.EvaluateAsync<string[]>(LinesScript, $"#browse {WholeParts}")) WholeWord(line);
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-snapshot-browser-nowhere"),
            [.. Supplied.Concat(await WhensAsync(page, now)).OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheSnapshotBrowser_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, null);
        await using var owned = context;
        var whens = await WhensAsync(page, now);

        async Task ReadAsync(string part)
        {
            var region = page.Locator("#browse");
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            var text = await page.EvaluateAsync<string>(ShownScript);
            for (var at = 0; at < whens.Length; at++) text = text.Replace(whens[at], $"{{when{at}}}", StringComparison.Ordinal);
            Assert.AreEqual(Expected(part), text, part);
        }

        var toasts = await WalkAsync(page, service, pseudo: false, ReadAsync);
        CollectionAssert.AreEqual(ExpectedToasts, toasts.Select(line => line.Trim()).ToArray(), string.Join(" | ", toasts));
    }

    private static readonly string[] ExpectedToasts =
    [
        "Listing refused: the service is read-only nowDismiss",
        "'approved.json' plans snapshot snap-elsewhere, and there is no backup here that holds it.Dismiss",
        "The service names no restore runs: the service is read-only nowDismiss",
        "That restore is no longer left unfinished: it finished, or was let go.Dismiss",
    ];

    /// <summary>The browser as the English twin reads it at <paramref name="part"/>, with the browser's own way of saying a time left as a hole.</summary>
    private static string Expected(string part) => part switch
    {
        "browse" => "Browse snapshot snap-1… · captured {when1} · changes are vs the previous snapshot of this set (snap-0…) ‹ older (3 d ago) newer (24 h ago) › snapshot root Name Modified Size 📄 notes.txt changed {when1} 42 B Restore… 📁 photos new Restore… 🔗 latest symlink Restore… ⚙️ fifo Restore… • door Restore… 🕓 old-report.pdf deleted View in previous… Restore this snapshot… Close | Actions | file | folder | link | special file | present in the previous snapshot only",
        "an empty folder" => "Browse snapshot snap-1… · captured {when1} · the first snapshot of this set — nothing to compare against ‹ older (3 d ago) newer (24 h ago) › snapshot root /photos Name Modified Size This directory is empty. Restore this folder… Close | Actions",
        "the oldest" => "Browse snapshot snap-0… · captured {when2} · the first snapshot of this set — nothing to compare against ‹ older newer (2 d ago) › snapshot root /photos Name Modified Size 📄 notes.txt {when2} 42 B Restore… Restore this folder… Close | Actions | file",
        "the newest" => "Browse snapshot snap-2… · captured {when0} · changes are vs the previous snapshot of this set (snap-gone…) ‹ older (2 d ago) newer › snapshot root /photos Name Modified Size 📄 notes.txt {when0} 42 B Restore… 🕓 old-report.pdf deleted View in previous… Restore this folder… Close | Actions | file | present in the previous snapshot only",
        "a backup unlisted" => "Browse snapshot snap-gone… · the first snapshot of this set — nothing to compare against ‹ older newer › snapshot root /photos Name Modified Size This directory is empty. Restore this folder… Close | Actions",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "a part the walk does not read"),
    };
}
