using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the views' other actions answer, read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 17): a browser asking for <c>qps-ploc</c>
/// starts a backup, a full walk and a full backup from its confirmation;
/// cancels a job; drills a destination that restored and one that could not;
/// sets a log level and saves a diagnostic bundle each way, with paths and
/// without, each with older records left out and with none; shows a notice's
/// files, acknowledges one notice and every notice; and retires a set's staging
/// archive and upgrades its format, each from its confirmation and for a set no
/// longer configured; each refused once. No word is cut short and none is
/// English the page wrote. What the service says is its own; a set's and a
/// destination's name, a job's id, a file's path and each word a person types
/// to confirm are as they came. Each confirmation, each report and each toast
/// said from the words is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26), and nothing inside it marks itself; a
/// toast wholly the service's words, said once and twice, is read in the words'
/// language too, as a service at 1.117 answers in the words' language (ADR-0238
/// §4), while what one from an older service says is marked as of a language
/// not known, and the count the page says inside it as the words'. Each toast
/// said from the words is one word whole. A browser naming no language reads
/// the same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ViewActionsPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Refusal = "the service is read-only now";

    private const string Drilled = "vault: 3 files restored from the copy";

    private const string Levelled = "FallbackPlan.Repository now logs at debug";

    private const string Retired = "docs: staging retired, 4.0 MiB reclaimed";

    private const string Upgraded = "docs: format record appended";

    private const string Named = "docs/report.txt";

    private static readonly string Unlisted = new('c', 32);

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, Drilled, Levelled, Retired, Upgraded, Named, "job-7", "job-1", "docs", "vault", "retire", "upgrade",
    ];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public bool DrillFails { get; set; }

        public int LeftOut { get; set; }

        public string Contract { get; set; } = Wire.Contract;
    }

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { ContractVersion = service.Contract },
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        GetDiagnosticsCommand => new DiagnosticsResult(
            "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5, MaximumFileBytes: 8 * 1024 * 1024,
            RingCapacity: 2048, OldestSequence: 0, NextSequence: 0),
        ReadLogCommand => new LogRecordsResult([], NextSequence: 0, Dropped: false),
        ListNoticesCommand => new NoticesResult(
        [
            new NoticeDescriptor("n1", $"drill-failed:{Wire.SetId}:vault", "A drill could not restore.", now, null, SetId: Wire.SetId, NamesWithheld: 1),
            new NoticeDescriptor("n2", $"format-upgradable:{Wire.SetId}", "A newer format is available.", now, null, SetId: Wire.SetId),
        ]),
        _ when service.Refuses && command is RunBackupCommand or CancelJobCommand or RunDrillCommand or SetLogLevelCommand
            or ExportDiagnosticsCommand or NoticeNamesCommand or AcknowledgeNoticeCommand { Id: "n1" } or RetireStagingCommand or UpgradeSetFormatCommand
            => new ServiceError(ServiceErrorReason.Refused, Refusal),
        RunBackupCommand => new JobAcceptedResult("job-7"),
        RunDrillCommand => new DrillResult([Drilled], service.DrillFails ? 1 : 0, 0),
        SetLogLevelCommand => new ConfigurationChangeResult([Levelled]),
        ExportDiagnosticsCommand export => new DiagnosticBundleResult(
            "fallbackplan-diagnostics.zip", Convert.ToBase64String("PK"u8.ToArray()), export.IncludePaths, [], 3, service.LeftOut),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now)], []),
        NoticeNamesCommand => new NoticeNamesResult([Named]),
        RetireStagingCommand => new ConfigurationChangeResult([Retired]),
        UpgradeSetFormatCommand => new ConfigurationChangeResult([Upgraded]),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#overview");
        await Expect(page.Locator("#view-overview")).ToBeVisibleAsync();
        return page;
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Asks for a control the page does not draw just now, as a set's card, a job's card or a notice would.</summary>
    private static async Task AskAsync(IPage page, string action, params string[] attributes)
    {
        await page.EvaluateAsync(
            "([action, ...attributes]) => { const ask = document.createElement('button'); ask.dataset.action = action;"
            + " for (let at = 0; at < attributes.length; at += 2) ask.setAttribute(`data-${attributes[at]}`, attributes[at + 1]);"
            + " document.body.append(ask); ask.click(); ask.remove(); }",
            new[] { action }.Concat(attributes).ToArray());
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

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read; one wholly an answer is marked whole too, from a service at 1.117.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, bool pseudo, params bool[] fromTheWords)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(fromTheWords.Length);
        var said = new List<string>();
        for (var at = 0; at < fromTheWords.Length; at++)
        {
            var toast = shown.Nth(at);
            if (pseudo && fromTheWords[at])
            {
                Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(toast), ignoreCase: true, CultureInfo.InvariantCulture);
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
                WholeWord(await toast.Locator(".toast-text").TextContentAsync() ?? "");
            }
            else if (pseudo)
            {
                Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(toast), ignoreCase: true, CultureInfo.InvariantCulture,
                    "a toast wholly the service's answer is in the words' language");
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            }
            else
            {
                Assert.IsNull(await toast.GetAttributeAsync("lang"));
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            }
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
    }

    /// <summary>Walks every action, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read)
    {
        var said = new List<string>();
        async Task RefusedAndDoneAsync(string action, params string[] attributes)
        {
            service.Refuses = true;
            await AskAsync(page, action, attributes);
            said.AddRange(await ToastsAsync(page, pseudo, true));
            service.Refuses = false;
            await AskAsync(page, action, attributes);
        }

        await RefusedAndDoneAsync("backup", "set", "docs");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await RefusedAndDoneAsync("backup-walk", "set", "docs");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await AskAsync(page, "backup-full", "set", "docs");
        await read("full backup", "#full-backup-confirm");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"backup-full-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"backup-full-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));

        await RefusedAndDoneAsync("cancel-job", "job", "job-1");
        said.AddRange(await ToastsAsync(page, pseudo, true));

        await RefusedAndDoneAsync("drill", "set", "docs", "destination", "vault");
        await read("drill", "#report");
        await CloseAsync(page);
        service.DrillFails = true;
        await AskAsync(page, "drill", "set", "docs", "destination", "vault");
        await read("drill, could not restore", "#report");
        await CloseAsync(page);
        service.DrillFails = false;

        await page.EvaluateAsync("() => { location.hash = '#diagnostics'; }");
        await Expect(page.Locator("[data-action=\"set-log-level\"]")).ToBeVisibleAsync();
        await RefusedAndDoneAsync("set-log-level");
        await Expect(page.Locator("#toasts .toast")).ToHaveCountAsync(1);
        await AskAsync(page, "set-log-level");
        await Expect(page.Locator("#toasts .toast-times")).ToBeVisibleAsync();
        said.AddRange(await ToastsAsync(page, pseudo, false));
        await RefusedAndDoneAsync("export-diagnostics");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.LeftOut = 2;
        await page.CheckAsync("#diag-bundle-paths");
        await AskAsync(page, "export-diagnostics");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.LeftOut = 0;
        await AskAsync(page, "export-diagnostics");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.LeftOut = 2;
        await page.UncheckAsync("#diag-bundle-paths");
        await AskAsync(page, "export-diagnostics");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.LeftOut = 0;

        service.Refuses = true;
        await AskAsync(page, "notice-names", "id", "n1", "set", Wire.SetId);
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Refuses = false;
        await AskAsync(page, "notice-names", "id", "n1", "set", Wire.SetId);
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await read("a notice's files", "#report");
        await CloseAsync(page);
        service.Refuses = true;
        await AskAsync(page, "notice-ack", "id", "n1");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await page.EvaluateAsync("() => { location.hash = '#notices'; }");
        await page.ClickAsync("[data-action=\"notice-ack-all\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Refuses = false;

        foreach (var (action, region, key, word, go) in new[]
        {
            ("retire-staging", "#retire-staging-confirm", "staging-retirable", "retire", "retire-staging-go"),
            ("upgrade-format", "#upgrade-format-confirm", "format-upgradable", "upgrade", "upgrade-format-go"),
        })
        {
            await AskAsync(page, action, "key", $"{key}:{Unlisted}");
            said.AddRange(await ToastsAsync(page, pseudo, true));
            await AskAsync(page, action, "key", $"{key}:{Wire.SetId}");
            await read(action, region);
            await page.FillAsync("#confirm-word", word);
            service.Refuses = true;
            await page.ClickAsync($"[data-action=\"{go}\"]");
            said.AddRange(await ToastsAsync(page, pseudo, true));
            service.Refuses = false;
            await page.ClickAsync($"[data-action=\"{go}\"]");
            await read($"{action}, done", "#report");
            await CloseAsync(page);
        }
        return said;
    }

    [TestMethod]
    public async Task TheViewsOtherActions_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            await Expect(page.Locator(selector)).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(selector)), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-view-actions-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    [DataRow("qps-ploc")]
    [DataRow("en")]
    public async Task AnOlderServicesAnswer_IsMarkedAsOfALanguageNotKnown_ItsCountInTheWords(string words)
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service { Contract = "1.116" };
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = words == "en" ? await BrowserSession.NewContextAsync() : await BrowserSession.NewContextAsync(words);
        var page = await OpenAsync(context, harness);
        await page.EvaluateAsync("() => { location.hash = '#maintenance'; }");
        await Expect(page.Locator("#view-maintenance")).ToContainTextAsync("1.116");
        await page.EvaluateAsync("() => { location.hash = '#diagnostics'; }");
        await Expect(page.Locator("[data-action=\"set-log-level\"]")).ToBeVisibleAsync();

        var toast = page.Locator("#toasts .toast");
        await AskAsync(page, "set-log-level");
        await Expect(toast).ToHaveCountAsync(1);
        await Expect(toast.Locator(".toast-text")).ToHaveTextAsync(Levelled);
        Assert.IsNull(await toast.GetAttributeAsync("lang"));
        Assert.AreEqual("", await toast.Locator(".toast-text").GetAttributeAsync("lang"), "a service before 1.117 answers in its own culture");
        Assert.IsNull(await toast.Locator(".toast-dismiss").GetAttributeAsync("lang"));
        Assert.AreEqual(words, await PageLanguage.OfAsync(toast.Locator(".toast-dismiss")), ignoreCase: true, CultureInfo.InvariantCulture);
        await AskAsync(page, "set-log-level");
        await Expect(toast.Locator(".toast-times")).ToBeVisibleAsync();
        Assert.AreEqual(words, await toast.Locator(".toast-times").GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture,
            "a word said inside words of a language not known says its own");
        await Expect(toast.Locator("[lang]")).ToHaveCountAsync(2);
    }

    [TestMethod]
    public async Task TheViewsOtherActions_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            switch (part)
            {
                case "full backup":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Full backup of 'docs'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Re-reads and re-captures every byte, ignoring prior versions — hours where an incremental takes minutes. "
                        + "Use it after suspected source-side corruption or a disk swap. To find a change the change journal missed, "
                        + "Walk every folder is enough, and reads no unchanged file again.");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Run the full backup"]);
                    break;
                case "drill":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Restore drill");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "A drill restores a sample of files from the destination's own copy, opened the way a stranger would open it, "
                        + "and records the answer on the destination's row.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Drilled);
                    break;
                case "drill, could not restore":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Restore drill — could not restore");
                    break;
                case "a notice's files":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Files this notice names");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "As the backup names them. Shown because the set's passphrase was given; asked for again next time.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Named);
                    break;
                case "retire-staging":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Retire the staging archive for 'docs'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Deletes the local staging archive this set no longer publishes to and reclaims its disk space. The service "
                        + "refuses while any blob your live history still needs has yet to reach a destination, naming them — history "
                        + "then restores from the destinations alone. Bytes no snapshot references go with the archive.");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type retire to confirm");
                    await Expect(region.Locator("label[for=\"confirm-word\"] b")).ToHaveTextAsync("retire");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Retire staging"]);
                    break;
                case "retire-staging, done":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Staging retired");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Retired);
                    break;
                case "upgrade-format":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Upgrade the repository format for 'docs'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Appends a signed record to this set's repository. Everything already backed up stays exactly as it is and "
                        + "restores as it always did; the newer format begins at the set's next backup, and the record reaches each "
                        + "destination on the next pass. This cannot be undone: a build older than this one would read the newer "
                        + "backups as damage rather than as a format it does not know.");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type upgrade to confirm");
                    await Expect(region.Locator("label[for=\"confirm-word\"] b")).ToHaveTextAsync("upgrade");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Upgrade format"]);
                    break;
                case "upgrade-format, done":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Format upgraded");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Upgraded);
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                $"Backup refused: {Refusal}Dismiss",
                "Backup of 'docs' queued as job job-7.Dismiss",
                $"Backup refused: {Refusal}Dismiss",
                "Full walk of 'docs' queued as job job-7.Dismiss",
                $"Backup refused: {Refusal}Dismiss",
                "Full backup of 'docs' queued as job job-7.Dismiss",
                $"Cancel refused: {Refusal}Dismiss",
                "Cancellation commanded — the job will record Cancelled.Dismiss",
                $"Restore drill refused: {Refusal}Dismiss",
                $"The level was not changed: {Refusal}Dismiss",
                $"{Levelled} (2 times)Dismiss",
                $"The diagnostic bundle was not built: {Refusal}Dismiss",
                "Diagnostic bundle saved: 3 log records, paths left out.Dismiss",
                "Diagnostic bundle saved: 3 log records, 2 older left out, paths included.Dismiss",
                "Diagnostic bundle saved: 3 log records, paths included.Dismiss",
                "Diagnostic bundle saved: 3 log records, 2 older left out, paths left out.Dismiss",
                $"The service would not name this notice's files: {Refusal}Dismiss",
                $"Could not acknowledge: {Refusal}Dismiss",
                $"Could not acknowledge: {Refusal}Dismiss",
                "The set this notice names is no longer configuredDismiss",
                $"Staging was not retired: {Refusal}Dismiss",
                "The set this notice names is no longer configuredDismiss",
                $"The format was not upgraded: {Refusal}Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }
}
