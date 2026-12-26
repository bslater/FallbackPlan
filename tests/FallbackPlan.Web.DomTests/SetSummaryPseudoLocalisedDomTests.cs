using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the set editor says a set is, read in the pseudo-localised culture
/// (NFR-UX-002, ADR-0237 Amendment 10): a browser asking for <c>qps-ploc</c>
/// reads an existing set's summary for sets scheduled every few minutes, hours
/// or days, daily at a time, by hand and in a form of their own, walked in full
/// by default and on a schedule; with folders and none, rules and none,
/// destinations and none; kept by every rule, by some and by none, one override
/// and two; at a priority and by default, shipped straight and staged, with
/// online-only files left and a volume snapshot taken, and a set with no name;
/// a section changed and its dialog's title; and what a new set's wizard says
/// Create leaves as it stands, with exclusions and without. No word is cut
/// short and none is English the page wrote. A schedule, a rule, a folder, a
/// destination's and a set's name are the configuration's; a number is a
/// number. The summary where it is drawn, and a part's dialog and the wizard as
/// the set editor's (ADR-0237 Amendment 11), are read in the words' language,
/// the language the page is declared in (ADR-0237 Amendment 26). A browser
/// naming no language reads the same parts in English, a count of one in the
/// singular, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SetSummaryPseudoLocalisedDomTests
{
    /// <summary>A part as a person reads it: its words on show, and each name a control in it is given.</summary>
    private const string PartScript =
        """
        selector => { const part = document.querySelector(selector);
          return [part.textContent, ...[part, ...part.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label", "placeholder"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>The names and spellings the parts print as they came, a longer one before a shorter it begins with.</summary>
    private static readonly string[] Supplied =
    [
        "docs", "photos", "music", "mail", "code", "misc", "vault", "offsite",
        "/home/docs", "/home/work", "/home/music", "/home/mail", "/home/code", "/home/misc",
        "**/tmp", "*.bak", "**/*.doc", "*.iso", "node_modules", "02:30", "weekdays 09:00",
    ];

    private static readonly string[] Sections = ["name", "schedule", "locations", "exclusions", "destinations", "retention", "other"];

    private static BackupSetDescriptor[] Sets() =>
    [
        Wire.Set("docs", new string('a', 32)) with
        {
            Root = "/home/docs", Roots = [new BackupRootDescriptor("/home/docs"), new BackupRootDescriptor("/home/work")],
            Schedule = "every 4h", FullWalk = "every 3d", IncludeRules = ["**/*.doc"], ExcludeRules = ["**/tmp", "*.bak"],
            Destinations = ["vault", "offsite"],
            Retention = new RetentionPolicyDescriptor(KeepDaily: 7, KeepWeekly: 4, KeepMonthly: 12, MinGenerations: 1, KeepDeletedDays: 30),
            DestinationRetention = new Dictionary<string, RetentionPolicyDescriptor>
            {
                ["vault"] = new(KeepDaily: 3), ["offsite"] = new(KeepMonthly: 6),
            },
            Priority = 5, DirectShip = true, LeaveOnlineOnly = true, CaptureThroughVolumeSnapshot = true,
        },
        Wire.Set("photos", new string('b', 32)) with
        {
            Root = "", Destinations = [], DirectShip = false,
            DestinationRetention = new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepDaily: 3) },
        },
        Wire.Set("music", new string('c', 32)) with
        {
            Root = "/home/music", Schedule = "every 1m", FullWalk = "every 1h",
            Retention = new RetentionPolicyDescriptor(KeepDaily: 1, MinGenerations: 2, KeepDeletedDays: 1),
        },
        Wire.Set("mail", new string('d', 32)) with
        {
            Root = "/home/mail", Schedule = "every 15m", FullWalk = "every 1d", Retention = new RetentionPolicyDescriptor(KeepWeekly: 2),
        },
        Wire.Set("code", new string('e', 32)) with
        {
            Root = "/home/code", Schedule = "daily at 02:30", FullWalk = "every 12h",
            Retention = new RetentionPolicyDescriptor(MinGenerations: 3, KeepDeletedDays: 7),
        },
        Wire.Set("misc", new string('f', 32)) with
        {
            Root = "/home/misc", Schedule = "every 1d", FullWalk = "weekdays 09:00", Retention = new RetentionPolicyDescriptor(KeepMonthly: 6),
        },
        Wire.Set("", new string('9', 32)) with { Root = "/home/misc" },
    ];

    private static Func<ServiceCommand, ServiceResult> Answers() => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListBackupSetsCommand => new BackupSetsResult(Sets()),
        ListDestinationsCommand => new DestinationsResult(
            [new DestinationDescriptor("d1", "vault", "local-path", "/vault", null, null),
             new DestinationDescriptor("d2", "offsite", "local-path", "/offsite", null, null)]),
        BrowseFoldersCommand { Path: null } => new FolderListingResult(
            null, null, [new FolderDescriptor("home", "/home", false, false)], []),
        BrowseFoldersCommand folders => new FolderListingResult(folders.Path, null, [], []),
        ValidateSetDraftCommand => new SetDraftValidationResult([], []),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-set\"]")).ToHaveCountAsync(7);
        return page;
    }

    private static async Task<ILocator> SummaryOfAsync(IPage page, string set)
    {
        await page.ClickAsync($"#view-config [data-action=\"cfg-edit-set\"][data-name=\"{set}\"]");
        var summary = page.Locator("#set-summary");
        await Expect(summary).ToBeVisibleAsync();
        return summary;
    }

    /// <summary>The wizard walked to the destinations step, a folder ticked and a destination chosen.</summary>
    private static async Task<IPage> WizardAtDestinationsAsync(IBrowserContext context, DomHarness harness)
    {
        var page = await OpenAsync(context, harness);
        await page.ClickAsync("[data-action=\"cfg-add-set\"]");
        await page.FillAsync("#set-name", "new");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/home\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "destinations");
        return page;
    }

    private static async Task GoToStepAsync(IPage page, string step)
    {
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", step);
    }

    private static async Task AddExclusionsAsync(IPage page, params string[] rules)
    {
        foreach (var rule in rules)
        {
            await page.FillAsync("#rule-new", rule);
            await page.ClickAsync("[data-action=\"rule-add-raw\"]");
        }
        await Expect(page.Locator("#rule-chips .chip")).ToHaveCountAsync(rules.Length);
    }

    [TestMethod]
    public async Task WhatTheEditorSaysASetIs_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var said = new List<(string Part, string Line)>();
        var page = await OpenAsync(context, harness);

        foreach (var set in new[] { "docs", "photos", "music", "mail", "code", "misc", "" })
        {
            var summary = await SummaryOfAsync(page, set);
            Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(summary), ignoreCase: true, CultureInfo.InvariantCulture);
            await Expect(summary.Locator("[lang]")).ToHaveCountAsync(0);
            said.AddRange((await page.EvaluateAsync<string[]>(PartScript, "#set-summary")).Select(line => ($"summary {set}", line)));

            if (set == "docs")
            {
                foreach (var section in Sections)
                {
                    await page.ClickAsync($"[data-action=\"sec-{section}\"]");
                    var title = page.Locator("#set-editor h3");
                    await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
                    Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(page.Locator("#set-editor")), ignoreCase: true, CultureInfo.InvariantCulture);
                    said.Add(($"section {section}", await title.TextContentAsync() ?? ""));
                    await page.ClickAsync($"[data-action=\"{(section == "name" ? "sec-save" : "sec-cancel")}\"]");
                    await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
                }
                await Expect(page.Locator("#set-summary .chip.accent")).ToHaveCountAsync(1);
                said.AddRange((await page.EvaluateAsync<string[]>(PartScript, "#set-summary")).Select(line => ("summary changed", line)));
            }
            await page.ClickAsync("[data-action=\"set-cancel-all\"]");
        }

        var wizard = await WizardAtDestinationsAsync(context, harness);
        var rest = wizard.Locator("#wiz-rest");
        Assert.AreEqual("qps-ploc", await PageLanguage.OfAsync(wizard.Locator("#set-editor")), ignoreCase: true, CultureInfo.InvariantCulture);
        said.Add(("rest at destinations", await rest.TextContentAsync() ?? ""));
        await GoToStepAsync(wizard, "exclusions");
        said.Add(("rest at exclusions", await rest.TextContentAsync() ?? ""));
        await AddExclusionsAsync(wizard, "*.iso", "node_modules");
        await wizard.ClickAsync("[data-action=\"wiz-back\"]");
        await Expect(rest).ToContainTextAsync("node_modules");
        said.Add(("rest with exclusions", await rest.TextContentAsync() ?? ""));
        await GoToStepAsync(wizard, "exclusions");
        await GoToStepAsync(wizard, "retention");
        said.Add(("rest at retention", await rest.TextContentAsync() ?? ""));

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-set-summary-nowhere"), [.. Supplied.OrderByDescending(name => name.Length)]);
        Assert.IsEmpty(english, string.Join(" | ", english));
        await Expect(wizard.Locator("#set-editor [lang]")).ToHaveCountAsync(0);
        Assert.AreEqual("qps-ploc", await PageLanguage.OfPageAsync(wizard), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task WhatTheEditorSaysASetIs_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(context, harness);

        var docs = await SummaryOfAsync(page, "docs");
        Assert.IsNull(await docs.GetAttributeAsync("lang"));
        await Expect(docs.Locator("h3")).ToHaveTextAsync("Backup set settings");
        await Expect(docs.Locator(".set-title-row")).ToHaveTextAsync("docs Rename…");
        await Expect(docs.Locator(".cfg-row-text")).ToHaveTextAsync([
            "Schedule: every 4 hours · walked in full every 3 days",
            "What is backed up: /home/docs · /home/work",
            "Exclusions: exclude **/tmp · exclude *.bak · include **/*.doc",
            "Destinations: vault, offsite",
            "Retention: keep 7 daily, 4 weekly, 12 monthly versions; always keep at least 1 backup; "
                + "a deleted file stays restorable for 30 days · 2 destination overrides",
            "Other settings: priority 5 · ships straight to destinations · online-only files left to their cloud provider "
                + "· captured through a volume snapshot",
        ]);
        await Expect(docs.Locator(".cfg-row button")).ToHaveTextAsync(Enumerable.Repeat("Change…", 6).ToArray());
        await Expect(docs.Locator(".dlg-actions button")).ToHaveTextAsync(["Close", "Confirm changes"]);

        var titles = new List<string>();
        foreach (var section in Sections)
        {
            await page.ClickAsync($"[data-action=\"sec-{section}\"]");
            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
            Assert.IsNull(await page.Locator("#set-editor h3").GetAttributeAsync("lang"));
            titles.Add(await page.Locator("#set-editor h3").TextContentAsync() ?? "");
            await page.ClickAsync($"[data-action=\"{(section == "name" ? "sec-save" : "sec-cancel")}\"]");
            await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
        }
        CollectionAssert.AreEqual(
            new[] { "Rename the set", "Schedule", "What is backed up", "Exclusions", "Destinations", "Retention", "Other settings" }, titles);
        await Expect(page.Locator("#set-summary .set-title-row")).ToHaveTextAsync("docs Rename… changed");
        await Expect(page.Locator("#set-summary .dlg-actions button")).ToHaveTextAsync(["Discard changes", "Confirm changes"]);
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var photos = await SummaryOfAsync(page, "photos");
        await Expect(photos.Locator(".cfg-row-text")).ToHaveTextAsync([
            "Schedule: manual — runs only when you start it · walked in full weekly (the default)",
            "What is backed up: nothing selected yet",
            "Exclusions: none",
            "Destinations: none chosen yet",
            "Retention: keeps everything — no rule ever expires a backup · 1 destination override",
            "Other settings: default priority · stages locally, then copies out",
        ]);
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        foreach (var (set, schedule, retention) in new[]
        {
            ("music", "every minute · walked in full every hour",
                "keep 1 daily versions; always keep at least 2 backups; a deleted file stays restorable for 1 day"),
            ("mail", "every 15 minutes · walked in full every day", "keep 2 weekly versions"),
            ("code", "daily at 02:30 · walked in full every 12 hours",
                "always keep at least 3 backups; a deleted file stays restorable for 7 days"),
            ("misc", "every day · walked in full weekdays 09:00", "keep 6 monthly versions"),
        })
        {
            var summary = await SummaryOfAsync(page, set);
            await Expect(summary.Locator(".cfg-row-text").First).ToHaveTextAsync($"Schedule: {schedule}");
            await Expect(summary.Locator(".cfg-row-text").Nth(4)).ToHaveTextAsync($"Retention: {retention}");
            await page.ClickAsync("[data-action=\"set-cancel-all\"]");
        }
        var unnamed = await SummaryOfAsync(page, "");
        await Expect(unnamed.Locator(".set-title-row")).ToHaveTextAsync("(unnamed) Rename…");
        await page.ClickAsync("[data-action=\"set-cancel-all\"]");

        var wizard = await WizardAtDestinationsAsync(context, harness);
        var rest = wizard.Locator("#wiz-rest");
        Assert.IsNull(await rest.GetAttributeAsync("lang"));
        const string Leaves = "retention: keeps everything — no rule ever expires a backup · schedule: manual — runs only when you start it "
            + "· walked in full weekly (the default) · ships straight to its destinations.";
        await Expect(rest).ToHaveTextAsync($"Created now, the rest stays as it is — exclusions: none · {Leaves}");
        await GoToStepAsync(wizard, "exclusions");
        await Expect(rest).ToHaveTextAsync($"Created now, the rest stays as it is — {Leaves}");
        await AddExclusionsAsync(wizard, "*.iso", "node_modules");
        await wizard.ClickAsync("[data-action=\"wiz-back\"]");
        await Expect(rest).ToHaveTextAsync($"Created now, the rest stays as it is — exclusions: *.iso, node_modules · {Leaves}");
        await GoToStepAsync(wizard, "exclusions");
        await GoToStepAsync(wizard, "retention");
        await Expect(rest).ToHaveTextAsync(
            "Created now, the rest stays as it is — schedule: manual — runs only when you start it · walked in full weekly (the default) "
            + "· ships straight to its destinations.");
    }
}
