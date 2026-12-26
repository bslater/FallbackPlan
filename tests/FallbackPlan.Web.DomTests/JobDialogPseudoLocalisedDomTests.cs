using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A job's dialog, its reports and the passphrase gate before them, read in the
/// pseudo-localised culture (NFR-UX-002, ADR-0237 Amendment 16): a browser
/// asking for <c>qps-ploc</c> opens a run that kept a record and a partial
/// snapshot listed here, one whose snapshot is whole, one whose snapshot is not
/// listed and whose record predates the run record, with and without a detail,
/// and one that committed no snapshot; reads what a run changed against the
/// previous backup, with samples cut short, with nothing else changed, and for
/// a set's first backup; reads what a run could not capture, more than it shows
/// and nothing; and meets the gate for each look that asks for it: refused when
/// empty, with the wrong passphrase, with the console process unable to check
/// it in its words and in none, not answering, refusing in its words and in
/// none, with the backup refusing to open and opening to an answer the page
/// does not know, and for a set not configured here, each look refused once. No
/// word is cut short and none is English the page wrote. What the service and
/// the console process say is their own; a set's name, a path, a snapshot's id,
/// a capture failure's reason as the service sent it, a size and a date are as
/// they came. The dialog, the gate and each report and toast said from the
/// words are read in the words' language, the language the page is declared in
/// (ADR-0237 Amendment 26), and nothing inside them marks itself but an older
/// record's detail, the service's, marked as of a language not known (ADR-0238
/// Amendment 3), and what the backup said of each file it could not capture,
/// kept in its snapshot in no language it names (ADR-0238 Amendment 5); each
/// toast said from the words, each line the gate says, each run's heading and
/// each reason a failure is given is one word whole. A browser naming no
/// language reads the same parts in English, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class JobDialogPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const long MiB = 1024 * 1024;

    private const string Refusal = "the service is read-only now";

    private const string Held = "vault: held, proven";

    private const string Locked = "locked.db";

    private const string Denied = "Access denied.";

    private const string ConsoleSays = "the console could not reach the service";

    private const string Unchecked = "the service published no sealing key";

    private const string Lost = "the record went with the old state directory";

    private const string Unlisted = "e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, Held, Locked, Denied, ConsoleSays, Unchecked, Lost, "docs", "permission", "busy",
        "fresh.txt", "fresh-2.txt", "old.txt", "gone.txt", "first.txt", "first-2.txt", "notes.db", "snap-1", "snap-2", "snap-9", "MiB",
    ];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public string Changes { get; set; } = "sampled";

        public bool NothingFailed { get; set; }

        public string Open { get; set; } = "opens";

        /// <summary>How the console process answers the gate itself, or null to let it answer.</summary>
        public string? Gate { get; set; }
    }

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListSnapshotsCommand => new SnapshotsResult(
            [Wire.Snapshot(now, "snap-1") with { Files = 1, CaptureStatus = 2, Destinations = [Held] }, Wire.Snapshot(now, "snap-2")]),
        ListJobsCommand => new JobsResult(
        [
            new JobDescriptor("job-1", Wire.SetId, JobState.CompletedWithFailures, now - 7_200_000, now, "snap-1", null,
                FilesSeen: 5, FilesDone: 4, FilesReused: 2, FilesFailed: 1, BytesSeen: 3 * MiB, BytesStored: MiB, TotalFiles: 6),
            new JobDescriptor("job-2", Wire.SetId, JobState.Complete, now - 300_000, now, "snap-9", null),
            new JobDescriptor("job-3", Wire.SetId, JobState.Cancelled, now - 10_000, now, null, null,
                FilesSeen: 1, FilesDone: 1, FilesReused: 1, FilesFailed: 0, BytesSeen: 512, BytesStored: 0),
            new JobDescriptor("job-4", Wire.SetId, JobState.Complete, now - 60_000, now, null, Lost),
            new JobDescriptor("job-5", Wire.SetId, JobState.Complete, now - 30_000, now, "snap-2", null),
        ]),
        OpenRestoreSourceCommand when service.Open == "refuses" => new ServiceError(ServiceErrorReason.Refused, Refusal),
        OpenRestoreSourceCommand when service.Open == "unknown" => new AcknowledgedResult(),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now, "snap-1")], []),
        _ when service.Refuses && command is JobChangesCommand or JobFailuresCommand
            => new ServiceError(ServiceErrorReason.Refused, Refusal),
        JobChangesCommand => service.Changes switch
        {
            "first" => new JobChangesResult("docs", "snap-1", null, null, 0,
                New: new ChangeBucketDescriptor(2, ["first.txt", "first-2.txt"]), Changed: new ChangeBucketDescriptor(0, []),
                Removed: new ChangeBucketDescriptor(0, []), SampleLimit: 20),
            "still" => new JobChangesResult("docs", "snap-1", "snap-0", now - 86_400_000, 1,
                New: new ChangeBucketDescriptor(0, []), Changed: new ChangeBucketDescriptor(0, []),
                Removed: new ChangeBucketDescriptor(0, []), SampleLimit: 20),
            _ => new JobChangesResult("docs", "snap-1", "snap-0", now - 86_400_000, 5,
                New: new ChangeBucketDescriptor(3, ["fresh.txt", "fresh-2.txt"]), Changed: new ChangeBucketDescriptor(1, ["old.txt"]),
                Removed: new ChangeBucketDescriptor(1, ["gone.txt"]), SampleLimit: 2),
        },
        JobFailuresCommand => service.NothingFailed
            ? new JobFailuresResult("docs", "snap-1", 0, [], 100)
            : new JobFailuresResult("docs", "snap-1", 3,
                [new CaptureFailureDescriptor(Locked, "permission", Denied), new CaptureFailureDescriptor("notes.db", "busy", Denied)], 2),
        _ => new AcknowledgedResult(),
    };

    /// <summary>The console process's answer to the gate, as the test has set it to give it, or its own.</summary>
    private static async Task GateAsync(IRoute route, Service service)
    {
        Dictionary<string, string>? body = service.Gate switch
        {
            "unchecked" => new() { ["outcome"] = "unavailable", ["detail"] = Unchecked },
            "mute" => new() { ["outcome"] = "unavailable" },
            "said" => new() { ["kind"] = "service_unreachable", ["message"] = ConsoleSays },
            _ => null,
        };
        switch (service.Gate)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "silent":
                await route.FulfillAsync(new RouteFulfillOptions { Status = 503, Body = "" });
                return;
            default:
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = service.Gate == "said" ? 503 : 200, ContentType = "application/json", Body = JsonSerializer.Serialize(body),
                });
                return;
        }
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness, Service service)
    {
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/restore-gate", route => GateAsync(route, service));
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        await Expect(page.Locator("#view-jobs [data-action=\"job-details\"]")).ToHaveCountAsync(5);
        return page;
    }

    /// <summary>
    /// Only what was said before anything said its language marks itself
    /// inside a part, as of a language not known: an older record's detail,
    /// and what the backup said of each file it could not capture.
    /// </summary>
    private static async Task MarkedWithinAsync(IPage page, string part, string selector)
    {
        var marked = page.Locator($"{selector} [lang]");
        string[] unknown = part switch
        {
            "run, an older record with its detail" => [Lost],
            "failures" => [Denied, Denied],
            _ => [],
        };
        await Expect(marked).ToHaveCountAsync(unknown.Length);
        for (var at = 0; at < unknown.Length; at++)
        {
            await Expect(marked.Nth(at)).ToHaveTextAsync(unknown[at]);
            Assert.AreEqual("", await marked.Nth(at).GetAttributeAsync("lang"), part);
        }
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Asks for a control the page does not draw just now, as a stale listing or a notice would.</summary>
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

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, bool pseudo, int count = 1)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(count);
        var said = new List<string>();
        for (var at = 0; at < count; at++)
        {
            var toast = shown.Nth(at);
            if (pseudo)
            {
                Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(toast), ignoreCase: true, CultureInfo.InvariantCulture);
                WholeWord(await toast.Locator(".toast-text").TextContentAsync() ?? "");
            }
            else
            {
                Assert.IsNull(await toast.GetAttributeAsync("lang"));
            }
            await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
    }

    private static async Task DetailsAsync(IPage page, string job)
    {
        await CloseAsync(page);
        await page.ClickAsync($"#view-jobs [data-action=\"job-details\"][data-job=\"{job}\"]");
        await Expect(page.Locator("#job-details")).ToBeVisibleAsync();
    }

    private static async Task UnlockAsync(IPage page, string passphrase)
    {
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();
        await page.FillAsync("#gate-passphrase", passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
    }

    /// <summary>Unlocks the gate with each answer it can meet, reading what it says of each, then lets it open.</summary>
    private static async Task GateWalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read, List<string> said)
    {
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        said.AddRange(await ToastsAsync(page, pseudo));
        await UnlockAsync(page, "not the passphrase of anything here");
        await Expect(page.Locator("#gate-said li")).ToHaveCountAsync(1);
        await read("gate, wrong", "#passphrase-gate");
        foreach (var answer in new[] { "unchecked", "mute", "dropped", "silent", "said" })
        {
            service.Gate = answer;
            var before = await page.Locator("#gate-said li").TextContentAsync();
            await UnlockAsync(page, Wire.Passphrase);
            await Expect(page.Locator("#gate-said li")).Not.ToHaveTextAsync(before ?? "");
            await read($"gate, {answer}", "#passphrase-gate");
        }
        service.Gate = null;
        service.Open = "refuses";
        await UnlockAsync(page, Wire.Passphrase);
        said.AddRange(await ToastsAsync(page, pseudo));
        await read("gate, the backup refuses", "#passphrase-gate");
        service.Open = "unknown";
        await UnlockAsync(page, Wire.Passphrase);
        await Expect(page.Locator("#gate-said li")).Not.ToContainTextAsync(Refusal);
        await read("gate, the backup answers otherwise", "#passphrase-gate");
        service.Open = "opens";
        await UnlockAsync(page, Wire.Passphrase);
    }

    /// <summary>Walks every part, reading each at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, Func<string, string, Task> read)
    {
        var said = new List<string>();

        await DetailsAsync(page, "job-1");
        await read("run", "#job-details");
        await DetailsAsync(page, "job-2");
        await read("run, an older record", "#job-details");
        await DetailsAsync(page, "job-3");
        await read("run, no snapshot", "#job-details");
        await DetailsAsync(page, "job-4");
        await read("run, an older record with its detail", "#job-details");
        await DetailsAsync(page, "job-5");
        await read("run, a whole capture", "#job-details");

        await DetailsAsync(page, "job-1");
        await page.ClickAsync("#job-details [data-action=\"job-changes\"]");
        await read("gate, a run's changes", "#passphrase-gate");
        await GateWalkAsync(page, service, pseudo, read, said);
        await read("changes", "#report");
        foreach (var changes in new[] { "still", "first" })
        {
            service.Changes = changes;
            await DetailsAsync(page, "job-1");
            await page.ClickAsync("#job-details [data-action=\"job-changes\"]");
            await UnlockAsync(page, Wire.Passphrase);
            await read($"changes, {changes}", "#report");
        }
        service.Changes = "sampled";

        await DetailsAsync(page, "job-1");
        await page.ClickAsync("#job-details [data-action=\"job-failures\"]");
        await read("gate, a run's failures", "#passphrase-gate");
        await UnlockAsync(page, Wire.Passphrase);
        await read("failures", "#report");
        service.NothingFailed = true;
        await DetailsAsync(page, "job-1");
        await page.ClickAsync("#job-details [data-action=\"job-failures\"]");
        await UnlockAsync(page, Wire.Passphrase);
        await read("failures, none", "#report");
        service.NothingFailed = false;

        service.Refuses = true;
        foreach (var look in new[] { "job-changes", "job-failures" })
        {
            await DetailsAsync(page, "job-1");
            await page.ClickAsync($"#job-details [data-action=\"{look}\"]");
            await UnlockAsync(page, Wire.Passphrase);
            said.AddRange(await ToastsAsync(page, pseudo));
        }
        service.Refuses = false;
        await CloseAsync(page);

        await DetailsAsync(page, "job-1");
        await page.ClickAsync("#job-details [data-action=\"browse\"]");
        await read("gate, browsing", "#passphrase-gate");
        await CloseAsync(page);
        await AskAsync(page, "what-changed", "set", "docs");
        await read("gate, comparing", "#passphrase-gate");
        await CloseAsync(page);
        await AskAsync(page, "restore-receipt-files", "run", "0123456789abcdef", "set-id", Wire.SetId);
        await read("gate, a receipt", "#passphrase-gate");
        await CloseAsync(page);
        await AskAsync(page, "notice-names", "set", Wire.SetId);
        await read("gate, a notice", "#passphrase-gate");
        await CloseAsync(page);
        await AskAsync(page, "notice-names", "set", Unlisted);
        said.AddRange(await ToastsAsync(page, pseudo));
        return said;
    }

    [TestMethod]
    public async Task AJobsDialog_ItsReports_AndTheGate_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness, service);
        var dates = await page.EvaluateAsync<string[]>(
            """ms => ms.map(at => new Date(at).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }))""",
            new[] { (double)(now - 7_200_000), (double)(now - 300_000), (double)(now - 10_000), (double)(now - 60_000), (double)(now - 30_000) });
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            await Expect(page.Locator(selector)).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(selector)), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await MarkedWithinAsync(page, part, selector);
            if (part.StartsWith("gate, ", StringComparison.Ordinal) && await page.Locator("#gate-said li").CountAsync() > 0)
            {
                WholeWord(await page.Locator("#gate-said li").TextContentAsync() ?? "");
            }
            if (part.StartsWith("run", StringComparison.Ordinal)) WholeWord(await page.Locator($"{selector} h3").TextContentAsync() ?? "");
            if (part == "failures")
            {
                var report = await page.Locator($"{selector} pre.report").TextContentAsync() ?? "";
                foreach (var why in report.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal))) WholeWord(why.Trim());
            }
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-job-dialog-nowhere"),
            [.. Supplied.Concat(dates).OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task AJobsDialog_ItsReports_AndTheGate_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness, service);
        var started = await page.EvaluateAsync<string>(
            """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""", (double)(now - 7_200_000));
        const string Lead =
            "{0} shows the names of files in docs, so it needs the passphrase the backup was set up with. It is checked here, "
            + "in this console process, and goes no further; it is asked for again next time.";

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await MarkedWithinAsync(page, part, selector);
            var report = region.Locator("pre.report");
            switch (part)
            {
                case "run":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("docs — Partial");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync($"Started {started} · what this run did, from its own record.");
                    await Expect(report).ToHaveTextAsync(
                        "took 2.0 h\n4 files captured of 6 planned\n2 unchanged (re-used without re-reading their bytes)\n"
                        + "1 unreadable — see Failures\n3.0 MiB read · 1.0 MiB newly stored\n\nsnapshot snap-1… · 1 file · partial capture\n  "
                        + Held);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["What changed", "Failures", "Browse snapshot", "Close"]);
                    break;
                case "run, an older record":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("docs — Complete");
                    await Expect(report).ToHaveTextAsync(
                        "took 5 min\nno run record survives for this job\n(this run predates the per-run record; newer runs carry their numbers)\n\n"
                        + "snapshot snap-9…");
                    break;
                case "run, no snapshot":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("docs — Cancelled");
                    await Expect(report).ToHaveTextAsync(
                        "took 10 s\n1 file captured\n1 unchanged (re-used without re-reading their bytes)\n512 B read · 0 B newly stored\n\n"
                        + "no snapshot was committed by this run");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Close");
                    break;
                case "run, an older record with its detail":
                    await Expect(report).ToHaveTextAsync(
                        $"took 1 min\n{Lost}\n(this run predates the per-run record; newer runs carry their numbers)\n\n"
                        + "no snapshot was committed by this run");
                    break;
                case "run, a whole capture":
                    await Expect(report).ToHaveTextAsync(
                        "took 30 s\nno run record survives for this job\n(this run predates the per-run record; newer runs carry their numbers)\n\n"
                        + "snapshot snap-2… · 3 files · complete capture");
                    break;
                case "gate, a run's changes":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Enter the passphrase");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(string.Format(CultureInfo.InvariantCulture, Lead, "What a run changed"));
                    await Expect(region.Locator(".dlg-sub b")).ToHaveTextAsync("docs");
                    await Expect(region.Locator("label[for=\"gate-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Unlock"]);
                    break;
                case "gate, a run's failures":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(string.Format(CultureInfo.InvariantCulture, Lead, "What a run could not capture"));
                    break;
                case "gate, browsing":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(string.Format(CultureInfo.InvariantCulture, Lead, "Browsing a snapshot"));
                    break;
                case "gate, comparing":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(string.Format(CultureInfo.InvariantCulture, Lead, "Comparing with the last backup"));
                    break;
                case "gate, a receipt":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        string.Format(CultureInfo.InvariantCulture, Lead, "Reading what the restore did not restore"));
                    break;
                case "gate, a notice":
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(string.Format(CultureInfo.InvariantCulture, Lead, "Showing this notice's files"));
                    break;
                case "gate, wrong":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync(
                        "That passphrase does not open this backup. Enter the passphrase this backup was set up with.");
                    break;
                case "gate, unchecked":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync(
                        $"The passphrase cannot be checked — {Unchecked}. Nothing can be shown without it.");
                    break;
                case "gate, mute":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync("The passphrase cannot be checked. Nothing can be shown without it.");
                    break;
                case "gate, dropped":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync(
                        "The passphrase cannot be checked — the console process stopped answering. Nothing can be shown without it.");
                    break;
                case "gate, silent":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync(
                        "The passphrase cannot be checked — the gate refused. Nothing can be shown without it.");
                    break;
                case "gate, said":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync(
                        $"The passphrase cannot be checked — {ConsoleSays}. Nothing can be shown without it.");
                    break;
                case "gate, the backup refuses":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync($"The backup would not open: {Refusal}");
                    break;
                case "gate, the backup answers otherwise":
                    await Expect(region.Locator("#gate-said li")).ToHaveTextAsync("The backup would not open.");
                    break;
                case "changes":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("What this run changed under 'docs'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("Against the set's previous snapshot, from the repository's own record.");
                    await Expect(report).ToHaveTextAsync(
                        "vs the previous backup: 5 unchanged\n\n3 new\n  fresh.txt\n  fresh-2.txt\n  … and 1 more\n1 changed\n  old.txt\n"
                        + "1 removed\n  gone.txt");
                    break;
                case "changes, still":
                    await Expect(report).ToHaveTextAsync("vs the previous backup: 1 unchanged — nothing else changed");
                    break;
                case "changes, first":
                    await Expect(report).ToHaveTextAsync("the set's first backup — everything is new\n\n2 new\n  first.txt\n  first-2.txt");
                    break;
                case "failures":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Failures of this run under 'docs'");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("From the snapshot's error manifest — each path with its typed reason.");
                    await Expect(report).ToHaveTextAsync(
                        $"3 failures\n\n{Locked}\n  permission — {Denied}\nnotes.db\n  busy — {Denied}\n… and 1 more");
                    break;
                case "failures, none":
                    await Expect(report).ToHaveTextAsync("0 failures\n\nnothing failed — every file the run saw was captured");
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "Enter the passphrase.Dismiss",
                $"The backup would not open: {Refusal}Dismiss",
                $"The service could not diff this run: {Refusal}Dismiss",
                $"The service could not read the failure record: {Refusal}Dismiss",
                "That backup's set is not configured here, so there is nothing to unlock it with.Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }
}
