using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Letting a restore or a receipt go, and what a kept restore did not restore,
/// read in the pseudo-localised culture (NFR-UX-002, ADR-0237 Amendment 18): a
/// browser asking for <c>qps-ploc</c> lets one restore left unfinished go,
/// listed and not, refused and let go; lets every one go, with the days
/// refused, the listing refused, one the service will not let go and one
/// unticked, by age with some staying, with none old enough and with none left;
/// lets one receipt go, refused and let go; lets every receipt go, with some
/// not shown and with all shown, with the days refused, the listing refused,
/// one the service will not let go, and by age with one that does not say when
/// its run ended; and reads what a kept restore did not restore, refused and
/// read, one file's outcome never heard of among them. No word is cut short and
/// none is English the page wrote. What the service says is its own; a run's
/// name, a set's name, a folder, a file's path and an outcome the page does not
/// know are as they came. Each dialog, each report and each toast said from the
/// words is read in the words' language, the language the page is declared in
/// (ADR-0237 Amendment 26), and nothing inside it marks itself. Each toast said
/// from the words, and each heading, line, name listed and line of a report the
/// dialogs and the report say, is one word whole, whatever its holes hold. A
/// browser naming no language reads the same parts in English, unmarked. Why a
/// kept restore did not restore a file is marked with the language its run said
/// it in, where that is not the words' language, and as of a language not known
/// where its receipt names none; the rest of its line is the words'
/// (NFR-UX-002, ADR-0238 Amendment 4).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class LettingGoPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Refusal = "the service is read-only now";

    private const string Busy = "it is under way again";

    private const string Out = "/restore/out";

    private const string Damaged = "the copy's bytes did not match";

    /// <summary>The runs left unfinished: one of a set begun long ago, one of no set and one of a set begun lately.</summary>
    private const string Old = "0123456789abcdef", NoSet = "fedcba9876543210", Lately = "00112233445566ff";

    /// <summary>The receipts kept: one of a set ended long ago, one of no set ended lately, and one that will not read.</summary>
    private const string Kept = "a123456789abcdef", Recent = "b123456789abcdef", Unreadable = "c123456789abcdef";

    private const string Unlisted = "ffffffffffffffff";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, Busy, Damaged, $"{Out}/a.txt", $"{Out}/b.txt", $"{Out}/c.txt", Out, "docs/a.txt", "docs/b.txt", "docs/c.txt", "docs/d.txt", "unheard",
        Old, NoSet, Lately, Kept, Recent, Unreadable, Unlisted, "snap-1", "docs",
    ];

    /// <summary>How the fake service answers, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public bool RefusesOne { get; set; }

        public int ListsRefused { get; set; }

        public int ListsEmpty { get; set; }

        public int Total { get; set; } = 4;

        /// <summary>The language the receipt whose files are read says its run said them in.</summary>
        public string? Language { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
        ListRestoreRunsCommand when service.ListsRefused > 0 && service.ListsRefused-- > 0 => new ServiceError(ServiceErrorReason.Refused, Refusal),
        ListRestoreRunsCommand when service.ListsEmpty > 0 && service.ListsEmpty-- > 0 => new RestoreRunsResult([]),
        ListRestoreRunsCommand => new RestoreRunsResult(
        [
            new(Old, "snap-1", "docs", Out, now - 40 * 86_400_000UL),
            new(NoSet, "snap-1", null, null, now - 3_600_000),
            new(Lately, "snap-1", "docs", Out, now - 7_200_000),
        ]),
        ListRestoreReceiptsCommand { Limit: null } when service.ListsRefused > 0 && service.ListsRefused-- > 0
            => new ServiceError(ServiceErrorReason.Refused, Refusal),
        ListRestoreReceiptsCommand => new RestoreReceiptsResult(Receipts(now), service.Total),
        _ when service.Refuses && command is ForgetRestoreRunCommand or ForgetRestoreReceiptCommand or GetRestoreReceiptCommand
            => new ServiceError(ServiceErrorReason.Refused, Refusal),
        ForgetRestoreRunCommand { Run: NoSet } or ForgetRestoreReceiptCommand { Run: Recent } when service.RefusesOne
            => new ServiceError(ServiceErrorReason.NotFound, Busy),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now)], []),
        GetRestoreReceiptCommand => new RestoreReceiptResult(Receipts(now)[0] with { Language = service.Language },
        [
            new("docs/a.txt", "failed", Damaged),
            new("docs/b.txt", "skipped", null),
            new("docs/c.txt", "degraded", null),
            new("docs/d.txt", "unheard", null),
        ], 2),
        _ => new AcknowledgedResult(),
    };

    private static RestoreReceiptDescriptor[] Receipts(ulong now) =>
    [
        new(Kept, "partial", now - 40 * 86_400_000UL, "snap-1", Out, 3, 0, 1, 1, 1, Set: "docs", SetId: Wire.SetId),
        new(Recent, "complete", now - 3_600_000, "snap-1", Out, 2, 0, 0, 0, 0),
        new(Unreadable, null, null, null, null, 0, 0, 0, 0, 0, Problem: "The receipt file is not JSON."),
    ];

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await Expect(page.Locator("#unfinished-runs")).ToContainTextAsync(Lately);
        return page;
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Asks for a control the page does not draw just now, as a stale listing would.</summary>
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

    private static async Task LetAllRunsGoAsync(IPage page, string days, params string[] unticked)
    {
        await page.ClickAsync("#unfinished-runs [data-action=\"forget-all-runs\"]");
        await page.FillAsync("#forget-all-runs-days", days);
        foreach (var run in unticked) await page.UncheckAsync($"#dialog input[data-pick=\"{run}\"]");
        await page.ClickAsync("#forget-all-runs-go");
    }

    private static async Task LetAllReceiptsGoAsync(IPage page, string days)
    {
        await page.ClickAsync("#restore-receipts-card [data-action=\"forget-all-receipts\"]");
        await page.FillAsync("#forget-all-receipts-days", days);
        await page.ClickAsync("#forget-all-receipts-go");
    }

    /// <summary>Walks every letting-go and the receipt's report, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read)
    {
        var said = new List<string>();

        await page.ClickAsync($"#unfinished-runs [data-action=\"forget-run\"][data-run=\"{Old}\"]");
        await read("one run", "#forget-run-confirm");
        service.Refuses = true;
        await page.ClickAsync("#forget-run-go");
        said.Add(await ToastAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("#forget-run-go");
        said.Add(await ToastAsync(page, pseudo));
        await AskAsync(page, "forget-run", "run", Unlisted);
        await read("one run, not listed", "#forget-run-confirm");
        await CloseAsync(page);

        await page.ClickAsync("#unfinished-runs [data-action=\"forget-all-runs\"]");
        await read("every run", "#forget-all-runs-confirm");
        await page.FillAsync("#forget-all-runs-days", "0");
        await page.ClickAsync("#forget-all-runs-go");
        said.Add(await ToastAsync(page, pseudo));
        await CloseAsync(page);
        service.ListsRefused = 1;
        await LetAllRunsGoAsync(page, "");
        said.Add(await ToastAsync(page, pseudo));
        await CloseAsync(page);
        service.RefusesOne = true;
        await LetAllRunsGoAsync(page, "", Lately);
        await read("every run, one refused", "#letting-go");
        await CloseAsync(page);
        service.RefusesOne = false;
        await LetAllRunsGoAsync(page, "30", Lately);
        said.Add(await ToastAsync(page, pseudo));
        await LetAllRunsGoAsync(page, "1");
        said.Add(await ToastAsync(page, pseudo));
        await LetAllRunsGoAsync(page, "50");
        said.Add(await ToastAsync(page, pseudo));
        service.ListsEmpty = 1;
        await LetAllRunsGoAsync(page, "");
        said.Add(await ToastAsync(page, pseudo));

        await page.EvaluateAsync("() => { location.hash = '#maintenance'; }");
        await page.ClickAsync($"#restore-receipts-card [data-action=\"forget-receipt\"][data-run=\"{Kept}\"]");
        await read("one receipt", "#forget-receipt-confirm");
        service.Refuses = true;
        await page.ClickAsync("#forget-receipt-go");
        said.Add(await ToastAsync(page, pseudo));
        service.Refuses = false;
        await page.ClickAsync("#forget-receipt-go");
        said.Add(await ToastAsync(page, pseudo));

        await page.ClickAsync("#restore-receipts-card [data-action=\"forget-all-receipts\"]");
        await read("every receipt, some not shown", "#forget-all-receipts-confirm");
        await CloseAsync(page);
        await LetAllReceiptsGoAsync(page, "x");
        said.Add(await ToastAsync(page, pseudo));
        await CloseAsync(page);
        service.ListsRefused = 1;
        await LetAllReceiptsGoAsync(page, "");
        said.Add(await ToastAsync(page, pseudo));
        await CloseAsync(page);
        service.RefusesOne = true;
        await LetAllReceiptsGoAsync(page, "");
        await read("every receipt, one refused", "#letting-go");
        await CloseAsync(page);
        service.RefusesOne = false;
        await LetAllReceiptsGoAsync(page, "30");
        await read("every receipt, some stay", "#letting-go");
        await CloseAsync(page);
        service.Total = 3;
        await page.EvaluateAsync("() => { location.hash = '#overview'; }");
        await page.EvaluateAsync("() => { location.hash = '#maintenance'; }");
        await Expect(page.Locator("#restore-receipts-card [data-action=\"forget-all-receipts\"]")).ToBeVisibleAsync();
        await page.ClickAsync("#restore-receipts-card [data-action=\"forget-all-receipts\"]");
        await read("every receipt, all shown", "#forget-all-receipts-confirm");
        await CloseAsync(page);

        service.Refuses = true;
        await page.ClickAsync($"#restore-receipts-card [data-action=\"restore-receipt-files\"][data-run=\"{Kept}\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        said.Add(await ToastAsync(page, pseudo));
        await CloseAsync(page);
        service.Refuses = false;
        await page.ClickAsync($"#restore-receipts-card [data-action=\"restore-receipt-files\"][data-run=\"{Kept}\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await read("not restored", "#report");
        await CloseAsync(page);
        return said;
    }

    [TestMethod]
    public async Task LettingGo_AndWhatAKeptRestoreDidNotRestore_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service { Language = "qps-ploc" };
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
            foreach (var line in (await page.Locator($"{selector} :is(h3, .dlg-sub, li)").AllTextContentsAsync())
                .Concat((await page.Locator($"{selector} pre.report").AllTextContentsAsync()).SelectMany(text => text.Split('\n'))))
            {
                WholeWord(line.Trim());
            }
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-letting-go-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    [DataRow("qps-ploc", "en", "en", DisplayName = "said in English, read pseudo-localised")]
    [DataRow("qps-ploc", null, "", DisplayName = "kept before a receipt named one, read pseudo-localised")]
    [DataRow("qps-ploc", "qps-Ploc", null, DisplayName = "said in the words' language, whatever its case")]
    [DataRow(null, "qps-ploc", "qps-ploc", DisplayName = "said pseudo-localised, read in English")]
    [DataRow(null, "en", null, DisplayName = "said in English, read in English")]
    public async Task WhatAKeptRestoreDidNotRestore_MarksEachReason_WithTheLanguageItsRunSaidItIn(
        string? browser, string? said, string? marked)
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now, new Service { Language = said });
        await using var context = browser is null
            ? await BrowserSession.NewContextAsync()
            : await BrowserSession.NewContextAsync(browser);
        var page = await OpenAsync(context, harness);
        await page.EvaluateAsync("() => { location.hash = '#maintenance'; }");
        var files = page.Locator($"#restore-receipts-card [data-action=\"restore-receipt-files\"][data-run=\"{Kept}\"]");
        await Expect(files).ToBeVisibleAsync();
        await files.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var report = page.Locator("#report pre.report");
        await Expect(report).ToContainTextAsync(Damaged);

        // One file of the four says why, and only its reason is marked: its
        // outcome and its path are said in the words.
        var reasons = report.Locator("[lang]");
        if (marked is null)
        {
            await Expect(reasons).ToHaveCountAsync(0);
        }
        else
        {
            await Expect(reasons).ToHaveCountAsync(1);
            Assert.AreEqual(marked, await reasons.GetAttributeAsync("lang"));
            await Expect(reasons).ToHaveTextAsync(Damaged);
        }
    }

    [TestMethod]
    public async Task LettingGo_AndWhatAKeptRestoreDidNotRestore_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service { Language = "en" };
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            var subs = region.Locator(".dlg-sub");
            var runLead = "The service will name it no more, and its notice is withdrawn. What it landed stays where it landed, "
                + "and can still be resumed from the command line by its folder's name.";
            switch (part)
            {
                case "one run":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Let the restore go");
                    await Expect(subs).ToHaveTextAsync([$"Run {Old}: the backup snap-1 of docs to {Out}.", runLead]);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Let it go"]);
                    break;
                case "one run, not listed":
                    await Expect(subs).ToHaveTextAsync([$"Run {Unlisted}.", runLead]);
                    break;
                case "every run":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Let every restore left unfinished go");
                    await Expect(subs).ToHaveTextAsync(
                    [
                        "3 restores left unfinished, each let go by its name as the service names them when you confirm.",
                        "The service will name them no more, and their notices are withdrawn. What each landed stays where it landed, "
                        + "and can still be resumed from the command line by its folder's name.",
                        "Untick any to keep. One left unfinished since this list was drawn goes too.",
                    ]);
                    await Expect(region.Locator(".picks label")).ToHaveTextAsync(
                        [$"{Old} · docs, begun 40 d ago", $"{NoSet} · begun 1 h ago", $"{Lately} · docs, begun 2 h ago"]);
                    await Expect(region.Locator("label[for=\"forget-all-runs-days\"]")).ToHaveTextAsync(
                        "Only those begun longer ago than this many days (optional; left empty, every one goes)");
                    await Expect(region.Locator("#forget-all-runs-days")).ToHaveAttributeAsync("placeholder", "every one");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Let them all go"]);
                    break;
                case "every run, one refused":
                case "every receipt, one refused":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Not every one was let go");
                    await Expect(subs).ToHaveTextAsync([part == "every run, one refused"
                        ? "Let go 1 of 2. 1 you unticked stays. The service would not let these go:"
                        : "Let go 2 of 3. The service would not let these go:"]);
                    await Expect(region.Locator("li")).ToHaveTextAsync([$"{(part == "every run, one refused" ? NoSet : Recent)} — {Busy}"]);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Close"]);
                    break;
                case "every receipt, some stay":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Some stay");
                    await Expect(subs).ToHaveTextAsync(["Let go 1. 1 whose run ended within 30 days stays.", "These stay:"]);
                    await Expect(region.Locator("li")).ToHaveTextAsync([$"{Unreadable} — does not say when its run ended, so it stays"]);
                    break;
                case "one receipt":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Let the receipt go");
                    await Expect(subs).ToHaveTextAsync(
                    [
                        $"The receipt of run {Kept}.",
                        "The service will keep it no more, and nothing brings it back. What its run restored stays where it landed.",
                    ]);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Let it go"]);
                    break;
                case "every receipt, some not shown":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Let every receipt go");
                    await Expect(subs).ToHaveTextAsync(
                    [
                        "The 4 receipts the service keeps, those not shown here too, each let go by its run as the service names them when you confirm.",
                        "The service will keep them no more, and nothing brings them back. What their runs restored stays where it landed.",
                        "Untick any shown here to keep it. Those not shown go.",
                    ]);
                    await Expect(region.Locator(".picks label")).ToHaveTextAsync(
                        [$"{Kept} · docs, ended 40 d ago", $"{Recent} · ended 1 h ago", $"{Unreadable} · unreadable"]);
                    await Expect(region.Locator("label[for=\"forget-all-receipts-days\"]")).ToHaveTextAsync(
                        "Only those whose run ended longer ago than this many days (optional; left empty, every one goes)");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Let them all go"]);
                    break;
                case "every receipt, all shown":
                    await Expect(subs.Nth(2)).ToHaveTextAsync("Untick any to keep.");
                    break;
                case "not restored":
                    await Expect(region.Locator("h3")).ToHaveTextAsync($"What run {Kept} did not restore");
                    await Expect(subs).ToHaveTextAsync($"Restored to {Out} — from its receipt; nothing was read from the backup.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(
                        $"failed docs/a.txt — {Damaged}\nskipped docs/b.txt\ndegraded docs/c.txt\nunheard docs/d.txt\n…and 2 more");
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                $"Not let go: {Refusal}Dismiss",
                "Let go.Dismiss",
                "The days take a whole number, at least one. Nothing was let go.Dismiss",
                $"Not let go: {Refusal}Dismiss",
                "Let go 1. 1 begun within 30 days stays. 1 you unticked stays.Dismiss",
                "Let go 1. 2 begun within 1 day stay.Dismiss",
                "Nothing was let go. 3 begun within 50 days stay.Dismiss",
                "Nothing was left to let go.Dismiss",
                $"Not let go: {Refusal}Dismiss",
                "Let go.Dismiss",
                "The days take a whole number, at least one. Nothing was let go.Dismiss",
                $"Not let go: {Refusal}Dismiss",
                $"The service could not read the receipt: {Refusal}Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }
}
