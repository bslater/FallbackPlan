using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The set editor read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 11): a browser asking for <c>qps-ploc</c> opens each part of an
/// existing set to change, and walks every step of the new-set wizard. It reads
/// a schedule every few hours, by hand and walked in full in a form of its own,
/// with the runs it would make, a defect and a warning; a folder tree with
/// folders and files, one excluded, one that will not list and one empty, the
/// selection said with a folder kept inside one unticked; the rules, a filter
/// and none; the destinations with an override and none chosen; the retention's
/// fields; the other settings with what a volume snapshot would give each of
/// five roots; and what a backup would capture, against the last backup and
/// against none. What the comparison says reads the same where an edit is
/// confirmed and where a set's changes are asked for. No word is cut short and
/// none is English the page wrote. What the service says is its own; a
/// folder's, a file's, a set's and a destination's name, a path, a rule, a
/// schedule, a file system and a destination's kind are as they came; a date is
/// the browser's own formatting. The editor, the confirm step and the report of
/// what changed are each read in the words' language, the language the page is
/// declared in (ADR-0237 Amendment 26), and nothing in them marks itself. The
/// restore wizard's toggle for a folder, the tree's own, takes the wizard's
/// language. A browser naming no language reads the same parts in English, a
/// count of one in the singular, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SetEditorPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector);
          return [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>A date as the browser formats it, which is the platform's to say.</summary>
    private const string WhenScript =
        """ms => new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" })""";

    private const string Defect = "the destination is unreachable";

    private const string Warning = "the drive is removable";

    private const string Live = "the snapshot helper is not running";

    private static readonly DateTimeOffset[] Runs =
        [new(2027, 1, 1, 2, 30, 0, TimeSpan.Zero), new(2027, 1, 2, 2, 30, 0, TimeSpan.Zero)];

    /// <summary>The names, spellings and words the editor prints as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        Defect, Warning, Live, "docs", "photos", "new", "vault", "offsite", "local-path", "s3",
        "home", "work", "music", "drafts", "old", "keep", "a.txt", "notes.md",
        "/home/docs", "/home/work", "/home/photos", "/home/work/old", "/home/docs/a.txt", "/home/docs/b.txt", "/home/docs/c.txt",
        "/home/docs/d.txt", "/home/docs/e.txt", "/mnt/x", "/net/y", "/mnt", "/work", "/z", "/",
        "btrfs", "zfs", "ext4", "nfs", "xfs-snap", "xfs",
        "**/*.doc", "**/tmp", "*.iso", "*.docx", "node_modules", "Projects/**", "Projects", "weekdays 09:00",
    ];

    private const string Photos = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly string[] Sections = ["schedule", "locations", "exclusions", "destinations", "retention", "other"];

    private static BackupSetDescriptor[] Sets() =>
    [
        Wire.Set("docs") with
        {
            Root = "/home/docs", Roots = [new BackupRootDescriptor("/home/docs", "docs"), new BackupRootDescriptor("/home/work", "work")],
            Schedule = "every 4h", FullWalk = "weekdays 09:00", IncludeRules = ["**/*.doc"], ExcludeRules = ["**/tmp", "work/old"],
            Destinations = ["vault"], Retention = new RetentionPolicyDescriptor(KeepDaily: 7),
            DestinationRetention = new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepDaily: 3) },
            CaptureThroughVolumeSnapshot = true,
        },
        Wire.Set("photos", Photos) with { Root = "/home/photos", Destinations = [] },
    ];

    private static FolderListingResult Listing(string? path) => path switch
    {
        null => new(null, null, [new FolderDescriptor("home", "/home", false, false)], []),
        "/home" => new("/home", null,
            [new FolderDescriptor("docs", "/home/docs", false, false), new FolderDescriptor("work", "/home/work", false, false),
             new FolderDescriptor("music", "/home/music", false, false)], []),
        "/home/docs" => new("/home/docs", "/home", [new FolderDescriptor("drafts", "/home/docs/drafts", false, false)],
            [new FileEntryDescriptor("a.txt", 1536, false), new FileEntryDescriptor("notes.md", 12, false)]),
        "/home/work" => new("/home/work", "/home", [new FolderDescriptor("old", "/home/work/old", false, false)], []),
        "/home/work/old" => new("/home/work/old", "/home/work", [new FolderDescriptor("keep", "/home/work/old/keep", false, false)], []),
        _ => new(path, null, [], []),
    };

    private static ChangeBucketDescriptor None => new(0, []);

    /// <summary>The service's answers; a new set's comparison waits while <paramref name="held"/> is unset, so what the editor says meanwhile can be read.</summary>
    private static Func<ServiceCommand, ServiceResult> Answers(ulong now, ManualResetEventSlim? held = null) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        GetStatusCommand => new StatusResult(
            "vm", [new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [])],
            now, []),
        ListBackupSetsCommand => new BackupSetsResult(Sets()),
        ListDestinationsCommand => new DestinationsResult(
            [new DestinationDescriptor("d1", "vault", "local-path", "/vault", null, null),
             new DestinationDescriptor("d2", "offsite", "s3", null, null, "https://s3.example.test", Bucket: "b")]),
        BrowseFoldersCommand { Path: "/home/music" } => new AcknowledgedResult(),
        BrowseFoldersCommand folders => Listing(folders.Path),
        // A new set's wizard holds a step while the service names a defect, so
        // only the sets already saved are given one.
        ValidateSetDraftCommand draft => new SetDraftValidationResult(
            draft.SetId == Wire.SetId || draft.SetId == Photos ? [Defect] : [], draft.Schedule is null ? [] : [.. Runs.Select(run => run.ToString("O", CultureInfo.InvariantCulture))], [Warning],
            [
                new RootVolumeDescriptor("/home/docs", "/", "btrfs", "btrfs", true, null),
                new RootVolumeDescriptor("/home/work", "/work", "zfs", "zfs", false, Live),
                new RootVolumeDescriptor("/mnt/x", "/mnt", "ext4", null, null, null),
                new RootVolumeDescriptor("/net/y", null, "nfs", null, null, null),
                new RootVolumeDescriptor("/z", "/z", "xfs", "xfs-snap", null, null),
            ]),
        PreviewSetChangesCommand { SetName: "new" } when held is null || held.Wait(TimeSpan.FromSeconds(30)) => new SetChangePreviewResult(
            "new", null, null, 0, None, None, None, None, None, None, Failures: 0, SampleLimit: 20),
        PreviewSetChangesCommand => new SetChangePreviewResult(
            "docs", "snap-1", now, 10,
            New: new ChangeBucketDescriptor(2, ["/home/docs/a.txt", "/home/docs/b.txt"]),
            Updated: new ChangeBucketDescriptor(3, ["/home/docs/c.txt"]),
            MetadataOnly: new ChangeBucketDescriptor(1, ["/home/docs/d.txt"]),
            Moved: new ChangeBucketDescriptor(1, ["/home/docs/e.txt"]),
            Deleted: new ChangeBucketDescriptor(4, []),
            NoLongerIncluded: new ChangeBucketDescriptor(2, []),
            Failures: 1, SampleLimit: 20, NamesWithheld: true),
        OpenRestoreSourceCommand => new RestoreSourceOpenedResult("src-1", "docs", "staging", [Wire.Snapshot(now)], []),
        ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
        ListDirectoryCommand => new DirectoryResult(
            "", [new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "same"), new DirectoryEntryDescriptor("pictures", "directory", 0)]),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-set\"]")).ToHaveCountAsync(2);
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

    /// <summary>Waits for what a part draws once the service has answered: the tree, the defects and warnings, the runs, the volumes.</summary>
    private static async Task SettledAsync(IPage page, string section, int said = 2)
    {
        var editor = page.Locator("#set-editor");
        if (await editor.Locator("#draft-defects").CountAsync() > 0)
        {
            await Expect(editor.Locator("#draft-defects li")).ToHaveCountAsync(said);
        }
        if (section == "schedule") await Expect(editor.Locator("#sched-preview")).Not.ToBeEmptyAsync();
        if (section == "other") await Expect(editor.Locator("[data-root-volume]")).ToHaveCountAsync(5);
        if (section is "locations" or "sources") await Expect(editor.Locator("#sel-tree .tree-row").First).ToBeVisibleAsync();
    }

    /// <summary>The locations part opened as far as it goes: a folder that will not list, one empty, and one unticked.</summary>
    private static async Task OpenTheTreeAsync(IPage page)
    {
        var editor = page.Locator("#set-editor");
        await Expect(editor.Locator("input[data-mark-path=\"/home/work/old\"]")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/home/music\"]");
        await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/home/docs/drafts\"]");
        await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/home/work/old\"]");
        await Expect(editor.Locator("input[data-mark-path=\"/home/work/old/keep\"]")).ToBeVisibleAsync();
    }

    /// <summary>A folder kept inside one unticked, and what a backup would then capture.</summary>
    private static async Task KeepInsideAsync(IPage page)
    {
        var editor = page.Locator("#set-editor");
        await page.CheckAsync("input[data-mark-path=\"/home/work/old/keep\"]");
        await Expect(editor.Locator("#sel-summary li")).ToHaveCountAsync(1);
        await page.ClickAsync("[data-action=\"preview-changes\"]");
        await Expect(editor.Locator("#change-preview pre")).ToBeVisibleAsync();
    }

    private static async Task WizardStepAsync(IPage page, string step)
    {
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", step);
    }

    private static async Task AddRuleAsync(IPage page, string rule)
    {
        var chips = await page.Locator("#rule-chips .chip").CountAsync();
        await page.FillAsync("#rule-new", rule);
        await page.ClickAsync("[data-action=\"rule-add-raw\"]");
        await Expect(page.Locator("#rule-chips .chip")).ToHaveCountAsync(chips + 1);
    }

    /// <summary>The confirm step of an edit to the rules.</summary>
    private static async Task<ILocator> ConfirmAnEditAsync(IPage page)
    {
        await SectionAsync(page, "docs", "exclusions");
        await AddRuleAsync(page, "*.iso");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        var confirm = page.Locator("#set-confirm");
        await Expect(confirm.Locator("pre.report")).ToHaveCountAsync(2);
        return confirm;
    }

    /// <summary>The report of what changed under a set, asked for from its card.</summary>
    private static async Task<ILocator> WhatChangedAsync(IPage page, DomHarness harness)
    {
        await page.GotoAsync(harness.TokenedUrl);
        await page.ClickAsync("details.set[data-set=\"docs\"] [data-action=\"what-changed\"]");
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var report = page.Locator("#dialog #report");
        await Expect(report.Locator("pre.report")).ToContainTextAsync("/home/docs/a.txt");
        return report;
    }

    /// <summary>The restore wizard walked to its tree of what the backup holds.</summary>
    private static async Task<ILocator> RestoreTreeToggleAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.ClickAsync("[data-action=\"restore\"]");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        var toggle = page.Locator("[data-action=\"rst-open\"][data-path=\"pictures\"]");
        await Expect(toggle).ToBeVisibleAsync();
        return toggle;
    }

    [TestMethod]
    public async Task TheRestoreWizardsFolderToggle_SaysItsWordsInTheWords_UnderTheWizardsMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now);

        await using (var pseudo = await BrowserSession.NewContextAsync("qps-ploc"))
        {
            var toggle = await RestoreTreeToggleAsync(pseudo, harness);
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(toggle.Page.Locator("#rst")), ignoreCase: true, CultureInfo.InvariantCulture);
            Assert.IsNull(await toggle.GetAttributeAsync("lang"), "the toggle takes the wizard's mark");
            var said = new List<(string Part, string Line)> { ("toggle", await toggle.GetAttributeAsync("aria-label") ?? "") };
            Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
            var english = PseudoLocalisedReading.EnglishWords(said, Path.Combine(Path.GetTempPath(), "fbp-restore-toggle-nowhere"), ["pictures"]);
            Assert.IsEmpty(english, string.Join(" | ", english));
        }

        await using var plain = await BrowserSession.NewContextAsync();
        var expand = await RestoreTreeToggleAsync(plain, harness);
        Assert.IsNull(await expand.GetAttributeAsync("lang"));
        await Expect(expand).ToHaveAttributeAsync("aria-label", "Expand pictures");
        await expand.ClickAsync();
        await Expect(expand).ToHaveAttributeAsync("aria-label", "Collapse pictures");
    }

    [TestMethod]
    public async Task TheSetEditor_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var held = new ManualResetEventSlim(true);
        harness.Clients.Client.Respond = Answers(now, held);
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await OpenAsync(context, harness);
        var said = new List<(string Part, string Line)>();
        var editor = page.Locator("#set-editor");

        async Task ReadAsync(string part)
        {
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(editor), ignoreCase: true, CultureInfo.InvariantCulture, part);
            await Expect(editor.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, "#set-editor")).Select(line => (part, line)));
        }

        foreach (var section in Sections)
        {
            await SectionAsync(page, "docs", section);
            await SettledAsync(page, section);
            if (section == "locations")
            {
                await OpenTheTreeAsync(page);
                await ReadAsync("docs locations, opened");
                await KeepInsideAsync(page);
            }
            if (section == "exclusions") await Expect(editor.Locator("#rule-chips .chip")).ToHaveCountAsync(2);
            await ReadAsync($"docs {section}");
            await page.ClickAsync("[data-action=\"sec-cancel\"]");
        }
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        foreach (var section in new[] { "schedule", "exclusions", "destinations" })
        {
            await SectionAsync(page, "photos", section);
            await SettledAsync(page, section);
            await ReadAsync($"photos {section}");
            await page.ClickAsync("[data-action=\"sec-cancel\"]");
        }
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var confirm = await ConfirmAnEditAsync(page);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(confirm), ignoreCase: true, CultureInfo.InvariantCulture);
        foreach (var part in new[] { confirm.Locator("p.subtle").First, confirm.Locator("pre.report").Last })
        {
            Assert.IsNull(await part.GetAttributeAsync("lang"), "the comparison is the confirm step's own");
            said.Add(("confirm", await part.TextContentAsync() ?? ""));
        }
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        await page.ClickAsync("[data-action=\"cfg-add-set\"]");
        await ReadAsync("wizard name");
        await page.FillAsync("#set-name", "new");
        await WizardStepAsync(page, "sources");
        await SettledAsync(page, "sources", said: 1);
        await ReadAsync("wizard sources, nothing ticked");
        await page.CheckAsync("input[data-mark-path=\"/home\"]");
        await AddRuleAsync(page, "*.docx");
        await Expect(editor.Locator("#change-preview p")).Not.ToBeEmptyAsync();
        held.Reset();
        await page.ClickAsync("[data-action=\"preview-changes\"]");
        await Expect(editor.Locator("[data-action=\"preview-changes\"]")).ToBeDisabledAsync();
        await ReadAsync("wizard sources, walking");
        held.Set();
        await Expect(editor.Locator("[data-action=\"preview-changes\"]")).ToBeEnabledAsync();
        await ReadAsync("wizard sources");
        await WizardStepAsync(page, "destinations");
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await page.CheckAsync("[data-ovr-check=\"vault\"]");
        await Expect(editor.Locator(".ovr-fields")).ToBeVisibleAsync();
        await ReadAsync("wizard destinations");
        await WizardStepAsync(page, "exclusions");
        await ReadAsync("wizard exclusions, none");
        await AddRuleAsync(page, "*.iso");
        await ReadAsync("wizard exclusions");
        await WizardStepAsync(page, "retention");
        await ReadAsync("wizard retention");
        await WizardStepAsync(page, "other");
        await SettledAsync(page, "other", said: 1);
        await ReadAsync("wizard other");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var changed = await WhatChangedAsync(page, harness);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(changed), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.IsNull(await changed.Locator("pre.report").GetAttributeAsync("lang"), "the comparison is the report's own");
        said.Add(("what changed", await changed.Locator("pre.report").TextContentAsync() ?? ""));

        var runs = new List<string>();
        foreach (var run in Runs) runs.Add(await page.EvaluateAsync<string>(WhenScript, (double)run.ToUnixTimeMilliseconds()));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-set-editor-nowhere"), [.. Supplied.OrderByDescending(name => name.Length), .. runs]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(page), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheSetEditor_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(now);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);
        var editor = page.Locator("#set-editor");
        var runs = new List<string>();
        foreach (var run in Runs) runs.Add(await page.EvaluateAsync<string>(WhenScript, (double)run.ToUnixTimeMilliseconds()));

        await SectionAsync(page, "docs", "schedule");
        await SettledAsync(page, "schedule");
        Assert.IsNull(await editor.GetAttributeAsync("lang"));
        await Expect(editor.Locator(".radio-row").First).ToHaveAttributeAsync("aria-label", "When to back up");
        await Expect(editor.Locator(".radio-row").First.Locator("label")).ToHaveTextAsync(
            ["manual only", "every minutes hours days", "daily at"]);
        await Expect(editor.Locator("#sched-n")).ToHaveAttributeAsync("aria-label", "Back up every");
        await Expect(editor.Locator("#sched-unit")).ToHaveAttributeAsync("aria-label", "Backup interval unit");
        await Expect(editor.Locator("#sched-time")).ToHaveAttributeAsync("aria-label", "Back up daily at");
        await Expect(editor.Locator("#sched-preview")).ToHaveTextAsync($"Next runs: {runs[0]}  ·  {runs[1]}");
        await Expect(editor.Locator("#fw-said")).ToHaveTextAsync("Full walk");
        await Expect(editor.Locator("#fw-said + p")).ToContainTextAsync(
            "a set backed up only by hand walks in full at its next backup. This set's is weekdays 09:00, kept unless you choose another.");
        await Expect(editor.Locator(".radio-row").Nth(1).Locator("label")).ToHaveTextAsync(
            ["weekly (the default)", "every minutes hours days", "daily at"]);
        await Expect(editor.Locator("#fw-n")).ToHaveAttributeAsync("aria-label", "Walk in full every");
        await Expect(editor.Locator("#fw-unit")).ToHaveAttributeAsync("aria-label", "Full walk interval unit");
        await Expect(editor.Locator("#fw-time")).ToHaveAttributeAsync("aria-label", "Walk in full daily at");
        await Expect(editor.Locator("#draft-defects li")).ToHaveTextAsync([$"To fix: {Defect}", $"Worth knowing: {Warning}"]);
        await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Save"]);
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "locations");
        await SettledAsync(page, "locations");
        await Expect(editor.Locator("p.subtle").First).ToHaveTextAsync(
            "Tick any folders on the service's machine — several, on any drive, in one set. "
            + "Untick a child to leave it out; everything ticked is captured, including what appears there later.");
        await OpenTheTreeAsync(page);
        await Expect(editor.Locator("#sel-summary")).ToHaveTextAsync("2 folders selected (docs, work) · 1 exclusion from the tree · 2 pattern rules");
        await KeepInsideAsync(page);
        await Expect(editor.Locator("[data-action=\"sel-open\"][data-path=\"/home\"]")).ToHaveAttributeAsync("aria-label", "Collapse home");
        await Expect(editor.Locator("[data-action=\"sel-open\"][data-path=\"/home/docs/drafts\"]")).ToHaveAttributeAsync("aria-label", "Collapse drafts");
        await Expect(editor.Locator("input[data-mark-path=\"/home/docs\"]")).ToHaveAttributeAsync("aria-label", "Capture docs");
        await Expect(editor.Locator("input[data-mark-path=\"/home/docs/a.txt\"]")).ToHaveAttributeAsync("aria-label", "Capture a.txt");
        await Expect(editor.Locator(".tree-row:has(input[data-mark-path=\"/home/docs\"]) .kind-ico [role=img]")).ToHaveAttributeAsync("aria-label", "folder");
        await Expect(editor.Locator(".tree-row:has(input[data-mark-path=\"/home/docs/a.txt\"]) .kind-ico [role=img]")).ToHaveAttributeAsync("aria-label", "file");
        await Expect(editor.Locator(".tree-row:has(input[data-mark-path=\"/home/work/old\"]) .badge")).ToHaveTextAsync("excluded");
        await Expect(editor.Locator("#sel-tree")).ToContainTextAsync("This folder would not list.");
        await Expect(editor.Locator("#sel-tree")).ToContainTextAsync("(empty)");
        await Expect(editor.Locator("#sel-summary li")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(
            "^'old' is unticked but something inside it is kept, so its current contents are excluded by name — anything NEW appearing there will be captured\\.( \\(Some of it is not listed yet — expand it so every sibling is seen\\.\\))?$"));
        await Expect(editor.Locator("[data-action=\"preview-changes\"]")).ToHaveTextAsync("Preview what a backup would capture");
        await Expect(editor.Locator("#change-preview p")).ToHaveTextAsync("vs the last backup: 10 unchanged · 1 unreadable");
        Assert.AreEqual(
            "2 new\n  /home/docs/a.txt\n  /home/docs/b.txt\n3 updated\n  /home/docs/c.txt\n  … and 2 more\n1 metadata-only\n  /home/docs/d.txt\n"
            + "1 moved\n  /home/docs/e.txt\n4 deleted — named only with the passphrase\n2 no longer included by these rules — named only with the passphrase",
            await editor.Locator("#change-preview pre").TextContentAsync());
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "exclusions");
        await Expect(editor.Locator("p.subtle").First).ToHaveTextAsync("Pattern rules refine what the folders capture — filters, not folder picks.");
        await Expect(editor.Locator("label[for=\"rule-new\"]")).ToHaveTextAsync("New rule");
        await Expect(editor.Locator("#rule-form")).ToHaveTextAsync("A name, such as node_modules, or a pattern, such as *.iso.");
        await Expect(editor.Locator("#rule-new")).ToHaveAttributeAsync("placeholder", "pattern rule, e.g.  *.iso   or   node_modules");
        await Expect(editor.Locator("label.mini")).ToHaveTextAsync("kind excludeinclude");
        await Expect(editor.Locator("[data-action=\"rule-add-raw\"]")).ToHaveTextAsync("Add rule");
        await Expect(editor.Locator("#rule-chips .chip")).ToHaveTextAsync(["＋ **/*.doc ×", "− **/tmp ×"]);
        await Expect(editor.Locator("#rule-chips .chip [role=img]").First).ToHaveAttributeAsync("aria-label", "include");
        await Expect(editor.Locator("#rule-chips .chip [role=img]").Last).ToHaveAttributeAsync("aria-label", "exclude");
        await Expect(editor.Locator("#rule-chips .chip-x").First).ToHaveAttributeAsync("aria-label", "Remove rule");
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "destinations");
        await Expect(editor.Locator("p.subtle").First).ToHaveTextAsync(
            "Every set needs at least one. An override replaces the whole set policy for that destination — unset fields do not fall back.");
        await Expect(editor.Locator(".dest-choice").First.Locator("label").First).ToHaveTextAsync("vault local-path");
        await Expect(editor.Locator(".dest-choice").First.Locator("label.mini").First).ToHaveTextAsync("override retention");
        await Expect(editor.Locator(".ovr-fields label")).ToHaveTextAsync(["daily", "weekly", "monthly", "min gen", "deleted days"]);
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "retention");
        await Expect(editor.Locator("p.subtle").First).ToHaveTextAsync(
            "Absent fields are \"no rule\"; with no rules at all, every snapshot is kept. "
            + "Retention selects — deleting is a separate, confirmed act on the Maintenance page.");
        await Expect(editor.Locator(".ret-row")).ToHaveTextAsync([
            "Keep a version for each of the last days", "Keep a version for each of the last weeks",
            "Keep a version for each of the last months", "Always keep at least backups",
            "Hold expiry for a destination behind by up to days before warning", "Keep a deleted file restorable for days",
        ]);
        await page.ClickAsync("[data-action=\"sec-cancel\"]");

        await SectionAsync(page, "docs", "other");
        await SettledAsync(page, "other");
        await Expect(editor.Locator("h4")).ToHaveTextAsync(["Priority", "Storage shape", "Online-only files", "Volume snapshot"]);
        await Expect(editor.Locator("label.mini")).ToHaveTextAsync([
            "priority (a whole number; higher goes first)", "leave online-only files to their cloud provider", "capture through a volume snapshot",
        ]);
        await Expect(editor.Locator("[data-volume-snapshot-help]")).ToContainTextAsync("where none can be taken a backup reads the folders live and says why.");
        await Expect(editor.Locator("[data-root-volume]")).ToHaveTextAsync([
            "/home/docs — btrfs at /, which offers a Btrfs volume snapshot: captures will be through a volume snapshot.",
            $"/home/work — zfs at /work, which offers a ZFS volume snapshot: {Live}.",
            "/mnt/x — ext4 at /mnt, which offers no volume snapshot.",
            "/net/y — its volume could not be identified.",
            "/z — xfs at /z, which offers a xfs-snap volume snapshot.",
        ]);
        await page.ClickAsync("[data-action=\"sec-cancel\"]");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        await SectionAsync(page, "photos", "schedule");
        await SettledAsync(page, "schedule");
        await Expect(editor.Locator("#sched-preview")).ToHaveTextAsync("Runs only when you press “Back up now”.");
        await page.ClickAsync("[data-action=\"sec-cancel\"]");
        await page.ClickAsync("[data-action=\"sec-exclusions\"]");
        await Expect(editor.Locator("#rule-chips")).ToHaveTextAsync("No pattern rules — the checkboxes alone say what is captured.");
        await page.ClickAsync("[data-action=\"sec-cancel\"]");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var confirm = await ConfirmAnEditAsync(page);
        Assert.IsNull(await confirm.GetAttributeAsync("lang"));
        await Expect(confirm.Locator("p.subtle").First).ToHaveTextAsync("vs the last backup: 10 unchanged · 1 unreadable");
        await page.ClickAsync("[data-action=\"set-save-back\"]");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        await page.ClickAsync("[data-action=\"cfg-add-set\"]");
        await Expect(editor.Locator("h3")).ToHaveTextAsync("New backup set");
        await Expect(editor.Locator(".rst-steps > *")).ToHaveTextAsync([
            "1. Name", "2. Sources", "3. Destinations", "4. Exclusions (optional)", "5. Retention (optional)", "6. Other settings (optional)",
        ]);
        await Expect(editor.Locator(".dlg-sub")).ToHaveTextAsync(
            "What you will know this set by. It names the set wherever its backups are listed.");
        await Expect(editor.Locator("label[for=\"set-name\"]")).ToHaveTextAsync("Name");
        await Expect(editor.Locator("#set-name")).ToHaveAttributeAsync("placeholder", "documents");
        await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "Next ›"]);
        await page.FillAsync("#set-name", "new");
        await WizardStepAsync(page, "sources");
        await SettledAsync(page, "sources", said: 1);
        await Expect(editor.Locator(".rst-steps > *").First).ToHaveTextAsync("1. Name ✓");
        await Expect(editor.Locator(".rst-steps [role=img]")).ToHaveAttributeAsync("aria-label", "done");
        await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "‹ Back", "Next ›"]);
        await Expect(editor.Locator("#sel-summary")).ToHaveTextAsync("Nothing selected yet — tick the folders to capture.");
        await Expect(editor.Locator("label[for=\"rule-new\"]")).ToHaveTextAsync("Selection filters (optional)");
        await Expect(editor.Locator("#rule-form")).ToHaveTextAsync("A name, such as Projects, or a pattern, such as *.docx or Projects/**.");
        await Expect(editor.Locator("#rule-new")).ToHaveAttributeAsync("placeholder", "pattern, e.g.  *.docx   or   Projects/**");
        await Expect(editor.Locator("[data-action=\"rule-add-raw\"]")).ToHaveTextAsync("Add filter");
        await Expect(editor.Locator("#rule-chips")).ToHaveTextAsync("No filters — everything in the ticked folders is captured.");
        await page.CheckAsync("input[data-mark-path=\"/home\"]");
        await Expect(editor.Locator("#sel-summary")).ToHaveTextAsync("1 folder selected (home)");
        await AddRuleAsync(page, "*.docx");
        await Expect(editor.Locator("#sel-summary")).ToHaveTextAsync("1 folder selected (home) · 1 pattern rule");
        await page.ClickAsync("[data-action=\"preview-changes\"]");
        await Expect(editor.Locator("#change-preview p")).ToHaveTextAsync("never backed up — everything is new — nothing else changed");
        await WizardStepAsync(page, "destinations");
        await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "‹ Back", "Next ›", "Create set"]);
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await WizardStepAsync(page, "exclusions");
        await Expect(editor.Locator("label[for=\"rule-new\"]")).ToHaveTextAsync("New exclusion");
        await Expect(editor.Locator("#rule-chips")).ToHaveTextAsync("No exclusions — only unticked folders are left out.");
        await Expect(editor.Locator("[data-action=\"rule-add-raw\"]")).ToHaveTextAsync("Add exclusion");
        await WizardStepAsync(page, "retention");
        await WizardStepAsync(page, "other");
        await Expect(editor.Locator("h4").First).ToHaveTextAsync("Schedule");
        await Expect(editor.Locator(".dlg-actions button")).ToHaveTextAsync(["Cancel", "‹ Back", "Create set"]);
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var changed = await WhatChangedAsync(page, harness);
        Assert.IsNull(await changed.GetAttributeAsync("lang"));
        await Expect(changed).ToContainTextAsync("vs the last backup: 10 unchanged · 1 unreadable\n\n2 new\n  /home/docs/a.txt");
    }
}
