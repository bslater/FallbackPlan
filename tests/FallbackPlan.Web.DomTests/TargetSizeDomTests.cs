using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The fifth rule of NFR-UX-001's automated audit, WCAG 2.2's target size
/// (2.5.8): everything in the console a pointer acts on is at least 24 by 24
/// CSS pixels, or has room around it, so that a circle 24 pixels across centred
/// on it touches no other target (ADR-0036 Amendment 5). Each view is judged
/// with something in it, and so is every step of the new-set wizard, an
/// existing set's settings and schedule, the passphrase a snapshot's listing
/// asks for, the listing and the path back up, the folder picker, and the
/// restore wizard from its passphrase to its result (ADR-0036 Amendment 46).
/// The check is shown to find a small target crowded by a large one and two
/// small targets crowding each other, and to pass a target of the least size, a
/// small one with room around it, a link in a sentence, a disabled control and
/// one behind an open modal dialog. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TargetSizeDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_GivesWhatAPointerActsOn_RoomToBeHit()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var crowded = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            crowded.AddRange(await JudgeAsync(page, view));
        }

        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task TheNewSetWizard_GivesWhatAPointerActsOn_RoomToBeHit_AtEveryStep()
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
        var crowded = new List<string>();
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
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            crowded.AddRange(await JudgeAsync(page, section));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task TheRestoreWizard_GivesWhatAPointerActsOn_RoomToBeHit_AtEveryScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var crowded = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen => crowded.AddRange(await JudgeAsync(page, screen)));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task AnExistingSetsSettings_AndSchedule_GiveWhatAPointerActsOn_RoomToBeHit()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        var crowded = (await JudgeAsync(page, "settings")).ToList();

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        crowded.AddRange(await JudgeAsync(page, "schedule"));

        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task ASnapshotsListing_AndThePassphraseItAsksFor_GiveWhatAPointerActsOn_RoomToBeHit()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#snapshots'");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await Expect(page.Locator("#gate-passphrase")).ToBeVisibleAsync();
        var crowded = (await JudgeAsync(page, "passphrase")).ToList();

        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("notes.txt");
        crowded.AddRange(await JudgeAsync(page, "listing"));

        await dialog.Locator("[data-action=\"browse-to\"][data-path=\"photos\"]").ClickAsync();
        await Expect(dialog).ToContainTextAsync("beach.jpg");
        crowded.AddRange(await JudgeAsync(page, "folder"));

        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task TheFolderPicker_GivesWhatAPointerActsOn_RoomToBeHit()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        var crowded = (await JudgeAsync(page, "picker")).ToList();

        await picker.Locator("[data-action=\"picker-to\"][data-path=\"/data\"]").ClickAsync();
        await Expect(picker).ToContainTextAsync("docs");
        crowded.AddRange(await JudgeAsync(page, "picker folder"));

        Assert.IsEmpty(crowded, string.Join(Environment.NewLine, crowded));
    }

    [TestMethod]
    public async Task TheCheck_FindsATargetTooSmallToHit_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#diagnostics'");
        await Expect(Controls(page, "diagnostics")).ToBeVisibleAsync();

        // Each sample has a place of its own, set out by absolute position in a
        // box below the page, outside every view the page re-renders as it
        // polls, and styled through the object model, as the page's policy
        // refuses style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const button = (id, left, top, width, height) => {
                const element = document.createElement("button");
                element.id = id;
                element.type = "button";
                element.setAttribute("aria-label", id);
                Object.assign(element.style, {
                  position: "absolute", left: `${left}px`, top: `${top}px`, width: `${width}px`, height: `${height}px`,
                  padding: "0", border: "0", margin: "0", minWidth: "0", minHeight: "0", boxSizing: "border-box",
                });
                return element;
              };
              const link = (id, text) => {
                const element = document.createElement("a");
                element.id = id;
                element.href = "#diagnostics";
                element.textContent = text;
                return element;
              };
              const line = (top, ...parts) => {
                const element = document.createElement("p");
                Object.assign(element.style, { position: "absolute", left: "0", top: `${top}px`, margin: "0", fontSize: "13px" });
                element.append(...parts);
                return element;
              };
              const mark = id => {
                const element = document.createElement("input");
                element.id = id;
                element.type = "checkbox";
                element.setAttribute("aria-label", id);
                Object.assign(element.style, { width: "15px", height: "15px", margin: "0" });
                return element;
              };
              const square = id => {
                const element = document.createElement("button");
                element.id = id;
                element.type = "button";
                element.setAttribute("aria-label", id);
                Object.assign(element.style, { width: "16px", height: "16px", padding: "0", border: "0", margin: "0", minWidth: "0", minHeight: "0" });
                return element;
              };
              const row = (top, ...parts) => {
                const element = document.createElement("div");
                Object.assign(element.style, { position: "absolute", left: "0", top: `${top}px`, display: "flex", alignItems: "center", fontSize: "13px" });
                element.append(...parts);
                return element;
              };
              const probes = document.createElement("div");
              probes.id = "probes";
              Object.assign(probes.style, { position: "relative", height: "600px", width: "600px", marginTop: "60px" });
              const disabled = button("probe-disabled-near", 300, 0, 40, 40);
              disabled.disabled = true;
              const hidden = button("probe-hidden-crowded", 400, 0, 16, 16);
              hidden.style.visibility = "hidden";
              const action = document.createElement("span");
              action.id = "probe-action-crowded";
              action.dataset.action = "probe";
              Object.assign(action.style, { position: "absolute", left: "200px", top: "100px", width: "16px", height: "16px" });
              const holder = document.createElement("div");
              holder.id = "probe-holder";
              holder.dataset.action = "probe";
              Object.assign(holder.style, { position: "absolute", left: "300px", top: "100px", width: "40px", height: "40px" });
              holder.append(button("probe-held", 12, 12, 16, 16));
              const small = (id, text) => {
                const element = link(id, text);
                element.style.fontSize = "9px";
                return element;
              };
              probes.append(
                // 24 by 24, touching a large neighbour: passes by its size.
                button("probe-least", 0, 0, 24, 24),
                button("probe-least-neighbour", 24, 0, 40, 40),
                // 16 by 16, its centre 12 from a large neighbour: passes by its room.
                button("probe-small-alone", 100, 0, 16, 16),
                button("probe-small-alone-neighbour", 120, 0, 40, 40),
                // 16 by 16, its centre 10 from a large neighbour: too close.
                button("probe-small-crowded", 200, 0, 16, 16),
                button("probe-crowding", 218, 0, 40, 40),
                // 16 by 16 beside a disabled control, which is no target.
                button("probe-small-by-disabled", 284, 0, 16, 16),
                disabled,
                // Hidden until a pointer shows it, and too close when it does.
                hidden,
                button("probe-hidden-crowding", 418, 0, 40, 40),
                // Wide but short, its centre 10 from a large neighbour below.
                button("probe-short-crowded", 480, 0, 40, 16),
                button("probe-short-crowding", 480, 18, 40, 40),
                // Laid over part of a large neighbour, its centre inside it.
                button("probe-overlapping", 540, 0, 16, 16),
                button("probe-overlapped", 530, 0, 40, 40),
                // Two 16 by 16, centres 20 apart: each clear of the other's box,
                // but each circle reaches into the other's.
                button("probe-pair-left", 0, 100, 16, 16),
                button("probe-pair-right", 20, 100, 16, 16),
                // Two 16 by 16, centres 24 apart: the circles only touch.
                button("probe-pair-apart-left", 100, 100, 16, 16),
                button("probe-pair-apart-right", 124, 100, 16, 16),
                // An element the console acts on when clicked, though no control.
                action,
                button("probe-action-crowding", 218, 100, 40, 40),
                // A button held by a larger target, and clear of everything else.
                holder,
                // Nothing a pointer could hit, beside that larger target.
                button("probe-no-size", 345, 100, 0, 0),
                // Links in a sentence, which its words' line sets the height of.
                line(200, "See notes ", link("probe-note-1", "1"), ",", link("probe-note-2", "2"), " in the record."),
                // A path's parts under its label: a mark between them is not a
                // word, the parts' own names are not words beside them, and the
                // label is on a line of its own.
                line(300, "The record's path:", document.createElement("br"), small("probe-path-a", "ab"), "/", small("probe-path-b", "cd")),
                // Fields among words, which the words' line does not size.
                line(400, "Keep ", mark("probe-field-in-words"), mark("probe-field-in-words-too"), " in the record."),
                // Buttons a flex row lays out beside words.
                row(500, square("probe-flex"), square("probe-flex-too"), "Include these folders"));
              document.body.append(probes);
            }
            """);

        static List<string> Probes(IEnumerable<string> found) =>
            [.. found.Where(line => line.Split(" | ")[1].Contains("#probe", StringComparison.Ordinal))];

        var crowded = Probes(await TargetSize.TooSmallAsync(page));
        string Of(string id) => Assert.ContainsSingle(crowded.Where(line => line.Contains($"#{id} | ", StringComparison.Ordinal)));
        Assert.HasCount(13, crowded, string.Join(Environment.NewLine, crowded));
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-crowding within 10.0 of its centre", Of("probe-small-crowded"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-hidden-crowding within 10.0 of its centre", Of("probe-hidden-crowded"), StringComparison.Ordinal);
        Assert.StartsWith("40.0×16.0, div#probes > button#probe-short-crowding within 10.0 of its centre", Of("probe-short-crowded"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-overlapped within 0.0 of its centre", Of("probe-overlapping"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-action-crowding within 10.0 of its centre", Of("probe-action-crowded"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-pair-right within 8.0 of its centre", Of("probe-pair-left"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > button#probe-pair-left within 8.0 of its centre", Of("probe-pair-right"), StringComparison.Ordinal);
        Assert.Contains("a#probe-path-b within", Of("probe-path-a"), StringComparison.Ordinal);
        Assert.Contains("a#probe-path-a within", Of("probe-path-b"), StringComparison.Ordinal);
        Assert.StartsWith("15.0×15.0, div#probes > p > input#probe-field-in-words-too within 3.0", Of("probe-field-in-words"), StringComparison.Ordinal);
        Assert.StartsWith("15.0×15.0, div#probes > p > input#probe-field-in-words within 3.0", Of("probe-field-in-words-too"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > div > button#probe-flex-too within 4.0", Of("probe-flex"), StringComparison.Ordinal);
        Assert.StartsWith("16.0×16.0, div#probes > div > button#probe-flex within 4.0", Of("probe-flex-too"), StringComparison.Ordinal);

        // While a modal dialog is open, only what it holds is judged.
        await page.EvaluateAsync(
            """
            () => {
              const dialog = document.createElement("dialog");
              const crowd = id => {
                const element = document.createElement("button");
                element.id = id;
                element.type = "button";
                element.setAttribute("aria-label", id);
                Object.assign(element.style, { width: "16px", height: "16px", padding: "0", border: "0", margin: "0", minWidth: "0", minHeight: "0" });
                return element;
              };
              dialog.append(crowd("probe-in-modal"), crowd("probe-in-modal-too"));
              document.body.append(dialog);
              dialog.showModal();
            }
            """);
        var modal = Probes(await TargetSize.TooSmallAsync(page));
        Assert.HasCount(2, modal, string.Join(Environment.NewLine, modal));
        Assert.IsTrue(modal.All(line => line.Contains("#probe-in-modal", StringComparison.Ordinal)), string.Join(Environment.NewLine, modal));
    }

    /// <summary>Every target <paramref name="state"/> shows that is too small to hit.</summary>
    private static async Task<IEnumerable<string>> JudgeAsync(IPage page, string state) =>
        (await TargetSize.TooSmallAsync(page)).Select(found => $"{state}: {found}");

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
        InstallationOwner.Sees(command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", now, null, "independent", "verified"),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? [Wire.Set()]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand { Path: "photos" } => new DirectoryResult(
                "photos", [new DirectoryEntryDescriptor("beach.jpg", "file", 2048, now, "same")]),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ]),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], []),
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
                [new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        "Service listening on the local binding"),
                ],
                NextSequence: 2,
                Dropped: false),
            _ => new AcknowledgedResult(),
        });
}
