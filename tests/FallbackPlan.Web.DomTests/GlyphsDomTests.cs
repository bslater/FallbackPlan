using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The nineteenth rule of NFR-UX-001's automated audit, WCAG 2.2's non-text
/// content (1.1.1) for the symbols the console draws: a symbol that only
/// decorates is hidden from assistive technology, and one that carries
/// meaning says what it means (ADR-0036 Amendment 23). A heading, a button
/// or a state's badge is heard by its words alone; the kind of an entry in
/// the snapshot browser or a folder tree is heard as "folder", "file" or
/// "link"; an arrow that means "to" is heard as "to"; and the mark that a
/// destination holds a full backup is heard as "held". Every view is visited
/// once what it fetched has arrived, every dialog the views open, the
/// console with nothing yet to show, the snapshot browser past its gate,
/// each step of the new-set and restore wizards, the folder picker and the
/// confirmation of a material edit. The check is shown to find a symbol
/// heard in a heading, in a button, in a name given by an attribute, in
/// text a style draws and in prose, and to pass over a symbol hidden, one
/// given words, one inside a control named by an attribute, one a style
/// draws silently, one hidden from sight, the signs of ordinary prose, and
/// all behind an open modal dialog. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class GlyphsDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsASymbolHeard_InTextAndInAName_AndOnlyThere()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "overview");

        await page.EvaluateAsync(
            """
            () => {
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(
                ".probe-drawn li::before { content: '⚠ '; }" +
                ".probe-quiet li::before { content: '⚠' / ''; }");
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
            }
            """);
        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div id="probes">
                <div class="card"><h3>🧾 probe heading</h3></div>
                <div class="card"><h3>probe button</h3><button type="button">⛊ Go</button></div>
                <div class="card"><h3>probe label</h3><button type="button" aria-label="⇄ Swap">x</button></div>
                <div class="card"><h3>probe drawn</h3><ul class="probe-drawn"><li>warned</li></ul></div>
                <div class="card"><h3>probe arrow</h3><p>ℹ 3 → 4</p></div>
                <div class="card"><h3>probe quiet</h3>
                  <span role="img" aria-label="folder">📁</span>
                  <button type="button"><span aria-hidden="true">⛊</span> Go</button>
                  <button type="button" aria-label="Sign out">⎋</button>
                  <ul class="probe-quiet"><li>quiet</li></ul>
                  <p>a dash — a bullet • “quotes”, 20 °C and © the owner</p>
                </div>
                <div class="card" hidden><h3>probe hidden ⛊</h3></div>
              </div>`)
            """);

        var found = (await Glyphs.HeardAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line == "\"🧾\" heard in \"🧾 probe heading\" | h3 under \"🧾 probe heading\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "\"⛊\" heard in \"⛊ Go\" | button under \"probe button\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "\"⇄\" heard in \"⇄ Swap\" | button under \"probe label\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "\"⚠\" heard in \"⚠\" | ::before under \"probe drawn\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "\"ℹ→\" heard in \"ℹ 3 → 4\" | p under \"probe arrow\""), all);
        Assert.HasCount(5, found, all);

        // Behind an open modal dialog, nothing is heard.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<p>a dialog</p>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_HideTheirSymbols_OrSayThem()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var heard = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            // A view draws its controls before the lists it fetches arrive.
            await ShowAsync(page, view);
            await SettleAsync(page);
            heard.AddRange((await Glyphs.HeardAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                heard.AddRange((await Glyphs.HeardAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard.Distinct()));
    }

    [TestMethod]
    public async Task AConsoleWithNothingYetToShow_HidesTheSymbolsOfItsEmptyStates()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult("vm", [], NowMs, []),
            ListBackupSetsCommand => new BackupSetsResult([]),
            ListSnapshotsCommand => new SnapshotsResult([]),
            ListJobsCommand => new JobsResult([]),
            ListNoticesCommand => new NoticesResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListPairingsCommand => new PairingsResult([]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, expectSet: false);

        var heard = new List<string>();
        foreach (var (view, empty) in new[]
        {
            ("overview", "No backup sets"), ("snapshots", "No snapshots yet"), ("jobs", "No jobs yet"),
            ("notices", "Nothing awaits you"), ("config", "No destinations declared"),
        })
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(page.Locator($"#view-{view} .empty").Filter(new() { HasText = empty }).First).ToBeVisibleAsync();
            heard.AddRange((await Glyphs.HeardAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
    }

    [TestMethod]
    public async Task TheSnapshotBrowser_SaysWhatKindEachEntryIs()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var dialog = page.Locator("#dialog");
        await Expect(dialog.Locator("[data-action=\"browse-to\"][data-path=\"photos\"]")).ToBeVisibleAsync();

        var heard = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
        await Expect(dialog.GetByRole(AriaRole.Img, new() { Name = "folder", Exact = true })).ToHaveCountAsync(1);
        await Expect(dialog.GetByRole(AriaRole.Img, new() { Name = "file", Exact = true })).ToHaveCountAsync(1);
        await Expect(dialog.Locator("tr.gone")).ToContainTextAsync("old.txt");
    }

    [TestMethod]
    public async Task AMaterialEdit_SaysWhatChanged_InWords()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-exclusions\"]");
        await page.FillAsync("#rule-new", "*.iso");
        await page.ClickAsync("#dialog [data-action=\"rule-add-raw\"]");
        await page.SelectOptionAsync("#rule-list", "include");
        await page.FillAsync("#rule-new", "*.docx");
        await page.ClickAsync("#dialog [data-action=\"rule-add-raw\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-save\"]");
        await page.ClickAsync("#dialog [data-action=\"set-confirm-all\"]");
        var confirm = page.Locator("#set-confirm");
        await Expect(confirm).ToContainTextAsync("include rules: from 0 to 1");
        await Expect(confirm).ToContainTextAsync("exclude rules: from 0 to 1");
        await SettleAsync(page);

        var heard = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
    }

    [TestMethod]
    public async Task TheRestoreWizard_HidesItsSymbols_OrSaysThem_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        var heard = new List<string>();
        async Task JudgeAsync(string step) =>
            heard.AddRange((await Glyphs.HeardAsync(page)).Select(found => $"{step}: {found}"));

        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();
        await JudgeAsync("unlock");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await JudgeAsync("source");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await JudgeAsync("date");
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        // Each entry's kind is said in the tree of what to restore.
        var dialog = page.Locator("#dialog");
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Img, new() { Name = "folder", Exact = true })).ToHaveCountAsync(1);
        await Expect(dialog.GetByRole(AriaRole.Img, new() { Name = "file", Exact = true })).ToHaveCountAsync(1);
        await JudgeAsync("files");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#rst-output", "/restore/out");
        await JudgeAsync("target");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#confirm-word", "restore");
        await JudgeAsync("plan");
        await page.ClickAsync("#rst-run-go");

        await Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = "Restore complete", Exact = true })).ToBeVisibleAsync();
        await JudgeAsync("result");
        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
    }

    [TestMethod]
    public async Task TheFolderPicker_HidesItsSymbols()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        var picker = page.Locator("#dest-browser");
        await picker.Locator("[data-action=\"picker-to\"][data-path=\"/data\"]").ClickAsync();
        await Expect(picker.Locator("[data-action=\"picker-to\"][data-path=\"/data/docs\"]")).ToBeVisibleAsync();

        var heard = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
        await Expect(picker.GetByRole(AriaRole.Button, new() { Name = "up", Exact = true })).ToHaveCountAsync(1);
        await Expect(picker.GetByRole(AriaRole.Button, new() { Name = "docs", Exact = true })).ToHaveCountAsync(1);
    }

    [TestMethod]
    public async Task TheNewSetWizard_HidesItsSymbols_OrSaysThem_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var heard = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await Expect(step).ToContainTextAsync("data");
                    await Expect(step.GetByRole(AriaRole.Img, new() { Name = "folder", Exact = true }).First).ToBeVisibleAsync();
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/data\"]");
                    await Expect(step.GetByRole(AriaRole.Img, new() { Name = "file", Exact = true })).ToBeVisibleAsync();
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            heard.AddRange((await Glyphs.HeardAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(heard, string.Join(Environment.NewLine, heard));
    }

    [TestMethod]
    public async Task HeadingsButtonsAndStates_AreNamedByTheirWords_AndAMarkWithMeaningSaysIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await ShowAsync(page, "overview");
        var overview = page.Locator("#view-overview");
        foreach (var name in new[] { "Back up now", "Sync destinations" })
        {
            await Expect(overview.GetByRole(AriaRole.Button, new() { Name = name, Exact = true })).ToHaveCountAsync(1);
        }

        // A destination's own details say, in words, that it holds a full
        // backup.
        await overview.Locator("details.dest > summary").First.ClickAsync();
        await Expect(overview.GetByRole(AriaRole.Img, new() { Name = "held", Exact = true })).ToHaveCountAsync(1);
        var opened = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(opened, string.Join(Environment.NewLine, opened));

        // So is a set's card, closed.
        await overview.Locator("details.set > summary").First.ClickAsync();
        await Expect(overview.Locator("details.set").First).Not.ToHaveAttributeAsync("open", "");
        var closed = await Glyphs.HeardAsync(page);
        Assert.IsEmpty(closed, string.Join(Environment.NewLine, closed));

        await ShowAsync(page, "config");
        var config = page.Locator("#view-config");
        foreach (var name in new[] { "Invite a peer", "Pair with a remote service" })
        {
            await Expect(config.GetByRole(AriaRole.Button, new() { Name = name, Exact = true })).ToHaveCountAsync(1);
        }

        // A set's destinations are each said as where it goes to.
        await Expect(config.GetByRole(AriaRole.Img, new() { Name = "to", Exact = true })).ToHaveCountAsync(1);

        await ShowAsync(page, "maintenance");
        var maintenance = page.Locator("#view-maintenance");
        foreach (var name in new[] { "Verify every set's backups", "Verify a destination", "Sync destinations", "Retention", "This service", "Restores", "Receipts" })
        {
            await Expect(maintenance.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true })).ToHaveCountAsync(1);
        }

        await Expect(maintenance.GetByRole(AriaRole.Button, new() { Name = "Restart service", Exact = true })).ToHaveCountAsync(1);

        await Expect(maintenance.GetByRole(AriaRole.Columnheader, new() { Name = "Set to destination", Exact = true })).ToHaveCountAsync(1);
        await Expect(maintenance.GetByRole(AriaRole.Cell, new() { Name = "docs to vault", Exact = true })).ToHaveCountAsync(1);

        await ShowAsync(page, "diagnostics");
        var diagnostics = page.Locator("#view-diagnostics");
        foreach (var name in new[] { "Level", "Where the records go", "Diagnostic bundle", "Records" })
        {
            await Expect(diagnostics.GetByRole(AriaRole.Heading, new() { Name = name, Exact = true })).ToHaveCountAsync(1);
        }

        // A category's level is said as the level it is at.
        await Expect(diagnostics.GetByRole(AriaRole.Img, new() { Name = "at", Exact = true })).ToHaveCountAsync(1);
    }

    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    /// <summary>Presses a view's control from the keyboard and answers whether a dialog opened.</summary>
    private static async Task<bool> OpenFromAsync(IPage page, string view, int index)
    {
        await CloseAsync(page);
        await ShowAsync(page, view);
        var control = page.Locator($"#view-{view} [data-action]").Nth(index);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync())
        {
            return false;
        }

        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
        return await page.Locator("#dialog").IsVisibleAsync();
    }

    private static async Task CloseAsync(IPage page)
    {
        for (var attempt = 0; attempt < 3 && await page.Locator("#dialog").IsVisibleAsync(); attempt++)
        {
            var closer = page.Locator("#dialog").Locator(Closers);
            if (await closer.CountAsync() == 0)
            {
                await page.EvaluateAsync("() => { const d = document.getElementById('dialog'); d.close(); d.innerHTML = ''; }");
                break;
            }

            await closer.Last.ClickAsync();
            await SettleAsync(page);
        }
    }

    private static async Task ShowAsync(IPage page, string view)
    {
        if (await page.EvaluateAsync<string>("() => location.hash") != $"#{view}")
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
        }

        await Expect(Controls(page, view)).ToBeVisibleAsync();
        if (view == "config")
        {
            await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
        }
    }

    /// <summary>Waits until nothing the page started is still under way.</summary>
    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
    }

    private static Task<string> NameAsync(ILocator control) =>
        control.EvaluateAsync<string>(
            """
            element => element.tagName.toLowerCase()
              + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
                .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("")
            """);

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool expectSet = true)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        if (expectSet)
        {
            await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        }
        else
        {
            await Expect(page.Locator("#theme-toggle")).ToBeVisibleAsync();
        }

        return page;
    }

    /// <summary>The first control a view shows, once it has rendered.</summary>
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", now, null, "independent", "verified",
                                BaselineCompletedAt: now - 86_400_000),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? [Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ],
                Deleted: ["old.txt"],
                PreviousSnapshotId: "snap-1"),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], [new FileEntryDescriptor("readme.txt", 42, false)]),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor(".cache", "/.cache", true, false)],
                []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            ListJobsCommand => new JobsResult(
                [
                    new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null),
                    new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null),
                ]),
            ListNoticesCommand => new NoticesResult(
                [
                    new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null),
                    new NoticeDescriptor("n-0", "drill-overdue:music", "A drill was overdue.", now - 7_200_000, now - 3_600_000),
                ]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string> { ["FallbackPlan.Repository"] = "debug" }, DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        "Service listening on the local binding"),
                ],
                NextSequence: 2,
                Dropped: false),
            ListPairingsCommand => new PairingsResult([new PairingDescriptor("fp-peer", "office", "peer", now)]),
            ListPairingInvitesCommand => new PairingInvitesResult(
                [new PairingInviteDescriptor("inv-1", "laptop", "peer", now + 3_600_000, null)]),
            ListReplicaAttributionsCommand => new ReplicaAttributionsResult(
                [new ReplicaAttributionDescriptor("repo-1", "fp-peer", "office", Claimable: true)]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("run-1", "complete", now, "snap-2", "/restore", 3, 0, 0, 0, 0, Set: "docs")], 1),
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
            RunRestoreCommand => new ApiRestoreResult(1, 0, "/restore/out", "complete", ReceiptPath: "/restore/out/receipt.json"),
            ListReceiptsCommand => new ReceiptsResult(
                [
                    new ReceiptDescriptor(
                        "push", "peer", now, "verified", Verified: true, Problem: null, "fp-peer", "docs", "vault", "repo-1",
                        now, SessionPrefix: null, DeletedCount: null, NotHeld: null, CommittedCount: 2, HeldObjects: 40, HeldBytes: 4096),
                ],
                1),
            DiscoverArchivesCommand discover => new ArchivesDiscoveredResult(
                discover.DestinationName,
                [
                    new DiscoveredArchiveDescriptor(
                        "repo-found-000000", 12, now, "an earlier installation", "c2FsdA==", 65536, 3, 1, "a2V5",
                        SnapshotObjects: 2, HighestPublicationSequence: 2, OwnedBySet: null, SameInstallation: false),
                ],
                []),
            _ => new AcknowledgedResult(),
        };
}
