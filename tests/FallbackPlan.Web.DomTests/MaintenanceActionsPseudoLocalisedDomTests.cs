using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the Maintenance view's actions answer, and the confirmations of
/// retention, of a snapshot's deletion and of a restart, read in the
/// pseudo-localised culture (NFR-UX-002, ADR-0237 Amendment 15): a browser
/// asking for <c>qps-ploc</c> verifies, clean, with failures and with sealed
/// records; checks, clean and with findings; verifies a destination, clean and
/// damaged; syncs from the view and from a set's card; runs retention dry;
/// applies it, without a passphrase, with the wrong one, refused with a reason
/// and without, with the console process not answering, refusing in its words
/// and in none, and applied; deletes a snapshot, asked while the service
/// answers, refused, answered unexpectedly, with nothing to report, of a set
/// not listed, with each passphrase refusal and console answer, deleted and
/// pending on copies and on none; views the configuration; and restarts the
/// service; each refused once. No word is cut short and none is English the
/// page wrote. What the service and the console process say is their own; a
/// set's, a snapshot's and a destination's name, a depth as the command line
/// spells it, the configuration's spellings, a date and each word a person
/// types to confirm are as they came. Each dialog, each report and each toast
/// said from the words is read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26), and nothing inside them marks itself; a
/// toast wholly the console process's words, beside a service that does not
/// answer in them, is marked as of a language not known, and its Dismiss is the
/// page's. Each toast said from the words, and each line the page says beside a
/// passphrase, is one word whole, whatever its holes hold. A browser naming no
/// language reads the same parts in English, unmarked. Each line of a sync's, a
/// retention pass's and a deletion's answer is drawn from its parts (ADR-0238
/// Amendment 9): a line quoting what a destination's ledger kept marks the
/// quote with the language it was kept in, and a line from a service before
/// 1.125 is marked whole as of a language not known.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class MaintenanceActionsPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, each line apart from the next, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector); const shown = part.cloneNode(true);
          for (const choice of shown.querySelectorAll("option")) choice.textContent = ` ${choice.textContent} `;
          return [shown.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Refusal = "the service is read-only now";

    private const string Finding = "pack 0a1b is missing from the index";

    private const string Synced = "docs → vault: in step";

    private const string Damage = "vault: 2 objects damaged";

    private const string DryRun = "docs: 1 snapshot would be tombstoned";

    private const string Applied = "docs: 1 snapshot tombstoned";

    private const string Preview = "docs: snap-2 would be deleted from vault";

    private const string Deleted = "docs: snap-2 deleted";

    private const string Configuration = """{"version":1}""";

    private const string Restarting = "the service is restarting";

    private const string OpensNoSet =
        "That passphrase does not open any backup set here — it does not reproduce a sealing key the service publishes. Nothing was sent.";

    private const string ConsoleSays = "the console could not reach the service";

    private const string NotThisSet = "that passphrase opens another set";

    private static readonly string Unlisted = new('c', 32);

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, Finding, Synced, Damage, DryRun, Applied, Preview, Deleted, Restarting, OpensNoSet, ConsoleSays, NotThisSet,
        "\"version\": 1", "docs", "vault", "offsite", "usb", "snap-2", "snap-9", "digest", "apply", "delete", "restart",
        Unlisted[..12],
    ];

    /// <summary>How the fake service and the console process answer, changed as the test goes.</summary>
    private sealed class Service
    {
        public bool Refuses { get; set; }

        public bool Failures { get; set; }

        public bool Findings { get; set; }

        public bool Damaged { get; set; }

        public bool NothingToReport { get; set; }

        public bool Unexpected { get; set; }

        public string Deletion { get; set; } = "deleted";

        /// <summary>How the console process answers a ceremony itself, or null to let it answer.</summary>
        public string? Console { get; set; }

        public ManualResetEventSlim Asked { get; } = new(initialState: true);
    }

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set() with { Destinations = ["vault", "offsite"] }]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now, "snap-2")]),
        DeleteSnapshotsCommand { Apply: false } preview => Previewed(service, preview),
        _ when service.Refuses && command is VerifyCommand or CheckCommand or VerifyDestinationCommand or SyncCommand
            or RetentionCommand or DeleteSnapshotsCommand or ExportConfigurationCommand or RestartServiceCommand
            => new ServiceError(ServiceErrorReason.Refused, Refusal),
        VerifyCommand verify => service.Failures
            ? new VerificationResult(1, 1, verify.Level, SealedRecords: 2)
            : new VerificationResult(3, 0, verify.Level),
        CheckCommand => new CheckResult(service.Findings ? [Finding] : []),
        VerifyDestinationCommand => new VerifyDestinationResult([Damage], service.Damaged ? 2 : 0),
        SyncCommand => new SyncResult([Synced], Said(Synced)),
        RetentionCommand { Apply: false } => new RetentionResult([DryRun], Said(DryRun)),
        RetentionCommand => new RetentionResult([Applied], Said(Applied)),
        DeleteSnapshotsCommand apply => new DeleteSnapshotsResult(apply.SetId, Applied: true,
            [.. apply.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, service.Deletion,
                service.Deletion == "deleted" ? [] : service.Deletion == "pending" ? ["usb", "offsite"] : []))],
            [Deleted], Said(Deleted)),
        ExportConfigurationCommand => new ConfigurationResult(Configuration),
        RestartServiceCommand => new AcknowledgedResult(),
        _ => new AcknowledgedResult(),
    };

    private static ServiceResult Previewed(Service service, DeleteSnapshotsCommand preview)
    {
        service.Asked.Wait(TimeSpan.FromSeconds(30));
        if (service.Unexpected) return new AcknowledgedResult();
        return service.Refuses
            ? new ServiceError(ServiceErrorReason.Refused, Refusal)
            : new DeleteSnapshotsResult(preview.SetId, Applied: false,
                [.. preview.SnapshotIds.Select(id => new SnapshotDeletionOutcome(id, "would-delete", ["vault"]))],
                service.NothingToReport ? [] : [Preview], service.NothingToReport ? [] : Said(Preview));
    }

    // Each line is said whole in the language the request was answered in, as
    // a service at 1.125 says a line that quotes nothing.
    private static IReadOnlyList<IReadOnlyList<SaidPart>> Said(params string[] lines) => [.. lines.Select(SaidPart.Whole)];

    /// <summary>The console process's answer to a ceremony, as the test has set it to give it, or its own.</summary>
    private static async Task CeremonyAsync(IRoute route, Service service)
    {
        switch (service.Console)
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
            case "mute":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "refused" }),
                });
                return;
            case "said":
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 503, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = "service_unreachable", ["message"] = ConsoleSays }),
                });
                return;
            default:
                await route.FulfillAsync(new RouteFulfillOptions
                {
                    Status = 200, ContentType = "application/json",
                    Body = JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "wrong", ["detail"] = NotThisSet }),
                });
                return;
        }
    }

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness, Service service)
    {
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/retention-apply", route => CeremonyAsync(route, service));
        await page.RouteAsync("**/api/delete-snapshots", route => CeremonyAsync(route, service));
        await page.GotoAsync($"{harness.TokenedUrl}#maintenance");
        await Expect(page.Locator("#view-maintenance [data-action=\"restart-service\"]")).ToBeVisibleAsync();
        return page;
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>Asks for a control the page does not draw just now, as a stale listing would, or one a dialog keeps disarmed.</summary>
    private static async Task AskAsync(IPage page, string action, params string[] attributes)
    {
        await page.EvaluateAsync(
            "([action, ...attributes]) => { const ask = document.createElement('button'); ask.dataset.action = action;"
            + " for (let at = 0; at < attributes.length; at += 2) ask.setAttribute(`data-${attributes[at]}`, attributes[at + 1]);"
            + " document.body.append(ask); ask.click(); ask.remove(); }",
            new[] { action }.Concat(attributes).ToArray());
    }

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read; a toast not said from the words is marked as of a language not known, and its Dismiss is the page's.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, bool pseudo, params bool[] fromTheWords)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(fromTheWords.Length);
        var said = new List<string>();
        var words = pseudo ? "qps-ploc" : "en";
        for (var at = 0; at < fromTheWords.Length; at++)
        {
            var toast = shown.Nth(at);
            if (fromTheWords[at])
            {
                Assert.AreEqual(words, await PageLanguage.OfAsync(toast), ignoreCase: true, CultureInfo.InvariantCulture);
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
                if (pseudo) WholeWord(await toast.Locator(".toast-text").TextContentAsync() ?? "");
            }
            else
            {
                Assert.AreEqual("", await toast.Locator(".toast-text").GetAttributeAsync("lang"),
                    "a toast wholly the console process's words, beside a service that does not answer in the words, is of a language not known");
                Assert.AreEqual(words, await PageLanguage.OfAsync(toast.Locator(".toast-dismiss")), ignoreCase: true, CultureInfo.InvariantCulture);
                await Expect(toast.Locator("[lang]")).ToHaveCountAsync(1);
            }
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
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

    private static async Task ApplyAsync(IPage page, string passphrase)
    {
        await page.FillAsync("#retention-passphrase", passphrase);
        await page.FillAsync("#confirm-word", "apply");
        await page.ClickAsync("#retention-apply-go");
    }

    private static async Task DeleteAsync(IPage page, string passphrase)
    {
        await page.FillAsync("#delete-passphrase", passphrase);
        await page.FillAsync("#confirm-word", "delete");
        await page.ClickAsync("#delete-snapshot-go");
    }

    private static async Task OpenDeletionAsync(IPage page)
    {
        await page.ClickAsync("#view-snapshots [data-action=\"delete-snapshot\"][data-snapshot=\"snap-2\"]");
        await Expect(page.Locator("#delete-passphrase")).ToBeVisibleAsync();
    }

    /// <summary>Walks every action and dialog, reading each part at <paramref name="read"/>, and returns the toasts raised on the way, in order.</summary>
    private static async Task<List<string>> WalkAsync(IPage page, Service service, bool pseudo,
        Func<string, string, Task> read)
    {
        var said = new List<string>();
        async Task RefusedAsync(string action)
        {
            service.Refuses = true;
            await page.ClickAsync($"#view-maintenance [data-action=\"{action}\"]");
            said.AddRange(await ToastsAsync(page, pseudo, true));
            service.Refuses = false;
        }

        await RefusedAsync("verify");
        await page.ClickAsync("[data-action=\"verify\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Failures = true;
        await page.ClickAsync("[data-action=\"verify\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Failures = false;

        await RefusedAsync("check");
        await page.ClickAsync("[data-action=\"check\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Findings = true;
        await page.ClickAsync("[data-action=\"check\"]");
        await read("findings", "#report");
        await CloseAsync(page);
        service.Findings = false;

        await RefusedAsync("verify-destination");
        await page.ClickAsync("[data-action=\"verify-destination\"]");
        await read("destination, clean", "#report");
        await CloseAsync(page);
        service.Damaged = true;
        await page.ClickAsync("[data-action=\"verify-destination\"]");
        await read("destination, damaged", "#report");
        await CloseAsync(page);
        service.Damaged = false;

        await RefusedAsync("sync-explicit");
        await page.ClickAsync("[data-action=\"sync-explicit\"]");
        await read("sync", "#report");
        await CloseAsync(page);
        service.Refuses = true;
        await AskAsync(page, "sync", "set", "docs");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Refuses = false;
        await AskAsync(page, "sync", "set", "docs");
        await read("sync, a set's", "#report");
        await CloseAsync(page);

        await RefusedAsync("retention-dry");
        await page.ClickAsync("[data-action=\"retention-dry\"]");
        await read("dry run", "#report");
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"retention-apply\"]");
        await read("apply", "#retention-confirm");
        await AskAsync(page, "retention-apply-go");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await ApplyAsync(page, "not the passphrase of anything here");
        await Expect(page.Locator("#retention-said li")).ToHaveCountAsync(1);
        await read("apply, wrong", "#retention-confirm");
        service.Refuses = true;
        await ApplyAsync(page, Wire.Passphrase);
        await Expect(page.Locator("#retention-said")).ToContainTextAsync(Refusal);
        await read("apply, refused", "#retention-confirm");
        service.Refuses = false;
        service.Console = "mute";
        await ApplyAsync(page, Wire.Passphrase);
        await Expect(page.Locator("#retention-said")).Not.ToContainTextAsync(Refusal);
        await read("apply, refused, unsaid", "#retention-confirm");
        foreach (var answer in new[] { "dropped", "silent", "said" })
        {
            service.Console = answer;
            await ApplyAsync(page, Wire.Passphrase);
            said.AddRange(await ToastsAsync(page, pseudo, answer != "said"));
        }
        service.Console = null;
        await ApplyAsync(page, Wire.Passphrase);
        await read("applied", "#report");
        await CloseAsync(page);

        await page.ClickAsync("[data-action=\"show-config\"]");
        await read("configuration", "#report");
        await CloseAsync(page);
        await RefusedAsync("show-config");

        await page.ClickAsync("a[data-view=\"snapshots\"]");
        await Expect(page.Locator("#view-snapshots [data-action=\"delete-snapshot\"]")).ToHaveCountAsync(1);
        service.Asked.Reset();
        await page.ClickAsync("#view-snapshots [data-action=\"delete-snapshot\"]");
        await read("delete, asking", "#snapshot-delete");
        service.Refuses = true;
        service.Asked.Set();
        await Expect(page.Locator("#snapshot-delete .warnings")).ToBeVisibleAsync();
        await read("delete, refused", "#snapshot-delete");
        await CloseAsync(page);
        service.Refuses = false;
        service.Unexpected = true;
        await page.ClickAsync("#view-snapshots [data-action=\"delete-snapshot\"]");
        await Expect(page.Locator("#snapshot-delete .warnings")).ToBeVisibleAsync();
        await read("delete, unexpected", "#snapshot-delete");
        await CloseAsync(page);
        service.Unexpected = false;
        service.NothingToReport = true;
        await OpenDeletionAsync(page);
        await read("delete, nothing to report", "#snapshot-delete");
        await CloseAsync(page);
        service.NothingToReport = false;
        await OpenDeletionAsync(page);
        await read("delete", "#snapshot-delete");
        await AskAsync(page, "delete-snapshot-go", "snapshot", "snap-2", "set", Wire.SetId);
        said.AddRange(await ToastsAsync(page, pseudo, true));
        await DeleteAsync(page, "not the passphrase of anything here");
        await Expect(page.Locator("#delete-said li")).ToHaveCountAsync(1);
        await read("delete, wrong", "#snapshot-delete");
        service.Console = "mute";
        await DeleteAsync(page, Wire.Passphrase);
        await Expect(page.Locator("#delete-said")).Not.ToContainTextAsync(OpensNoSet);
        await read("delete, refused, unsaid", "#snapshot-delete");
        foreach (var answer in new[] { "dropped", "silent", "said" })
        {
            service.Console = answer;
            await DeleteAsync(page, Wire.Passphrase);
            said.AddRange(await ToastsAsync(page, pseudo, answer != "said"));
        }
        service.Console = null;
        await DeleteAsync(page, Wire.Passphrase);
        await read("deleted", "#report");
        await CloseAsync(page);
        service.Deletion = "pending";
        await OpenDeletionAsync(page);
        await DeleteAsync(page, Wire.Passphrase);
        await read("pending", "#report");
        await CloseAsync(page);
        service.Deletion = "requested";
        await OpenDeletionAsync(page);
        await DeleteAsync(page, Wire.Passphrase);
        await read("pending on none", "#report");
        await CloseAsync(page);
        service.Deletion = "deleted";
        await AskAsync(page, "delete-snapshot", "snapshot", "snap-9", "set", Unlisted);
        await Expect(page.Locator("#delete-passphrase")).ToBeVisibleAsync();
        await read("delete, not listed", "#snapshot-delete");
        service.Console = "wrong";
        await DeleteAsync(page, Wire.Passphrase);
        await Expect(page.Locator("#delete-said li")).ToHaveCountAsync(1);
        await read("delete, not listed, wrong", "#snapshot-delete");
        service.Console = null;
        await CloseAsync(page);

        await page.ClickAsync("a[data-view=\"maintenance\"]");
        await page.ClickAsync("[data-action=\"restart-service\"]");
        await read("restart", "#restart-confirm");
        await page.FillAsync("#confirm-word", "restart");
        service.Refuses = true;
        await page.ClickAsync("[data-action=\"restart-service-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        service.Refuses = false;
        await page.ClickAsync("[data-action=\"restart-service-go\"]");
        said.AddRange(await ToastsAsync(page, pseudo, true));
        return said;
    }

    [TestMethod]
    public async Task TheMaintenanceActions_AndTheirConfirmations_AreSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness, service);
        var captured = await page.EvaluateAsync<string>(
            """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""", (double)now);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            await Expect(page.Locator(selector)).ToBeVisibleAsync();
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator(selector)), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            if (part.EndsWith("wrong", StringComparison.Ordinal) || part.EndsWith("unsaid", StringComparison.Ordinal))
            {
                WholeWord(await page.Locator($"{selector} [id$=\"-said\"] li").TextContentAsync() ?? "");
            }
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        said.AddRange((await WalkAsync(page, service, pseudo: true, ReadAsync)).Select(line => ("toast", line)));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-maintenance-actions-nowhere"),
            [.. Supplied.Append(captured).OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheMaintenanceActions_AndTheirConfirmations_ForABrowserNamingNoLanguage_AreSaidInEnglish_AndCarryNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness, service);
        var captured = await page.EvaluateAsync<string>(
            """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""", (double)now);
        const string Authority =
            "The service can add to your backups but cannot delete from them on its own. The passphrase gives it that authority for {0}. "
            + "It is used in this console and is never sent to the service.";

        async Task ReadAsync(string part, string selector)
        {
            var region = page.Locator(selector);
            await Expect(region).ToBeVisibleAsync();
            Assert.IsNull(await region.GetAttributeAsync("lang"), part);
            await Expect(region.Locator("[lang]")).ToHaveCountAsync(0);
            switch (part)
            {
                case "findings":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Health check findings");
                    await Expect(region.Locator(".dlg-sub")).ToHaveCountAsync(0);
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Finding);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Close");
                    break;
                case "destination, clean":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Destination verification — clean");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Damage);
                    break;
                case "destination, damaged":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Destination verification — 2 damaged");
                    break;
                case "sync":
                case "sync, a set's":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Sync");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("One line per (set, destination) pair, from the refreshed ledger.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Synced);
                    break;
                case "dry run":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Retention — dry run");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("Nothing was deleted. Apply is a separate, confirmed act.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(DryRun);
                    break;
                case "apply":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Apply retention");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                    [
                        "This tombstones every snapshot the policy condemns and deletes what an earlier pass condemned and the grace "
                        + "period has released. The dry-run report is shown after the pass. Destinations converge under their own policies.",
                        string.Format(CultureInfo.InvariantCulture, Authority, "this one pass"),
                    ]);
                    await Expect(region.Locator("label[for=\"retention-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type apply to confirm");
                    await Expect(region.Locator("label[for=\"confirm-word\"] b")).ToHaveTextAsync("apply");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Apply retention"]);
                    break;
                case "apply, wrong":
                    await Expect(region.Locator("#retention-said li")).ToHaveTextAsync(
                        $"{OpensNoSet} Enter the passphrase the backup sets here were set up with.");
                    break;
                case "apply, refused":
                    await Expect(region.Locator("#retention-said li")).ToHaveTextAsync(Refusal);
                    break;
                case "apply, refused, unsaid":
                    await Expect(region.Locator("#retention-said li")).ToHaveTextAsync("Retention refused.");
                    break;
                case "applied":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Retention — applied");
                    await Expect(region.Locator(".dlg-sub")).ToHaveCountAsync(0);
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Applied);
                    break;
                case "configuration":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Configuration");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Exported without secrets — though with destinations in it, it names who stores your backups and where.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(new Regex("""^\{\s+"version": 1\s+\}$"""));
                    break;
                case "delete, asking":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Delete snapshot");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        $"Asking the service what deleting the snapshot {captured} of docs would do…");
                    await Expect(region.Locator(".dlg-sub b")).ToHaveTextAsync("docs");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Cancel");
                    break;
                case "delete, refused":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Delete snapshot");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync($"The snapshot {captured} of docs cannot be deleted.");
                    await Expect(region.Locator(".dlg-sub b")).ToHaveTextAsync("docs");
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync(Refusal);
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync("Close");
                    break;
                case "delete, unexpected":
                    await Expect(region.Locator(".warnings li")).ToHaveTextAsync("the service answered unexpectedly");
                    break;
                case "delete":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Delete snapshot");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                    [
                        $"This deletes the snapshot {captured} of docs from this machine and from every copy that holds it, and cannot be "
                        + "undone. Files another snapshot also holds stay. A copy that cannot be reached holds the deletion until it can, "
                        + "and deleting the snapshot again then finishes it.",
                        string.Format(CultureInfo.InvariantCulture, Authority, "this deletion"),
                    ]);
                    await Expect(region.Locator(".dlg-sub b").First).ToHaveTextAsync("docs");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Preview);
                    await Expect(region.Locator("label[for=\"delete-passphrase\"]")).ToHaveTextAsync("Passphrase");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type delete to confirm");
                    await Expect(region.Locator("label[for=\"confirm-word\"] b")).ToHaveTextAsync("delete");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Delete snapshot"]);
                    break;
                case "delete, nothing to report":
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync("(nothing to report)");
                    break;
                case "delete, wrong":
                    await Expect(region.Locator("#delete-said li")).ToHaveTextAsync(
                        $"{OpensNoSet} Enter the passphrase the set docs was set up with.");
                    break;
                case "delete, refused, unsaid":
                    await Expect(region.Locator("#delete-said li")).ToHaveTextAsync("The deletion was refused.");
                    break;
                case "deleted":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Snapshot deleted");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("Gone from this machine and from every copy.");
                    await Expect(region.Locator("pre.report")).ToHaveTextAsync(Deleted);
                    break;
                case "pending":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Deletion pending");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "Requested, and waiting on usb, offsite: the snapshot stays on this machine until each has let it go. "
                        + "Delete it again once they can be reached to finish.");
                    break;
                case "pending on none":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Deletion pending");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync("Requested. Delete it again to finish.");
                    break;
                case "delete, not listed":
                    await Expect(region.Locator(".dlg-sub").First).ToHaveTextAsync(
                        $"This deletes the snapshot {Unlisted[..12]}… from this machine and from every copy that holds it, and cannot be "
                        + "undone. Files another snapshot also holds stay. A copy that cannot be reached holds the deletion until it can, "
                        + "and deleting the snapshot again then finishes it.");
                    await Expect(region.Locator(".dlg-sub b").First).ToHaveTextAsync($"{Unlisted[..12]}…");
                    break;
                case "delete, not listed, wrong":
                    await Expect(region.Locator("#delete-said li")).ToHaveTextAsync(
                        $"{NotThisSet} Enter the passphrase this snapshot's set was set up with.");
                    break;
                case "restart":
                    await Expect(region.Locator("h3")).ToHaveTextAsync("Restart the service");
                    await Expect(region.Locator(".dlg-sub")).ToHaveTextAsync(
                        "The service tears itself down and starts again in the same process (ADR-0049). Running backups are "
                        + "interrupted — they are resume-safe and retry on the next pass — and everyone is signed out, this browser "
                        + "included. The page reconnects on its own once the service is back.");
                    await Expect(region.Locator("label[for=\"confirm-word\"]")).ToHaveTextAsync("Type restart to confirm");
                    await Expect(region.Locator("label[for=\"confirm-word\"] b")).ToHaveTextAsync("restart");
                    await Expect(region.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Restart service"]);
                    break;
            }
        }

        CollectionAssert.AreEqual(
            new[]
            {
                $"Verify refused: {Refusal}Dismiss",
                "Verified 3 blobs at digest — 0 failures.Dismiss",
                "Verified 1 blob at digest — 1 failure. 2 sealed records need a restore grant for content checks.Dismiss",
                $"Check refused: {Refusal}Dismiss",
                "Check: OK — no findings.Dismiss",
                $"Destination verification refused: {Refusal}Dismiss",
                $"Sync refused: {Refusal}Dismiss",
                $"Sync refused: {Refusal}Dismiss",
                $"Retention refused: {Refusal}Dismiss",
                "Enter the passphrase.Dismiss",
                "The console process stopped answering.Dismiss",
                "Retention refused.Dismiss",
                $"{ConsoleSays}Dismiss",
                $"Export refused: {Refusal}Dismiss",
                "Enter the passphrase.Dismiss",
                "The console process stopped answering.Dismiss",
                "The deletion was refused.Dismiss",
                $"{ConsoleSays}Dismiss",
                $"Restart refused: {Refusal}Dismiss",
                "Restart commanded — the service is recycling; sign in again when it returns.Dismiss",
            },
            await WalkAsync(page, service, pseudo: false, ReadAsync));
    }

    [TestMethod]
    public async Task AReportsLineQuotingWhatALedgerKept_MarksTheQuoteWithItsLanguage_AndAnOlderServicesLinesWholeAsOfALanguageNotKnown()
    {
        const string Kept = "⟦Ţĥé ðîšķ ŵàš ƒûļļ.⟧";
        const string Quoting = "docs: destination 'vault' did not converge: ";
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var service = new Service();
        var answers = Answers(now, service);
        var older = false;
        var pending = false;
        string[] lines = [Quoting + Kept, Applied];
        IReadOnlyList<IReadOnlyList<SaidPart>> parts = [[new(Quoting, "en"), new(Kept, "qps-ploc")], [new(Applied, "en")]];
        harness.Clients.Client.Respond = command => command switch
        {
            SyncCommand => new SyncResult(lines, older ? null : parts),
            RetentionCommand => new RetentionResult(lines, older ? null : parts),
            DeleteSnapshotsCommand delete => new DeleteSnapshotsResult(
                delete.SetId, delete.Apply,
                [.. delete.SnapshotIds.Select(id => !delete.Apply ? new SnapshotDeletionOutcome(id, "would-delete", [])
                    : pending ? new SnapshotDeletionOutcome(id, "pending", ["vault"])
                    : new SnapshotDeletionOutcome(id, "deleted", []))],
                lines, older ? null : parts),
            _ => answers(command),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness, service);

        async Task ReadAsync(string part, string selector)
        {
            var report = page.Locator($"{selector} pre.report");
            await Expect(report).ToHaveTextAsync(string.Join("\n", lines));
            var marked = report.Locator("[lang]");
            if (older)
            {
                // Each line whole, as of a language not known.
                await Expect(marked).ToHaveTextAsync(lines);
                foreach (var line in await marked.AllAsync())
                {
                    Assert.AreEqual(string.Empty, await line.GetAttributeAsync("lang"), part);
                }
            }
            else
            {
                // The quote alone, with the language it was kept in.
                await Expect(marked).ToHaveTextAsync(Kept);
                await Expect(marked).ToHaveAttributeAsync("lang", "qps-ploc");
            }
        }

        foreach (var from in new[] { "1.125", "older" })
        {
            older = from == "older";
            await page.ClickAsync("a[data-view=\"maintenance\"]");
            await page.ClickAsync("[data-action=\"sync-explicit\"]");
            await ReadAsync($"sync, {from}", "#report");
            await CloseAsync(page);
            await AskAsync(page, "sync", "set", "docs");
            await ReadAsync($"sync, a set's, {from}", "#report");
            await CloseAsync(page);
            await page.ClickAsync("[data-action=\"retention-dry\"]");
            await ReadAsync($"dry run, {from}", "#report");
            await CloseAsync(page);
            await page.ClickAsync("[data-action=\"retention-apply\"]");
            await ApplyAsync(page, Wire.Passphrase);
            await ReadAsync($"applied, {from}", "#report");
            await CloseAsync(page);

            await page.ClickAsync("a[data-view=\"snapshots\"]");
            await OpenDeletionAsync(page);
            await ReadAsync($"delete, {from}", "#snapshot-delete");
            await DeleteAsync(page, Wire.Passphrase);
            await ReadAsync($"deleted, {from}", "#report");
            await CloseAsync(page);
            pending = true;
            await OpenDeletionAsync(page);
            await DeleteAsync(page, Wire.Passphrase);
            await ReadAsync($"pending, {from}", "#report");
            await CloseAsync(page);
            pending = false;
        }
    }
}
