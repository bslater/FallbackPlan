using System.Globalization;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The restore wizard's first five steps, read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 22): a browser asking for <c>qps-ploc</c>
/// opens the wizard on a backup and unlocks it with no passphrase, the wrong
/// one, and the console process dropping the check, failing it in its words and
/// in none and answering it without a verdict; finds no set configured; chooses
/// a source among a replica on a path, in a bucket, in a container and at a
/// peer, unopened by the passphrase, refused in the service's words, answered
/// with no source and holding no backups, and this machine's records for a set
/// that ships directly; picks the date of a partial capture, a date before
/// every backup and a whole one, with the source's notes; sees the files load,
/// a folder with nothing in it, none ticked, one and more than six ticked, and
/// the backup proven at a destination chosen instead; and chooses where they
/// land, with and without the set's own folders, asking for no folder and for a
/// plan the service refuses. A kept plan whose set is not configured, and whose
/// source does not hold its backup, and a resume whose set is not configured,
/// named and not, and whose source does not hold its backup, are read too. No
/// word is cut short and none is English the page wrote. What the service and
/// the console process say is their own; a set's, a destination's and a file's
/// name, a path, a store's address, a backup's identity, a date and a time are
/// as they came. On each of these steps, as on the review that follows
/// (ADR-0237 Amendment 23), the wizard is read in the words' language, the
/// language the page is declared in (ADR-0237 Amendment 26); each toast said
/// from the words is read in them whole. Each heading, line, label, button,
/// title and toast said from the words is one word whole. A browser naming no
/// language reads the same parts in English, unmarked. This does not establish
/// FR-RST-003, which <see cref="RestoreWizardDomTests"/> holds.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class RestoreStepsPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const line of shown.querySelectorAll("p, li, label, button, h3, .rst-step, .tree-row, .field, option")) line.append(" ");
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>The lines of a part said from the words, and the words in bold inside them, each of which is one word whole.</summary>
    private const string WholeParts =
        ":is(h3, .dlg-sub:not(:has(> br)), .rst-line, p.subtle, label.field, div.field, .warnings li, #rst-summary, .radio-row label, .dlg-actions button)";

    /// <summary>A date and time as the browser formats them, which is the platform's to say.</summary>
    private const string WhenScript = """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    /// <summary>A day as the date field holds it, in this browser's clock.</summary>
    private const string DayScript = """ms => { const d = new Date(ms); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; }""";

    private const string Refusal = "the service is read-only now";

    private const string PlanRefusal = "the output folder is not writable";

    private const string ConsoleSays = "the console could not reach the service";

    private const string Note = "vault: one descriptor did not read";

    private const string OtherSetId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly string[] Files = ["notes.txt", "f1.txt", "f2.txt", "f3.txt", "f4.txt", "f5.txt", "f6.txt", "f7.txt"];

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, PlanRefusal, ConsoleSays, Note, "office.example:7443", "my-bucket", "bucket-dest", "blob-dest", "acct", "box",
        "/backups", "/restore/out", "/src", "vault", "office", "docs", "gone", "photos", "latest", "snap-1", "snap-0", "restore", .. Files,
    ];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool NoSets { get; set; }

        /// <summary>Whether the only set configured is another than the one the backups are of.</summary>
        public bool OtherSet { get; set; }

        /// <summary>Whether the set has no folders of its own and ships directly to its destinations.</summary>
        public bool Bare { get; set; }

        /// <summary>How the console process answers the passphrase's check itself, or null to let it answer.</summary>
        public string? Gate { get; set; }

        /// <summary>How the service answers a source's opening: <c>refused</c>, <c>odd</c>, <c>empty</c>, <c>without</c> the backup a plan or a run names, or with both backups.</summary>
        public string? Source { get; set; }

        public bool Notes { get; set; }

        /// <summary>The set the unfinished run is of.</summary>
        public string? ResumeSet { get; set; } = "gone";

        public bool PlanRefused { get; set; }

        /// <summary>Held, the service answers no listing of the backup's files until it is released.</summary>
        public TaskCompletionSource? HeldListing { get; set; }
    }

    private static SnapshotDescriptor Whole(ulong now) => Wire.Snapshot(now);

    private static SnapshotDescriptor Partial(ulong now) =>
        Wire.Snapshot(now - (10UL * 86_400_000), id: "snap-0") with { CaptureStatus = 2, Files = 1 };

    private static Func<ServiceCommand, ServiceResult> Answers(Service service, ulong now) => command =>
    {
        if (command is ListDirectoryCommand) service.HeldListing?.Task.Wait(TimeSpan.FromSeconds(30));
        return command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand when service.NoSets => new BackupSetsResult([]),
            ListBackupSetsCommand when service.OtherSet => new BackupSetsResult([Wire.Set("other", OtherSetId)]),
            ListBackupSetsCommand when service.Bare => new BackupSetsResult([Wire.Set() with { Root = "", DirectShip = true }]),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult(
            [
                new DestinationDescriptor("d1", "vault", "local-path", "/backups", null, null),
                new DestinationDescriptor("d2", "bucket-dest", "s3", null, null, null, Bucket: "my-bucket"),
                new DestinationDescriptor("d3", "blob-dest", "azure-blob", null, null, null, Account: "acct", Container: "box"),
                new DestinationDescriptor("d4", "office", "peer", null, new string('f', 64), "office.example:7443"),
            ]),
            ListSnapshotsCommand => new SnapshotsResult([Partial(now), Whole(now)]),
            ListRestoreRunsCommand => new RestoreRunsResult([new RestoreRunDescriptor("run-1", "snap-1", service.ResumeSet, "/restore/out", now)]),
            OpenRestoreSourceCommand when service.Source == "refused" => new ServiceError(ServiceErrorReason.Refused, Refusal),
            OpenRestoreSourceCommand when service.Source == "odd" => new AcknowledgedResult(),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging",
                service.Source switch { "empty" => [], "without" => [Partial(now)], _ => [Partial(now), Whole(now)] },
                service.Notes ? [Note] : []),
            ListDirectoryCommand { Path: null } => new DirectoryResult(
                "",
                [
                    .. Files.Select(name => new DirectoryEntryDescriptor(name, "file", 42, now, "same")),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                    new DirectoryEntryDescriptor("latest", "symlink", 0),
                ]),
            ListDirectoryCommand listing => new DirectoryResult(listing.Path!, []),
            PlanRestoreCommand when service.PlanRefused => new ServiceError(ServiceErrorReason.Refused, PlanRefusal),
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
            _ => new AcknowledgedResult(),
        };
    };

    /// <summary>The console process's answer to the passphrase's check, as the test has set it to give it, or its own.</summary>
    private static async Task GateAsync(IRoute route, Service service)
    {
        Task Answer(int status, object? body) => route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status, ContentType = "application/json", Body = body is null ? "" : JsonSerializer.Serialize(body),
        });

        switch (service.Gate)
        {
            case null:
                await route.ContinueAsync();
                return;
            case "dropped":
                await route.AbortAsync();
                return;
            case "said":
                await Answer(500, new Dictionary<string, string> { ["message"] = ConsoleSays });
                return;
            case "silent":
                await Answer(500, null);
                return;
            case "unsure":
                await Answer(200, new Dictionary<string, string> { ["outcome"] = "unavailable" });
                return;
            default:
                await Answer(200, new { outcome = "verified", grants = new Dictionary<string, string>() });
                return;
        }
    }

    /// <summary>Asks for what a control in the wizard asks for, as clicking it does.</summary>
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

    private static async Task CloseAsync(IPage page)
    {
        await page.ClickAsync("#rst [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Walks the five steps, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo, ulong now, Func<string, string, Task> read)
    {
        var said = new List<string>();
        var next = page.Locator("#rst [data-action=\"rst-continue\"]");
        var back = page.Locator("#rst [data-action=\"rst-back\"]");
        async Task StepAsync(ILocator control)
        {
            await page.EvaluateAsync("() => { document.getElementById('rst').dataset.stale = ''; }");
            await control.ClickAsync();
            await Expect(page.Locator("#rst:not([data-stale])")).ToHaveCountAsync(1);
        }

        await page.RouteAsync("**/api/restore-gate", route => GateAsync(route, service));
        await page.ClickAsync("[data-action=\"restore\"][data-snapshot=\"snap-0\"]");

        await read("unlock", "#rst");
        await StepAsync(next);
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#rst-passphrase", "not the passphrase");
        await StepAsync(next);
        await read("unlock, wrong", "#rst");
        foreach (var gate in new[] { "dropped", "said", "silent", "unsure" })
        {
            service.Gate = gate;
            await page.FillAsync("#rst-passphrase", Wire.Passphrase);
            await StepAsync(next);
            await read($"unlock, {gate}", "#rst");
        }
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        service.Gate = "nogrants";
        service.NoSets = true;
        await next.ClickAsync();
        said.Add(await ToastAsync(page, pseudo));
        service.NoSets = false;

        await StepAsync(next);
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await read("source", "#rst");
        await StepAsync(next);
        await read("source, not opened", "#rst");
        await StepAsync(back);
        service.Gate = null;
        await StepAsync(next);
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        service.Source = "refused";
        await StepAsync(next);
        said.Add(await ToastAsync(page, pseudo));
        await read("source, refused", "#rst");
        service.Source = "odd";
        await StepAsync(next);
        await read("source, unsaid", "#rst");
        service.Source = "empty";
        await StepAsync(next);
        await read("source, no backups", "#rst");
        service.Source = null;
        service.Notes = true;
        await StepAsync(next);
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await read("date, partial", "#rst");
        await page.FillAsync("#rst-date", "2000-01-01");
        await StepAsync(next);
        await read("date, none before", "#rst");
        await page.FillAsync("#rst-date", await page.EvaluateAsync<string>(DayScript, (double)now));
        service.HeldListing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await next.ClickAsync();
        await Expect(page.Locator("#rst-tree")).ToBeVisibleAsync();
        await read("files, loading", "#rst");
        service.HeldListing.SetResult();
        service.HeldListing = null;
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
        await StepAsync(back);
        await read("date, whole", "#rst");
        await StepAsync(next);
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
        await read("files", "#rst");
        await next.ClickAsync();
        said.Add(await ToastAsync(page, pseudo));
        await page.ClickAsync("#rst-tree [data-action=\"rst-open\"][data-path=\"photos\"]");
        await Expect(page.Locator("#rst-tree .tree-row")).ToHaveCountAsync(Files.Length + 2);
        await Expect(page.Locator("#rst-tree p.subtle")).ToHaveCountAsync(1);
        await read("files, an empty folder", "#rst");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await read("files, one", "#rst");
        foreach (var name in Files.Skip(1)) await page.CheckAsync($"input[data-rst-mark=\"{name}\"]");
        await read("files, more", "#rst");
        await AskAsync(page, "rst-use-proven", new() { ["snapshot"] = "snap-1", ["destination"] = "vault" });
        await Expect(page.Locator("#rst-proven-chosen")).ToBeVisibleAsync();
        // The backup chosen lists its files afresh, and the listing's answer
        // draws the wizard again in a new region: a read before it lands can
        // be of a region already taken from the page, which no language reaches.
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
        await read("files, proven", "#rst");
        await StepAsync(next);
        await Expect(page.Locator("#rst-output")).ToBeVisibleAsync();
        await read("target", "#rst");
        await next.ClickAsync();
        said.Add(await ToastAsync(page, pseudo));
        await page.FillAsync("#rst-output", "/restore/out");
        service.PlanRefused = true;
        await next.ClickAsync();
        said.Add(await ToastAsync(page, pseudo));
        await read("review", "#rst");
        service.PlanRefused = false;

        for (var step = 6; step > 1; step--) await StepAsync(back);
        service.Bare = true;
        await StepAsync(next);
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await read("source, records", "#rst");
        await StepAsync(next);
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await StepAsync(next);
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await StepAsync(next);
        await Expect(page.Locator("#rst-output")).ToBeVisibleAsync();
        await read("target, no folders", "#rst");
        await CloseAsync(page);
        service.Bare = false;
        service.Notes = false;

        await page.SetInputFilesAsync("#kept-plan-file", new FilePayload
        {
            Name = "approved.json", MimeType = "application/json", Buffer = RestoreKeptPlanDomTests.KeptFile(),
        });
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        service.OtherSet = true;
        await next.ClickAsync();
        said.Add(await ToastAsync(page, pseudo));
        service.OtherSet = false;
        await next.ClickAsync();
        await Expect(page.Locator("#rst-set")).ToBeDisabledAsync();
        service.Source = "without";
        await StepAsync(next);
        await read("source, kept, not held", "#rst");
        await CloseAsync(page);

        foreach (var set in new[] { "gone", null, "docs" })
        {
            service.ResumeSet = set;
            await AskAsync(page, "resume-run", new() { ["run"] = "run-1" });
            await page.FillAsync("#rst-passphrase", Wire.Passphrase);
            await next.ClickAsync();
            if (set != "docs")
            {
                said.Add(await ToastAsync(page, pseudo));
                await CloseAsync(page);
            }
        }
        await Expect(page.Locator("#rst-set")).ToBeDisabledAsync();
        await StepAsync(next);
        await read("source, resumed, not held", "#rst");
        await CloseAsync(page);
        service.Source = null;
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
        await Expect(page.Locator("[data-action=\"restore\"][data-snapshot=\"snap-0\"]")).ToBeVisibleAsync();
        return (context, page, service, now);
    }

    [TestMethod]
    public async Task TheRestoreWizardsFirstSteps_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, "qps-ploc");
        await using var owned = context;
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(region), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
            foreach (var line in await region.Locator(WholeParts).AllTextContentsAsync()) WholeWord(line.Trim());
            foreach (var step in await region.Locator(".rst-step").AllTextContentsAsync()) WholeWord(step.TrimEnd().TrimEnd('✓').Trim());
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, now, ReadAsync)).Select(line => ("toast", line)));

        var when = await page.EvaluateAsync<string>(WhenScript, (double)now);
        var earlier = await page.EvaluateAsync<string>(WhenScript, (double)Partial(now).CapturedAt);
        var days = new[]
        {
            await page.EvaluateAsync<string>(DayScript, (double)now),
            await page.EvaluateAsync<string>(DayScript, (double)Partial(now).CapturedAt),
            DateTimeOffset.FromUnixTimeMilliseconds((long)now).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset.FromUnixTimeMilliseconds((long)Partial(now).CapturedAt).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-restore-steps-nowhere"),
            [.. Supplied.Concat([when, earlier, .. days]).OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheRestoreWizardsFirstSteps_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var (context, page, service, now) = await OpenAsync(harness, null);
        await using var owned = context;
        var when = await page.EvaluateAsync<string>(WhenScript, (double)now);
        var earlier = await page.EvaluateAsync<string>(WhenScript, (double)Partial(now).CapturedAt);
        var today = await page.EvaluateAsync<string>(DayScript, (double)now);
        const string Lead =
            "Enter the repository passphrase. It is checked by this console process against the key the service publishes for each "
            + "backup set and sent nowhere — the service receives only a grant sealed to it.";

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            var warnings = region.Locator(".warnings li");
            var sub = region.Locator(".dlg-sub");
            switch (part)
            {
                case "unlock":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Restore");
                    await Expect(region.Locator(".rst-step")).ToHaveTextAsync(
                        ["1. Unlock", "2. Source", "3. Date", "4. Files", "5. Target", "6. Restore"]);
                    await Expect(sub).ToHaveTextAsync(Lead);
                    await Expect(sub.Locator("b")).ToHaveTextAsync("this console process");
                    await Expect(region.Locator("label[for=\"rst-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Next ›"]);
                    await Expect(warnings).ToHaveCountAsync(0);
                    break;
                case "unlock, wrong":
                    await Expect(warnings).ToHaveTextAsync(["That passphrase does not open the repository."]);
                    break;
                case "unlock, dropped":
                    await Expect(warnings).ToHaveTextAsync(
                        ["The passphrase cannot be checked — the console process stopped answering. Nothing can be shown or restored without it."]);
                    break;
                case "unlock, said":
                    await Expect(warnings).ToHaveTextAsync(
                        [$"The passphrase cannot be checked — {ConsoleSays}. Nothing can be shown or restored without it."]);
                    break;
                case "unlock, silent":
                    await Expect(warnings).ToHaveTextAsync(
                        ["The passphrase cannot be checked — the gate refused. Nothing can be shown or restored without it."]);
                    break;
                case "unlock, unsure":
                    await Expect(warnings).ToHaveTextAsync(["The passphrase cannot be checked. Nothing can be shown or restored without it."]);
                    break;
                case "source":
                    await Expect(region.Locator(".rst-step").First).ToHaveTextAsync("1. Unlock ✓");
                    await Expect(region.Locator(".rst-step [role=\"img\"]")).ToHaveAttributeAsync("aria-label", "done");
                    await Expect(sub).ToHaveTextAsync(
                        "Where to restore from. A destination's replica serves when this machine's own archive is damaged or gone — a "
                        + "peer's travels the paired connection, a store's its endpoint.");
                    await Expect(sub.Locator("b")).ToHaveTextAsync("from");
                    await Expect(region.Locator("label[for=\"rst-set\"]")).ToHaveTextAsync("Backup set");
                    await Expect(region.Locator("#rst-src-said")).ToHaveTextAsync("Source");
                    await Expect(region.Locator(".radio-block")).ToHaveTextAsync(
                    [
                        "This machine's staging archive the service's own copy",
                        "vault replica at /backups",
                        "bucket-dest replica in bucket my-bucket, over the network",
                        "blob-dest replica in container box of account acct, over the network",
                        "office replica at peer office.example:7443, over the network",
                    ]);
                    await Expect(region.Locator(".radio-block .mono")).ToHaveTextAsync(["/backups", "my-bucket", "box", "acct", "office.example:7443"]);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "‹ Back", "Open source"]);
                    break;
                case "source, not opened":
                    await Expect(warnings).ToHaveTextAsync(["That passphrase does not open set 'docs' — each set answers to its own."]);
                    break;
                case "source, refused":
                    await Expect(warnings).ToHaveTextAsync([$"The source would not open: {Refusal}"]);
                    break;
                case "source, unsaid":
                    await Expect(warnings).ToHaveTextAsync(["The source would not open."]);
                    break;
                case "source, no backups":
                    await Expect(warnings).ToHaveTextAsync(["This source holds no backups of the set."]);
                    break;
                case "source, records":
                    await Expect(region.Locator(".radio-block").First).ToHaveTextAsync(
                        "This machine's records content read from this set's destinations");
                    break;
                case "source, kept, not held":
                    await Expect(warnings).ToHaveTextAsync(["This source does not hold the backup this plan restores; choose another."]);
                    break;
                case "source, resumed, not held":
                    await Expect(warnings).ToHaveTextAsync(["This source does not hold the backup this run restores; choose another."]);
                    break;
                case "date, partial":
                    await Expect(sub).ToHaveTextAsync(
                    [
                        $"The restore uses the last backup at or before this date Source notes: {Note}",
                        $"Effective backup: {earlier} snap-0… · 1 file · partial capture",
                    ]);
                    await Expect(sub.Locator("b")).ToHaveTextAsync(["last backup at or before", earlier]);
                    await Expect(region.Locator("label[for=\"rst-date\"]")).ToHaveTextAsync("Effective date");
                    await Expect(region.Locator("p.subtle")).ToHaveTextAsync(
                        new System.Text.RegularExpressions.Regex(@"^Backups exist for: \d{4}-\d{2}-\d{2} · \d{4}-\d{2}-\d{2}$"));
                    break;
                case "date, none before":
                    await Expect(warnings).ToHaveTextAsync([$"No backup exists at or before this date — the earliest here is {earlier}."]);
                    break;
                case "date, whole":
                    await Expect(sub.Last).ToHaveTextAsync($"Effective backup: {when} snap-1… · 3 files");
                    break;
                case "files, loading":
                    await Expect(region.Locator("#rst-tree")).ToHaveTextAsync("Loading…");
                    break;
                case "files":
                    await Expect(sub).ToHaveTextAsync($"Tick the files and folders to restore from the backup of {when}.");
                    await Expect(region.Locator("input[data-rst-mark=\"notes.txt\"]")).ToHaveAttributeAsync("aria-label", "Restore notes.txt");
                    await Expect(region.Locator(".tree-row").Nth(Files.Length).Locator(".kind-ico [role=\"img\"]"))
                        .ToHaveAttributeAsync("aria-label", "folder");
                    await Expect(region.Locator(".tree-row").Nth(Files.Length + 1).Locator(".kind-ico [role=\"img\"]"))
                        .ToHaveAttributeAsync("aria-label", "link");
                    await Expect(region.Locator(".tree-row").First.Locator(".kind-ico [role=\"img\"]")).ToHaveAttributeAsync("aria-label", "file");
                    await Expect(region.Locator("#rst-summary")).ToHaveTextAsync("Nothing selected yet — tick what to restore.");
                    break;
                case "files, an empty folder":
                    await Expect(region.Locator("#rst-tree p.subtle")).ToHaveTextAsync("(empty)");
                    break;
                case "files, one":
                    await Expect(region.Locator("#rst-summary")).ToHaveTextAsync("1 selection: notes.txt");
                    break;
                case "files, more":
                    await Expect(region.Locator("#rst-summary")).ToHaveTextAsync(
                        "8 selections: notes.txt, f1.txt, f2.txt, f3.txt, f4.txt, f5.txt … and 2 more");
                    break;
                case "files, proven":
                    await Expect(region.Locator("#rst-proven-chosen")).ToHaveTextAsync(
                        "This is the newest backup proven at vault; what was ticked is ticked here where this backup holds it.");
                    break;
                case "target":
                    await Expect(sub).ToHaveTextAsync(
                        "Where the files land — a path on the service's machine; content never crosses to this page.");
                    await Expect(sub.Locator("b")).ToHaveTextAsync("service's");
                    await Expect(region.Locator(".radio-block")).ToHaveTextAsync(["A folder I choose", "The original location /src"]);
                    await Expect(region.Locator("label[for=\"rst-output\"]")).ToHaveTextAsync("The folder's path");
                    await Expect(region.Locator("#rst-output")).ToHaveAttributeAsync("placeholder", $"/home/you/restore-{today}");
                    await Expect(region.Locator("[data-action=\"picker-browse\"]")).ToHaveTextAsync("Browse…");
                    await Expect(region.Locator("#rst-existing-said")).ToHaveTextAsync("If a file already exists there");
                    await Expect(region.Locator(".radio-row label")).ToHaveTextAsync(
                    [
                        $"keep both — the restored copy is written beside it as name (restored {today}).ext",
                        "overwrite the existing file",
                    ]);
                    break;
                case "target, no folders":
                    await Expect(region.Locator(".radio-block").Last).ToHaveTextAsync("The original location the set is no longer configured");
                    await Expect(region.Locator("input[name=rst-target][value=\"original\"]")).ToBeDisabledAsync();
                    break;
                case "review":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Restore");
                    await Expect(region.Locator(".rst-step").Last).ToHaveTextAsync("6. Restore");
                    await Expect(region.Locator("p.subtle")).ToHaveTextAsync(
                        "No plan could be made, so there is nothing to confirm. Go back and continue to plan again.");
                    break;
                default:
                    await Expect(region.Locator(".rst-step").Last).ToHaveTextAsync("6. Restore");
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                "Enter the passphrase.Dismiss",
                "No backup sets are configured.Dismiss",
                $"The source would not open: {Refusal}Dismiss",
                "Tick at least one file or folder.Dismiss",
                "Choose an output folder — it is a path on the service's machine.Dismiss",
                $"The plan refused: {PlanRefusal}Dismiss",
                "The set this plan's backup is of is not configured.Dismiss",
                "The set this restore was of, 'gone', is not configured.Dismiss",
                "The set this restore was of, 'unknown', is not configured.Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, now, ReadAsync));
    }
}
