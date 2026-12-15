using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-third rule of NFR-UX-001's automated audit, WCAG 2.2's on focus
/// (3.2.1) and on input (3.2.2): a control a keyboard reaches changes nothing
/// as it takes focus, and a control a keyboard changes leaves the address,
/// the dialog and its screen, the section of a set's settings and the gate
/// over the console as they were, and keeps focus, on itself or on the choice
/// an arrow moved to (ADR-0036 Amendment 28). Every view is visited once what
/// it fetched has arrived, with every dialog the views open; an existing
/// set's settings section by section; each step of the new-set and restore
/// wizards; the folder picker; sign-in; and set-up with the first account. A
/// folder or a destination ticked in a set's settings, and the
/// acknowledgement ticked at set-up, keep focus as their list or screen is
/// drawn again. The check is shown to find a control that moves the address,
/// moves focus or opens a dialog as it takes focus, a box whose change moves
/// the address or the section or brings up the gate, a box drawn again
/// without focus, a list whose change sends focus elsewhere and a field that
/// moves focus on as it is typed in; and to pass over a box drawn again that
/// keeps focus, an arrow moving among a group's choices, a field that says
/// something as it is typed in and a box that shows more as it is ticked.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ContextChangeDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsAChangeOfContextOnFocusOrInput_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "diagnostics");
        await page.EvaluateAsync(
            """
            () => {
              document.getElementById("main").insertAdjacentHTML("beforeend",
              `<section id="probe">
                 <div id="probe-focus-goes"><button type="button" id="probe-go">Go</button></div>
                 <div id="probe-focus-opens"><input type="text" id="probe-opener" aria-label="Opener"></div>
                 <div id="probe-focus-moves"><input type="text" id="probe-skipper" aria-label="Skipper"></div>
                 <button type="button" id="probe-skipped">Skipped</button>
                 <div id="probe-tick-goes"><label><input type="checkbox" id="probe-leaver"> Leave</label></div>
                 <div id="probe-tick-sections"><div id="set-editor" data-section="name"><label><input type="checkbox" id="probe-sectioner"> Next</label></div></div>
                 <div id="probe-tick-gates"><label><input type="checkbox" id="probe-gater"> Lock</label></div>
                 <div id="probe-tick-redrawn"><span id="probe-redrawn-host"><label><input type="checkbox" id="probe-redrawn"> Redrawn</label></span></div>
                 <div id="probe-choose-moves"><select id="probe-mover" aria-label="Mover"><option>One</option><option>Two</option></select>
                   <button type="button" id="probe-elsewhere">Elsewhere</button></div>
                 <div id="probe-type-advances"><input type="text" id="probe-first" aria-label="First"><input type="text" id="probe-second" aria-label="Second"></div>
                 <div id="probe-kept">
                   <span id="probe-kept-host"><label><input type="checkbox" id="probe-kept-box"> Kept</label></span>
                   <fieldset><legend>Pick</legend>
                     <label><input type="radio" name="probe-pick" value="a" checked> A</label>
                     <label><input type="radio" name="probe-pick" value="b"> B</label></fieldset>
                   <input type="text" id="probe-said" aria-label="Said"><span id="probe-saying"></span>
                   <label><input type="checkbox" id="probe-shows"> Shows</label><span id="probe-shown"></span>
                 </div>
               </section>`);
              const byId = id => document.getElementById(id);
              byId("probe-go").addEventListener("focus", () => { location.hash = "#jobs"; }, { once: true });
              byId("probe-opener").addEventListener("focus", () => {
                const dialog = byId("dialog");
                dialog.innerHTML = "<h2>Probe</h2><button type='button'>Close</button>";
                dialog.showModal();
              }, { once: true });
              byId("probe-skipper").addEventListener("focus", () => byId("probe-skipped").focus(), { once: true });
              byId("probe-leaver").addEventListener("change", () => { location.hash = "#jobs"; });
              byId("probe-sectioner").addEventListener("change", () => { byId("set-editor").dataset.section = "schedule"; });
              byId("probe-gater").addEventListener("change", () => { byId("gate").hidden = false; });
              byId("probe-redrawn-host").addEventListener("change", event => { event.currentTarget.innerHTML = event.currentTarget.innerHTML; });
              byId("probe-mover").addEventListener("change", () => byId("probe-elsewhere").focus());
              byId("probe-first").addEventListener("input", event => { if (event.target.value) byId("probe-second").focus(); });
              byId("probe-kept-host").addEventListener("change", event => {
                event.currentTarget.innerHTML = event.currentTarget.innerHTML;
                byId("probe-kept-box").focus();
              });
              byId("probe-said").addEventListener("input", event => { byId("probe-saying").textContent = `${event.target.value.length} letters`; });
              byId("probe-shows").addEventListener("change", event => { byId("probe-shown").textContent = event.target.checked ? "More" : ""; });
            }
            """);

        var found = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var probe in new[] { "focus-goes", "focus-opens", "focus-moves", "tick-goes", "tick-sections", "tick-gates", "tick-redrawn", "choose-moves", "type-advances", "kept" })
        {
            found[probe] = await ContextChange.FindAsync(page, $"#probe-{probe}");
            await page.EvaluateAsync("() => { const dialog = document.getElementById('dialog'); if (dialog.open) dialog.close(); document.getElementById('gate').hidden = true; }");
            await ShowAsync(page, "diagnostics");
        }

        var all = string.Join(Environment.NewLine, found.Select(pair => $"{pair.Key}: {string.Join(" / ", pair.Value)}"));
        Assert.StartsWith("focusing button#probe-go: #diagnostics", Assert.ContainsSingle(found["focus-goes"]), all);
        Assert.Contains("=> #jobs", found["focus-goes"][0], StringComparison.Ordinal, all);
        Assert.StartsWith("focusing input#probe-opener: ", Assert.ContainsSingle(found["focus-opens"]), all);
        Assert.Contains("| dialog: Probe |", found["focus-opens"][0], StringComparison.Ordinal, all);
        Assert.AreEqual("focusing input#probe-skipper: focus on button#probe-skipped", Assert.ContainsSingle(found["focus-moves"]), all);
        Assert.StartsWith("changing input#probe-leaver by Space: ", Assert.ContainsSingle(found["tick-goes"]), all);
        Assert.Contains("=> #jobs", found["tick-goes"][0], StringComparison.Ordinal, all);
        Assert.StartsWith("changing input#probe-sectioner by Space: ", Assert.ContainsSingle(found["tick-sections"]), all);
        Assert.Contains("=> #diagnostics | no dialog | section: schedule |", found["tick-sections"][0], StringComparison.Ordinal, all);
        Assert.StartsWith("changing input#probe-gater by Space: ", Assert.ContainsSingle(found["tick-gates"]), all);
        Assert.Contains("| gate: ", found["tick-gates"][0], StringComparison.Ordinal, all);
        Assert.AreEqual("changing input#probe-redrawn by Space: focus on nothing", Assert.ContainsSingle(found["tick-redrawn"]), all);
        Assert.AreEqual("changing select#probe-mover by ArrowDown: focus on button#probe-elsewhere", Assert.ContainsSingle(found["choose-moves"]), all);
        Assert.AreEqual("changing input#probe-first by 7: focus on input#probe-second", Assert.ContainsSingle(found["type-advances"]), all);
        Assert.IsEmpty(found["kept"], all);
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_ChangeNothingAsAControlIsFocusedOrChanged()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var changed = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            await SettleAsync(page);
            changed.AddRange((await ContextChange.FindAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                changed.AddRange((await ContextChange.FindAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(changed, string.Join(Environment.NewLine, changed.Distinct()));
    }

    [TestMethod]
    public async Task AnExistingSet_ChangesNothingAsAControlIsFocusedOrChanged_InEverySection()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");

        var changed = new List<string>();
        foreach (var section in new[] { "name", "schedule", "locations", "exclusions", "destinations", "retention", "other" })
        {
            await CloseAsync(page);
            await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
            await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
            changed.AddRange((await ContextChange.FindAsync(page)).Select(found => $"summary: {found}"));
            await page.ClickAsync($"#dialog [data-action=\"sec-{section}\"]");
            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
            await SettleAsync(page);
            changed.AddRange((await ContextChange.FindAsync(page)).Select(found => $"{section}: {found}"));
        }

        Assert.IsEmpty(changed, string.Join(Environment.NewLine, changed.Distinct()));
    }

    [TestMethod]
    public async Task TheNewSetWizard_ChangesNothingAsAControlIsFocusedOrChanged_AtEveryStep()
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
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            var found = await ContextChange.FindAsync(page);
            Assert.IsEmpty(found, $"{section}: {string.Join(Environment.NewLine, found)}");
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }
    }

    [TestMethod]
    public async Task TheRestoreWizard_ChangesNothingAsAControlIsFocusedOrChanged_AtEveryStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        async Task JudgeAsync(string step)
        {
            var found = await ContextChange.FindAsync(page);
            Assert.IsEmpty(found, $"{step}: {string.Join(Environment.NewLine, found)}");
        }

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
    }

    [TestMethod]
    public async Task TheFolderPicker_ChangesNothingAsAControlIsFocusedOrChanged()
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

        var changed = await ContextChange.FindAsync(page);
        Assert.IsEmpty(changed, string.Join(Environment.NewLine, changed));
    }

    [TestMethod]
    public async Task SigningIn_ChangesNothingAsAControlIsFocusedOrChanged()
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
        await Expect(page.Locator("#signin h2")).ToHaveTextAsync("Sign in");

        var changed = await ContextChange.FindAsync(page);
        Assert.IsEmpty(changed, string.Join(Environment.NewLine, changed));
    }

    [TestMethod]
    public async Task SettingUp_AndCreatingTheFirstAccount_ChangeNothingAsAControlIsFocusedOrChanged()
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
        async Task JudgeAsync(string screen)
        {
            var found = await ContextChange.FindAsync(page);
            Assert.IsEmpty(found, $"{screen}: {string.Join(Environment.NewLine, found)}");
        }

        await JudgeAsync("welcome");

        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
        await JudgeAsync("passphrase");

        await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
        await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
        await page.ClickAsync("[data-action=\"setup-finish\"]");
        await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
        await JudgeAsync("first account");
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
