using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-seventh rule of NFR-UX-001's automated audit, WCAG 2.2's use of
/// colour (1.4.1) for the console's links: a link set among words is marked
/// by more than its colour, by an underline, a line along its foot, or a
/// weight or slant its words do not have, as it is drawn and not only under a
/// pointer (ADR-0036 Amendment 32). Every view is visited once what it
/// fetched has arrived, with every dialog the views open, the console with
/// nothing yet to show, the snapshot browser past its gate, each step of the
/// new-set and restore wizards, the folder picker and the confirmation of a
/// material edit. The check is shown to find a link marked by colour alone,
/// a button drawn as a link, and a link marked only under a pointer, and to
/// pass over one underlined, one in bold, one ruled beneath, one on a line of
/// its own, a flex item, crumbs between punctuation, and all behind an open
/// modal dialog. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class LinksInTextDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsALinkToldByColourAlone_AmongWords_AndOnlyThere()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "overview");

        // The page's policy refuses style written into markup, so the probes
        // are styled through a sheet of their own.
        await page.EvaluateAsync(
            """
            () => {
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(
                ".probe-plain { text-decoration: none; }" +
                ".probe-bold { font-weight: 700; }" +
                ".probe-ruled { border-bottom: 1px solid; }" +
                ".probe-row { display: flex; gap: 8px; }" +
                ".probe-hover:hover { text-decoration: underline; }");
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
            }
            """);
        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div id="probes">
                <p>See <a href="#probes" id="probe-plain" class="probe-plain">the plain link</a> for more.</p>
                <p>See <button type="button" class="link-button" id="probe-button">a button drawn as a link</button> for more.</p>
                <p>See <a href="#probes" id="probe-hover" class="probe-plain probe-hover">a link marked under a pointer</a> only.</p>
                <p>See <a href="#probes" id="probe-underlined">the underlined link</a> for more.</p>
                <p>See <a href="#probes" id="probe-bold" class="probe-plain probe-bold">a bold link</a> among plain words.</p>
                <p>See <a href="#probes" id="probe-ruled" class="probe-plain probe-ruled">a ruled link</a> among plain words.</p>
                <p><a href="#probes" id="probe-alone" class="probe-plain">a link on a line of its own</a></p>
                <div class="probe-row"><a href="#probes" id="probe-flex" class="probe-plain">a flex item</a><span>beside words</span></div>
                <p><a href="#probes" id="probe-crumb" class="probe-plain">root</a> / <a href="#probes" class="probe-plain">docs</a></p>
              </div>`)
            """);

        var found = (await LinksInText.UnmarkedAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(found.Where(line => line.Contains("a#probe-plain.", StringComparison.Ordinal)), all);
        _ = Assert.ContainsSingle(found.Where(line => line.Contains("button#probe-button.", StringComparison.Ordinal)), all);
        _ = Assert.ContainsSingle(found.Where(line => line.Contains("a#probe-hover.", StringComparison.Ordinal)), all);
        Assert.HasCount(3, found, all);
        Assert.StartsWith("told by colour alone | ", found[0]);
        Assert.EndsWith("\" in \"See the plain link for more.\"", found[0]);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<p>a dialog</p>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await LinksInText.UnmarkedAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_MarkTheirLinksAmongWords()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var unmarked = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            // A view draws its controls before the lists it fetches arrive.
            await ShowAsync(page, view);
            await SettleAsync(page);
            unmarked.AddRange((await LinksInText.UnmarkedAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                unmarked.AddRange((await LinksInText.UnmarkedAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked.Distinct()));
    }

    [TestMethod]
    public async Task AConsoleWithNothingYetToShow_MarksTheLinksInItsEmptyStates()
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

        var unmarked = new List<string>();
        foreach (var (view, empty) in new[]
        {
            ("overview", "No backup sets"), ("snapshots", "No snapshots yet"), ("jobs", "No jobs yet"),
            ("notices", "Nothing awaits you"), ("config", "No destinations declared"),
        })
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(page.Locator($"#view-{view} .empty").Filter(new() { HasText = empty }).First).ToBeVisibleAsync();
            unmarked.AddRange((await LinksInText.UnmarkedAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
    }

    [TestMethod]
    public async Task TheSnapshotBrowser_MarksItsLinksAmongWords()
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

        var unmarked = await LinksInText.UnmarkedAsync(page);
        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
    }

    [TestMethod]
    public async Task AMaterialEdit_MarksItsLinksAmongWords()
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

        var unmarked = await LinksInText.UnmarkedAsync(page);
        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
    }

    [TestMethod]
    public async Task TheRestoreWizard_MarksItsLinksAmongWords_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        var unmarked = new List<string>();
        async Task JudgeAsync(string step) =>
            unmarked.AddRange((await LinksInText.UnmarkedAsync(page)).Select(found => $"{step}: {found}"));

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

        var dialog = page.Locator("#dialog");
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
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
        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
    }

    [TestMethod]
    public async Task TheFolderPicker_MarksItsLinksAmongWords()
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

        var unmarked = await LinksInText.UnmarkedAsync(page);
        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
    }

    [TestMethod]
    public async Task TheNewSetWizard_MarksItsLinksAmongWords_AtEveryStep()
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
        var unmarked = new List<string>();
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
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            unmarked.AddRange((await LinksInText.UnmarkedAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(unmarked, string.Join(Environment.NewLine, unmarked));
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
