using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A set's save read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 12): a browser asking for <c>qps-ploc</c> confirms an edit to a
/// set's folders and rules while the comparison runs, once it has run with
/// files the rules stop capturing, and once it could not run; applies it and
/// reads what the service did, as it reads a save that needed no confirm and
/// one the service said nothing of; asks what changed under a set, once while
/// the comparison is refused; and meets each thing the set editor tells
/// it in passing: a name missing or taken, no folder, no destination, an
/// override, a retention or a priority that is not a whole number, a set with
/// no name or no folder confirmed, a step not answered or not yet resolved, a
/// set created or saved, a save refused, a comparison refused, a draft the
/// service would not judge and a folder that will not list, a toast said
/// twice and its Dismiss. No word is cut
/// short and none is English the page wrote. What the service says is its
/// own; a set's and a destination's name, a path and a rule are as they
/// came. The confirm step, a saved set's report and What changed are marked
/// with the words' language, and so is each toast the editor raises, while
/// the page is declared English (ADR-0036 Amendment 57); a toast and a report
/// not yet moved say their Dismiss, their count and their Close in the words,
/// each marked where it is drawn. A browser naming no language reads the same
/// parts in English, a count of one in the singular, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SetSavePseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector);
          return [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    private const string Refusal = "the set is locked by another edit";

    private const string NoCompare = "the source drive is not mounted";

    private const string NoListing = "permission denied";

    private const string NoJudge = "the draft cannot be judged now";

    private const string Saved = "Set 'docs' saved; a rescan is queued.";

    private const string NoRemoval = "the set has a job in flight";

    private const string Unnamed = "cccccccccccccccccccccccccccccccc";

    private const string Photos = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>The names and words the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Refusal, NoCompare, NoListing, NoJudge, Saved, "docs", "photos", "new", "vault", "/home/docs", "/home/work", "/home/docs/a.txt",
        "**/tmp", "*.iso", "**/*.doc", "x",
    ];

    /// <summary>What the fake service is set to answer, changed as the test goes; its held comparison is let go at the end.</summary>
    private sealed class Service : IDisposable
    {
        public bool PreviewFails { get; set; }

        public bool PreviewAnswersOddly { get; set; }

        public bool UpsertRefused { get; set; }

        public bool UpsertPlain { get; set; }

        public bool UpsertSaysNothing { get; set; }

        public bool WizardDefect { get; set; }

        public bool RemovalRefused { get; set; }

        public ManualResetEventSlim Held { get; } = new(true);

        private int draftRefusals;

        public void RefuseTheNextDraft() => Interlocked.Exchange(ref draftRefusals, 1);

        public bool DraftRefused() => Interlocked.Exchange(ref draftRefusals, 0) == 1;

        public void Dispose() => Held.Dispose();
    }

    private static BackupSetDescriptor[] Sets() =>
    [
        Wire.Set("docs") with
        {
            Root = "/home/docs", Roots = [new BackupRootDescriptor("/home/docs", "docs")], ExcludeRules = ["**/tmp"],
            Destinations = ["vault"],
            DestinationRetention = new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepDaily: 3) },
        },
        Wire.Set("photos", Photos) with { Root = "", Destinations = ["vault"] },
        Wire.Set("", Unnamed) with { Root = "/home/docs" },
    ];

    private static ChangeBucketDescriptor None => new(0, []);

    /// <summary>Asks for a set's removal, as its confirmation's button does once the set's name is typed.</summary>
    private const string Removal =
        """
        () => { const ask = document.createElement("button"); ask.dataset.action = "cfg-delete-set-go"; ask.dataset.name = "docs";
          document.body.append(ask); ask.click(); ask.remove(); }
        """;

    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, Service service) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        GetStatusCommand => new StatusResult(
            "vm", [new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [])],
            now, []),
        ListBackupSetsCommand => new BackupSetsResult(Sets()),
        ListDestinationsCommand => new DestinationsResult([new DestinationDescriptor("d1", "vault", "local-path", "/vault", null, null)]),
        BrowseFoldersCommand { Path: null } => new FolderListingResult(null, null, [new FolderDescriptor("home", "/home", false, false)], []),
        BrowseFoldersCommand { Path: "/home" } => new FolderListingResult("/home", null,
            [new FolderDescriptor("docs", "/home/docs", false, false), new FolderDescriptor("work", "/home/work", false, false),
             new FolderDescriptor("bad", "/home/bad", false, false)], []),
        BrowseFoldersCommand { Path: "/home/bad" } => new ServiceError(ServiceErrorReason.Refused, NoListing),
        BrowseFoldersCommand folders => new FolderListingResult(folders.Path, null, [], []),
        ValidateSetDraftCommand when service.DraftRefused() => new ServiceError(ServiceErrorReason.Refused, NoJudge),
        ValidateSetDraftCommand draft => new SetDraftValidationResult(
            service.WizardDefect && draft.SetId != Wire.SetId && draft.SetId != Photos && draft.SetId != Unnamed ? ["a defect"] : [], []),
        PreviewSetChangesCommand when service.PreviewFails => new ServiceError(ServiceErrorReason.Refused, NoCompare),
        PreviewSetChangesCommand when service.PreviewAnswersOddly => new AcknowledgedResult(),
        PreviewSetChangesCommand when service.Held.Wait(TimeSpan.FromSeconds(30)) => new SetChangePreviewResult(
            "docs", "snap-1", now, 10, New: new ChangeBucketDescriptor(1, ["/home/docs/a.txt"]), None, None, None, None,
            NoLongerIncluded: new ChangeBucketDescriptor(2, []), Failures: 0, SampleLimit: 20, NamesWithheld: true),
        UpsertBackupSetCommand when service.UpsertRefused => new ServiceError(ServiceErrorReason.Refused, Refusal),
        UpsertBackupSetCommand when service.UpsertPlain => new AcknowledgedResult(),
        UpsertBackupSetCommand when service.UpsertSaysNothing => new ConfigurationChangeResult([]),
        UpsertBackupSetCommand => new ConfigurationChangeResult([Saved]),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now)], []),
        DeleteBackupSetCommand when service.RemovalRefused => new ServiceError(ServiceErrorReason.Refused, NoRemoval),
        DeleteBackupSetCommand => new ConfigurationChangeResult(["docs: removed from the configuration"]),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-set\"]")).ToHaveCountAsync(3);
        return page;
    }

    private static async Task SectionAsync(IPage page, string set, string section)
    {
        if (!await page.Locator("#set-summary").IsVisibleAsync())
        {
            await page.ClickAsync($"#view-config [data-action=\"cfg-edit-set\"][data-name=\"{set}\"]");
        }
        await page.ClickAsync($"[data-action=\"sec-{section}\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
    }

    private static async Task CloseAsync(IPage page)
    {
        if (await page.Locator("#dialog[open]").CountAsync() == 0) return;
        if (await page.Locator("#set-editor:visible [data-action=\"sec-cancel\"]").CountAsync() > 0) await page.ClickAsync("[data-action=\"sec-cancel\"]");
        if (await page.Locator("[data-action=\"set-cancel-all\"]:visible").CountAsync() > 0) await page.ClickAsync("[data-action=\"set-cancel-all\"]:visible");
        else if (await page.Locator("#dialog [data-action=\"close-dialog\"]:visible").CountAsync() > 0) await page.ClickAsync("#dialog [data-action=\"close-dialog\"]:visible");
        await Expect(page.Locator("#dialog[open]")).ToHaveCountAsync(0);
    }

    /// <summary>An edit to the folders and the rules: a folder added and one removed, a filter and an exclusion added.</summary>
    private static async Task EditFoldersAndRulesAsync(IPage page)
    {
        await SectionAsync(page, "docs", "locations");
        await Expect(page.Locator("input[data-mark-path=\"/home/work\"]")).ToBeVisibleAsync();
        await page.CheckAsync("input[data-mark-path=\"/home/work\"]");
        await page.UncheckAsync("input[data-mark-path=\"/home/docs\"]");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await SectionAsync(page, "docs", "exclusions");
        await page.FillAsync("#rule-new", "*.iso");
        await page.ClickAsync("[data-action=\"rule-add-raw\"]");
        await page.SelectOptionAsync("#rule-list", "include");
        await page.FillAsync("#rule-new", "**/*.doc");
        await page.ClickAsync("[data-action=\"rule-add-raw\"]");
        await Expect(page.Locator("#rule-chips .chip")).ToHaveCountAsync(3);
        await page.ClickAsync("[data-action=\"sec-save\"]");
    }

    /// <summary>Each toast on show, its words and its Dismiss, each let go once read.</summary>
    private static async Task<List<string>> ToastsAsync(IPage page, int count, bool marked)
    {
        var shown = page.Locator("#toasts .toast");
        await Expect(shown).ToHaveCountAsync(count);
        var said = new List<string>();
        for (var at = 0; at < count; at++)
        {
            var toast = shown.Nth(at);
            if (marked) Assert.AreEqual("qps-ploc", await toast.GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
            else Assert.IsNull(await toast.GetAttributeAsync("lang"));
            await Expect(toast.Locator("[lang]")).ToHaveCountAsync(0);
            said.Add(await toast.TextContentAsync() ?? "");
        }
        while (await shown.CountAsync() > 0) await shown.First.Locator(".toast-dismiss").ClickAsync();
        return said;
    }

    /// <summary>The toasts the set editor raises, in the order they are raised, and the words of each.</summary>
    private static async Task<List<string>> TellAsync(IPage page, Service service, bool marked)
    {
        var said = new List<string>();

        await SectionAsync(page, "docs", "name");
        await page.FillAsync("#set-name", "");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await Expect(page.Locator("#toasts .toast-times")).ToBeVisibleAsync();
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.FillAsync("#set-name", "photos");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "locations");
        await Expect(page.Locator("input[data-mark-path=\"/home/docs\"]")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/home/bad\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        service.PreviewFails = true;
        await page.CheckAsync("input[data-mark-path=\"/home/work\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"preview-changes\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        service.PreviewFails = false;
        await page.UncheckAsync("input[data-mark-path=\"/home/work\"]");
        await page.UncheckAsync("input[data-mark-path=\"/home/docs\"]");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "destinations");
        await page.FillAsync("[data-ovr=\"vault:keepDaily\"]", "x");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.UncheckAsync("[data-dest-check=\"vault\"]");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "retention");
        await page.FillAsync("#ret-daily", "x");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "other");
        await page.FillAsync("#set-priority", "x");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "schedule");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        service.UpsertRefused = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        service.UpsertRefused = false;
        service.UpsertPlain = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await CloseAsync(page);

        foreach (var set in new[] { "", "photos" })
        {
            await SectionAsync(page, set, "schedule");
            await page.ClickAsync("[data-action=\"sec-save\"]");
            await page.ClickAsync("[data-action=\"set-confirm-all\"]");
            said.AddRange(await ToastsAsync(page, 1, marked));
            await CloseAsync(page);
        }

        await page.ClickAsync("[data-action=\"cfg-add-set\"]");
        await page.FillAsync("#set-name", "new");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/home\"]");
        service.WizardDefect = true;
        await Expect(page.Locator("#draft-defects li")).ToHaveCountAsync(1);
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        service.WizardDefect = false;
        await page.ClickAsync("input.mark[data-mark-path=\"/home\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/home\"]");
        await Expect(page.Locator("#draft-defects li")).ToHaveCountAsync(0);
        service.RefuseTheNextDraft();
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await page.ClickAsync("[data-action=\"wiz-goto\"][data-step=\"0\"]");
        await page.FillAsync("#set-name", "");
        await page.ClickAsync("[data-action=\"wiz-goto\"][data-step=\"2\"]");
        await page.ClickAsync("[data-action=\"wiz-create\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        await page.FillAsync("#set-name", "new");
        await page.ClickAsync("[data-action=\"wiz-goto\"][data-step=\"2\"]");
        await page.ClickAsync("[data-action=\"wiz-create\"]");
        said.AddRange(await ToastsAsync(page, 1, marked));
        service.UpsertPlain = false;
        await CloseAsync(page);
        return said;
    }

    [TestMethod]
    public async Task AToastAndAReportNotYetMoved_SayTheirOwnControlsInTheWords_EachMarkedWhereItIsDrawn()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var service = new Service { RemovalRefused = true };
        harness.Clients.Client.Respond = Answers(now, service);

        foreach (var pseudo in new[] { true, false })
        {
            await using var context = pseudo ? await BrowserSession.NewContextAsync("qps-ploc") : await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            service.RemovalRefused = true;
            await page.EvaluateAsync(Removal);
            await page.EvaluateAsync(Removal);
            var toast = page.Locator("#toasts .toast");
            await Expect(toast.Locator(".toast-times")).ToBeVisibleAsync();
            Assert.IsNull(await toast.GetAttributeAsync("lang"), "the toast's own words are not yet moved");
            await Expect(toast.Locator(".toast-text")).ToContainTextAsync($"The service refused to remove the set: {NoRemoval}");
            var dismiss = toast.Locator(".toast-dismiss");
            var times = toast.Locator(".toast-times");
            await toast.Locator(".toast-dismiss").ClickAsync();
            service.RemovalRefused = false;
            await page.EvaluateAsync(Removal);
            var close = page.Locator("#report [data-action=\"close-dialog\"]");
            await Expect(close).ToBeVisibleAsync();
            Assert.IsNull(await page.Locator("#report").GetAttributeAsync("lang"), "the report's own words are not yet moved");
            await Expect(page.Locator("#report h3")).ToHaveTextAsync("Backup set removed");
            if (pseudo)
            {
                Assert.AreEqual("qps-ploc", await close.GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
                var said = new List<(string Part, string Line)> { ("close", await close.TextContentAsync() ?? "") };
                Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
                Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(said, Path.Combine(Path.GetTempPath(), "fbp-report-close-nowhere"), []));
            }
            else
            {
                Assert.IsNull(await close.GetAttributeAsync("lang"));
                await Expect(close).ToHaveTextAsync("Close");
            }
            await close.ClickAsync();

            service.RemovalRefused = true;
            await page.EvaluateAsync(Removal);
            await page.EvaluateAsync(Removal);
            await Expect(times).ToBeVisibleAsync();
            if (pseudo)
            {
                foreach (var part in new[] { dismiss, times })
                {
                    Assert.AreEqual("qps-ploc", await part.GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
                }
                var said = new List<(string Part, string Line)> { ("dismiss", await dismiss.TextContentAsync() ?? ""), ("times", await times.TextContentAsync() ?? "") };
                Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
                Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(said, Path.Combine(Path.GetTempPath(), "fbp-toast-nowhere"), []));
            }
            else
            {
                Assert.IsNull(await dismiss.GetAttributeAsync("lang"));
                await Expect(dismiss).ToHaveTextAsync("Dismiss");
                await Expect(times).ToHaveTextAsync("(2 times)");
            }
        }
    }

    [TestMethod]
    public async Task ASetsSave_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness);
        var said = new List<(string Part, string Line)>();

        async Task ReadAsync(string part, string selector)
        {
            Assert.AreEqual("qps-ploc", await page.Locator(selector).GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(page.Locator($"{selector} [lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, selector)).Select(line => (part, line)));
        }

        await EditFoldersAndRulesAsync(page);
        service.Held.Reset();
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#set-confirm")).ToBeVisibleAsync();
        await ReadAsync("confirm, comparing", "#set-confirm");
        service.Held.Set();
        await Expect(page.Locator("#set-confirm pre.report")).ToHaveCountAsync(2);
        await ReadAsync("confirm, compared", "#set-confirm");
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        service.PreviewFails = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#set-confirm .warnings li")).ToHaveCountAsync(2);
        await ReadAsync("confirm, not compared", "#set-confirm");
        service.PreviewFails = false;
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        service.PreviewAnswersOddly = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#set-confirm .warnings li")).ToHaveCountAsync(2);
        await ReadAsync("confirm, answered oddly", "#set-confirm");
        service.PreviewAnswersOddly = false;
        await page.ClickAsync("[data-action=\"set-save-apply\"]");
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("saved, confirmed", "#report");
        await CloseAsync(page);

        await SectionAsync(page, "docs", "schedule");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("saved", "#report");
        await CloseAsync(page);
        service.UpsertSaysNothing = true;
        await SectionAsync(page, "docs", "schedule");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#report")).ToBeVisibleAsync();
        await ReadAsync("saved, nothing said", "#report");
        await CloseAsync(page);
        service.UpsertSaysNothing = false;

        said.AddRange((await TellAsync(page, service, marked: true)).Select(line => ("toast", line)));

        await page.GotoAsync(harness.TokenedUrl);
        service.PreviewFails = true;
        await page.ClickAsync("details.set[data-set=\"docs\"] [data-action=\"what-changed\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        said.AddRange((await ToastsAsync(page, 1, marked: true)).Select(line => ("what changed, refused", line)));
        service.PreviewFails = false;
        await page.ClickAsync("details.set[data-set=\"docs\"] [data-action=\"what-changed\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#report pre.report")).ToContainTextAsync("/home/docs/a.txt");
        await ReadAsync("what changed", "#report");

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-set-save-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("en", await page.EvaluateAsync<string>("document.documentElement.lang"));
    }

    [TestMethod]
    public async Task ASetsSave_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var service = new Service();
        harness.Clients.Client.Respond = Answers(now, service);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);
        var confirm = page.Locator("#set-confirm");

        await EditFoldersAndRulesAsync(page);
        service.Held.Reset();
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        Assert.IsNull(await confirm.GetAttributeAsync("lang"));
        await Expect(confirm.Locator("h3")).ToHaveTextAsync("Confirm changes to 'docs'");
        await Expect(confirm.Locator(".dlg-sub")).ToHaveTextAsync(
            "Step two of two — nothing is saved yet. This is what the edit means, compared with the last backup.");
        Assert.AreEqual(
            "folder added: '/home/work'\nfolder removed: '/home/docs'\ninclude rules: from 0 to 1\nexclude rules: from 1 to 2",
            await confirm.Locator("pre.report").First.TextContentAsync());
        await Expect(confirm.Locator(".warnings li")).ToHaveTextAsync([
            "The folders changed: version history does not follow files across folders, and everything under a newly added folder is "
            + "captured as new. Growing past one folder (or back to one) also moves paths in the snapshot — the service re-anchors the "
            + "saved rules to match.",
        ]);
        await Expect(confirm.Locator("p.subtle")).ToHaveTextAsync(
            "Comparing with the last backup in the background — there is no need to wait. Applying runs the same comparison as a service "
            + "job, and its findings land under Notices.");
        await Expect(confirm.Locator(".dlg-actions button")).ToHaveTextAsync(["Back to editing", "Apply these changes"]);
        service.Held.Set();
        await Expect(confirm.Locator(".warnings li").Nth(1)).ToHaveTextAsync(
            "2 files the last backup holds will no longer be included — future backups skip them, and retention will eventually age "
            + "their old versions out.");
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        service.PreviewFails = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(confirm.Locator(".warnings li").Nth(1)).ToHaveTextAsync(
            $"The source could not be compared ({NoCompare}), so what it would change is unknown. Apply only if you expected that — "
            + "for example, a drive that is not mounted yet.");
        service.PreviewFails = false;
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        service.PreviewAnswersOddly = true;
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(confirm.Locator(".warnings li").Nth(1)).ToContainTextAsync("(the service answered unexpectedly)");
        service.PreviewAnswersOddly = false;
        await page.ClickAsync("[data-action=\"set-save-apply\"]");
        var report = page.Locator("#report");
        Assert.IsNull(await report.GetAttributeAsync("lang"));
        await Expect(report.Locator("h3")).ToHaveTextAsync("Backup set 'docs' saved");
        await Expect(report.Locator(".dlg-sub")).ToHaveTextAsync("A backup under the new settings has been queued; Jobs shows it.");
        await Expect(report.Locator("pre.report")).ToHaveTextAsync(Saved);
        await Expect(report.Locator("button")).ToHaveTextAsync("Close");
        await CloseAsync(page);

        await SectionAsync(page, "docs", "schedule");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(report.Locator(".dlg-sub")).ToHaveTextAsync("What the service did with the save is listed below.");
        await CloseAsync(page);
        service.UpsertSaysNothing = true;
        await SectionAsync(page, "docs", "schedule");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        await Expect(report.Locator("pre.report")).ToHaveTextAsync("(nothing to report)");
        Assert.IsNull(await report.Locator("pre.report").GetAttributeAsync("lang"));
        await CloseAsync(page);
        service.UpsertSaysNothing = false;

        CollectionAssert.AreEqual(
            new[]
            {
                "A set needs a name. (2 times)Dismiss",
                "A set named 'photos' already exists.Dismiss",
                $"Listing refused: {NoListing}Dismiss",
                $"The service refused: {NoCompare}Dismiss",
                $"The service could not compare: {NoCompare}Dismiss",
                "Tick at least one folder first.Dismiss",
                "The override for 'vault' has a non-numeric value.Dismiss",
                "Choose at least one destination.Dismiss",
                "Retention values are whole numbers of days, weeks, months or snapshots.Dismiss",
                "Priority is a whole number.Dismiss",
                $"The service refused the set: {Refusal}Dismiss",
                "Backup set 'docs' saved.Dismiss",
                "A set needs a name — Rename… to give it one.Dismiss",
                "A set needs at least one folder — Change… under 'What is backed up'.Dismiss",
                "Resolve what this step says first.Dismiss",
                $"The service refused: {NoJudge}Dismiss",
                "Step 1, Name, still needs an answer.Dismiss",
                "Backup set 'new' created.Dismiss",
            },
            await TellAsync(page, service, marked: false));

        await page.GotoAsync(harness.TokenedUrl);
        await page.ClickAsync("details.set[data-set=\"docs\"] [data-action=\"what-changed\"]");
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(report.Locator("h3")).ToHaveTextAsync("What changed under 'docs'");
        await Expect(report.Locator(".dlg-sub")).ToHaveTextAsync("Compared with the last backup — a dry scan; nothing was captured.");
        Assert.IsNull(await report.GetAttributeAsync("lang"));
    }
}
