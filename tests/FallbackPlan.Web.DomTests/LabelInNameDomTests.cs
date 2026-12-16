using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-first rule of NFR-UX-001's automated audit, WCAG 2.2's label
/// in name (2.5.3): each control's accessible name holds the words it shows,
/// so a person who speaks to their computer reaches a control by what they
/// see on it, and a person who sees and hears the console hears what they
/// see (ADR-0036 Amendment 25). Every view is visited once what it fetched
/// has arrived, with every dialog the views open; an existing set's settings
/// section by section; each step of the new-set and restore wizards; the
/// folder picker; sign-in; and set-up with the first account. The new-set
/// wizard's selection-filter field is named by the label it is shown under.
/// The check is shown to find a button, a link, an input drawn as a button,
/// a field and a box whose name does not hold the words shown, and a name
/// that holds a shown word only inside a longer one; and to pass over a name
/// that says more than is shown, a symbol, case and punctuation, a mark
/// hidden from assistive technology, words a style hides, a list's choices
/// and a button inside a label, a field with no label, the pieces a browser
/// draws inside a time field, and a control hidden or kept from assistive
/// technology. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class LabelInNameDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsANameThatDoesNotHoldItsWords_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "diagnostics");
        var before = await LabelInName.MisnamedAsync(page);
        Assert.IsEmpty(before, string.Join(Environment.NewLine, before));

        await page.EvaluateAsync(
            """
            () => {
              document.querySelector("#view-diagnostics").insertAdjacentHTML("beforeend",
              `<button type="button" id="probe-close" aria-label="Close">Cancel</button>
               <button type="button" id="probe-more" aria-label="Delete the snapshot snap-1">Delete</button>
               <button type="button" id="probe-symbol" aria-label="Remove rule">×</button>
               <button type="button" id="probe-case" aria-label="back up now">Back up now…</button>
               <button type="button" id="probe-marked">Save <span aria-hidden="true">✓</span></button>
               <button type="button" id="probe-part" aria-label="Restore later">late</button>
               <button type="button" id="probe-unseen" aria-label="Go">Go<span id="probe-faint"> now</span><span hidden> there</span></button>
               <a href="#diagnostics" id="probe-link" aria-label="Help">Guide</a>
               <input type="button" id="probe-value" value="Apply" aria-label="Save changes">
               <label for="probe-name">Destination name</label><input type="text" id="probe-name" aria-label="Name">
               <label><input type="checkbox" id="probe-box" aria-label="Verify"> Check every copy</label>
               <label>Unit <select id="probe-list" size="2" aria-label="Interval unit"><option>hours</option><option>days</option></select></label>
               <label>Keep <input type="checkbox" id="probe-keep" aria-label="Keep copies"> copies <button type="button">Help</button></label>
               <input type="text" id="probe-bare" aria-label="Anything at all">
               <label for="probe-time">Start at</label><input type="time" id="probe-time" value="02:30">
               <div hidden><button type="button" id="probe-hidden" aria-label="Close">Cancel</button></div>
               <div aria-hidden="true"><button type="button" id="probe-unheard" aria-label="Close">Cancel</button></div>`);
              document.getElementById("probe-faint").style.visibility = "hidden";
            }
            """);

        var misnamed = await LabelInName.MisnamedAsync(page);
        foreach (var id in new[] { "probe-close", "probe-part", "probe-link", "probe-value", "probe-name", "probe-box" })
        {
            _ = Assert.ContainsSingle(misnamed.Where(found => found.Contains($"id=\"{id}\"", StringComparison.Ordinal)));
        }

        Assert.HasCount(6, misnamed, string.Join(Environment.NewLine, misnamed));
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_NameEachControlByTheWordsItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var misnamed = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            await SettleAsync(page);
            misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed.Distinct()));
    }

    [TestMethod]
    public async Task AnExistingSet_NamesEachControlByTheWordsItShows_InEverySection()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");

        var misnamed = new List<string>();
        foreach (var section in new[] { "name", "schedule", "locations", "exclusions", "destinations", "retention", "other" })
        {
            await CloseAsync(page);
            await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
            await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
            misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"summary: {found}"));
            await page.ClickAsync($"#dialog [data-action=\"sec-{section}\"]");
            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
            await SettleAsync(page);
            misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"{section}: {found}"));
        }

        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed.Distinct()));
    }

    [TestMethod]
    public async Task TheNewSetWizard_NamesEachControlByTheWordsItShows_AtEveryStep()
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
        var misnamed = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    await page.ClickAsync("[data-action=\"sel-open\"][data-path=\"/data\"]");
                    await Expect(step.Locator("input.mark[data-mark-path=\"/data/docs\"]")).ToBeVisibleAsync();

                    // The field is named by the label it is shown under.
                    await Expect(page.Locator("#rule-new")).ToHaveAccessibleNameAsync("Selection filters (optional)");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed));
    }

    [TestMethod]
    public async Task TheRestoreWizard_NamesEachControlByTheWordsItShows_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        var misnamed = new List<string>();
        async Task JudgeAsync(string step) =>
            misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"{step}: {found}"));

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
        await Expect(page.Locator("#dialog").GetByRole(AriaRole.Heading, new() { Name = "Restore complete", Exact = true })).ToBeVisibleAsync();
        await JudgeAsync("result");

        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed));
    }

    [TestMethod]
    public async Task TheFolderPicker_NamesEachControlByTheWordsItShows()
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

        var misnamed = await LabelInName.MisnamedAsync(page);
        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed));
    }

    [TestMethod]
    public async Task SigningIn_NamesEachControlByTheWordsItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready") with { ContractVersion = "1.100" },
            _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#signin h1")).ToHaveTextAsync("Sign in");

        var misnamed = await LabelInName.MisnamedAsync(page);
        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed));
    }

    [TestMethod]
    public async Task SettingUp_AndCreatingTheFirstAccount_NameEachControlByTheWordsItShows()
    {
        await using var harness = await DomHarness.StartAsync();
        var provisioned = false;
        harness.Clients.Client.Respond = command =>
        {
            switch (command)
            {
                case DescribeServiceCommand:
                    return Wire.Describe(provisioned ? "users_required" : "setup_required");
                case ProvisionInstallationCommand:
                    provisioned = true;
                    return new ConfigurationChangeResult(["This installation is set up."]);
                default:
                    return new AcknowledgedResult();
            }
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#setup-ack")).ToBeVisibleAsync();
        var misnamed = (await LabelInName.MisnamedAsync(page)).Select(found => $"welcome: {found}").ToList();

        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
        misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"passphrase: {found}"));

        await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
        await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
        await page.ClickAsync("[data-action=\"setup-finish\"]");
        await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
        misnamed.AddRange((await LabelInName.MisnamedAsync(page)).Select(found => $"first account: {found}"));

        Assert.IsEmpty(misnamed, string.Join(Environment.NewLine, misnamed));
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
