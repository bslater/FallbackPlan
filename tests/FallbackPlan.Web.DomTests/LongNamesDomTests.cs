using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirteenth rule of NFR-UX-001's automated audit: a name or path as
/// long as the console may be given, with nowhere for a line to break, is
/// shown whole. With a set, a destination and the machine named at length,
/// and folders and files named as long as a common file system allows, the
/// console fits a window 320 pixels wide (WCAG 2.2's reflow, 1.4.10) and
/// loses nothing with its text spaced out (its text spacing, 1.4.12) at 320
/// and at 1 280 pixels wide: in every view, every dialog the views open, a
/// set's settings section by section, the new-set wizard step by step, a
/// snapshot's listing and the folder picker a folder deep (ADR-0036
/// Amendment 14), and the restore wizard from its passphrase to its result,
/// through a folder and files named at length (ADR-0036 Amendment 46).
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class LongNamesDomTests
{
    /// <summary>A name of 255 characters, the most a common file system holds, with nowhere to break.</summary>
    private static readonly string Long = string.Concat(Enumerable.Repeat("Quarterlyreport", 17));

    private static readonly string Folder = "/" + Long;

    private static readonly string Nested = Folder + "/" + Long;

    private const string SetName = "Accountsreceivableledgersandeverysupportinginvoiceforeveryclient";

    private const string DestinationName = "Offsiteencrypteddiskkeptinthefireproofsafeatthebranchofficevault";

    private const string MachineName = "workstationonthethirdflooroftheeastwingoftheheadofficebuildings";

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task EveryView_ShowsALongNameOrPathWhole(int width, int height, bool spaced)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced);
        harness.Clients.Client.Emit(new JobProgress(
            "job-1", JobState.Packing, FilesSeen: 90, FilesDone: 90, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 90, BytesStored: 90, TotalFiles: 100, TotalBytes: 100, CurrentFile: Nested + "/" + Long));

        var lost = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            if (view == "jobs")
            {
                await Expect(page.Locator(".job-live .job-file")).ToBeVisibleAsync();
            }

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task EveryDialogTheViewsOpen_ShowsALongNameOrPathWhole(int width, int height, bool spaced)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced);

        var lost = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task ASetsSettings_ShowALongNameOrPathWhole_SectionBySection(int width, int height, bool spaced)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced);
        await ShowAsync(page, "config");
        await page.ClickAsync($"[data-action=\"cfg-edit-set\"][data-name=\"{SetName}\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");

        var lost = (await TextSpacing.LostAsync(page)).Select(found => $"settings: {found}").ToList();
        foreach (var section in new[] { "name", "schedule", "locations", "exclusions", "destinations", "retention", "other" })
        {
            await page.ClickAsync($"[data-action=\"sec-{section}\"]");
            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section);
            if (section == "locations")
            {
                await Expect(page.Locator("#set-editor")).ToContainTextAsync(Long);
            }

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{section}: {found}"));
            await page.ClickAsync("[data-action=\"sec-cancel\"]");
            await Expect(page.Locator("[data-action=\"sec-name\"]")).ToBeVisibleAsync();
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task TheNewSetWizard_ShowsALongNameOrPathWhole_AtEveryStep(int width, int height, bool spaced)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var lost = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", SetName);
                    break;
                case "sources":
                    await Expect(step).ToContainTextAsync(Long);
                    await page.CheckAsync($"input.mark[data-mark-path=\"{Folder}\"]");
                    break;
                case "destinations":
                    await page.CheckAsync($"[data-dest-check=\"{DestinationName}\"]");
                    break;
                default:
                    break;
            }

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task TheRestoreWizard_ShowsALongNameOrPathWhole_AtEveryScreen(int width, int height, bool spaced)
    {
        var tree = new RestoreWizardTree(Long, Long + ".pdf", Long + ".txt", Nested, DestinationName, "Second" + DestinationName);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Service(NowMs), tree);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced);

        var lost = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(
            page,
            async screen => lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{screen}: {found}")),
            tree);

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(320, 640, false)]
    [DataRow(320, 640, true)]
    [DataRow(1280, 800, true)]
    public async Task ASnapshotsListing_AndTheFolderPicker_ShowALongNameOrPathWhole_AFolderDeep(int width, int height, bool spaced)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, spaced);
        var lost = new List<string>();
        async Task JudgeAsync(string where) =>
            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{where}: {found}"));

        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        var dialog = page.Locator("#dialog");
        await Expect(dialog.Locator($"[data-action=\"browse-to\"][data-path=\"{Long}\"]")).ToBeVisibleAsync();
        await JudgeAsync("listing");
        await dialog.Locator($"[data-action=\"browse-to\"][data-path=\"{Long}\"]").ClickAsync();
        await Expect(dialog.Locator($"[data-action=\"browse-to\"][data-path=\"{Long}/{Long}\"]")).ToBeVisibleAsync();
        await JudgeAsync("listing folder");
        await CloseAsync(page);

        await ShowAsync(page, "config");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        var picker = page.Locator("#dest-browser");
        await Expect(picker.Locator($"[data-action=\"picker-to\"][data-path=\"{Folder}\"]")).ToBeVisibleAsync();
        await JudgeAsync("picker");
        await picker.Locator($"[data-action=\"picker-to\"][data-path=\"{Folder}\"]").ClickAsync();
        await Expect(picker.Locator($"[data-action=\"picker-to\"][data-path=\"{Nested}\"]")).ToBeVisibleAsync();
        await JudgeAsync("picker folder");

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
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
                .map(attribute => `[${attribute.name}="${attribute.value.slice(0, 40)}"]`).join("")
            """);

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool spaced, bool expectSet = true)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        if (expectSet)
        {
            await Expect(page.Locator("#view-overview").GetByText(SetName).First).ToBeVisibleAsync();
        }
        else
        {
            await Expect(page.Locator("#theme-toggle")).ToBeVisibleAsync();
        }

        if (spaced)
        {
            await TextSpacing.ApplyAsync(page);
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
                MachineName,
                [
                    new BackupSetStatusDescriptor(
                        SetName, new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                DestinationName, "local-path", "in-sync", now, null, "independent", "verified"),
                        ]),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult(
                sets ?? [new BackupSetDescriptor(Wire.SetId, SetName, Nested, null, [], [$"**/{Long}"], [DestinationName])]),
            ListSnapshotsCommand => new SnapshotsResult(
                [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", SetName, "staging", [Wire.Snapshot(now, "snap-2"), Wire.Snapshot(now - 60_000, "snap-1")], []),
            ListDirectoryCommand { Path: var path } when path == Long => new DirectoryResult(
                Long,
                [
                    new DirectoryEntryDescriptor(Long + ".pdf", "file", 2048, now, "same"),
                    new DirectoryEntryDescriptor(Long, "directory", 0),
                ]),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor(Long + ".txt", "file", 42, now, "changed"),
                    new DirectoryEntryDescriptor(Long, "directory", 0),
                ]),
            BrowseFoldersCommand { Path: var path } when path == Folder => new FolderListingResult(
                Folder, "/", [new FolderDescriptor(Long, Nested, false, false)], []),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor(Long, Folder, false, false), new FolderDescriptor("." + Long, "/." + Long, true, false)],
                []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            ListJobsCommand => new JobsResult(
                [
                    new JobDescriptor("job-0", Wire.SetId, JobState.Complete, now - 3_600_000, now - 3_500_000, null, null),
                    new JobDescriptor("job-1", Wire.SetId, JobState.Packing, now, now, null, null),
                    new JobDescriptor("job-2", Wire.SetId, JobState.FailedPermanent, now - 7_200_000, now - 7_100_000, null, $"Could not read {Nested}"),
                ]),
            ListNoticesCommand => new NoticesResult(
                [new NoticeDescriptor("n-1", $"drill-overdue:{SetName}", $"A file could not be read: {Nested}", now, null)]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", DestinationName, "local-path", Nested, null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string>(), DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        $"Could not read {Nested}"),
                ],
                NextSequence: 2,
                Dropped: false),
            _ => new AcknowledgedResult(),
        });
}
