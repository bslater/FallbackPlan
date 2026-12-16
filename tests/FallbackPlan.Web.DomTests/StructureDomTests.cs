using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The fifteenth rule of NFR-UX-001's automated audit, WCAG 2.2's info and
/// relationships (1.3.1): each radio button the console shows sits with the
/// others of its name in a group that is named, by the words the console
/// shows above it where it shows any, and each label the console shows
/// labels a control (ADR-0036 Amendment 19). The words that title a part of
/// a dialog are a heading, not a label of nothing. Every view is visited,
/// every dialog the views open, a set's settings, every step of the new-set
/// wizard and the restore wizard's source and target steps. The check is
/// shown to find a radio button in no group, one in a group with no name,
/// buttons of one name split between groups and a label of nothing, and to
/// pass over a group named by its legend, a label of what it holds and
/// whatever an open modal dialog stands over.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class StructureDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsAChoiceUngrouped_InANamelessGroup_OrSplit_AndALabelOfNothing_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "diagnostics");
        var before = await Structure.UnsaidAsync(page);
        Assert.IsEmpty(before, string.Join(Environment.NewLine, before));

        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div id="probes">
                <label><input type="radio" name="probe-loose" value="a"> loose a</label>
                <div role="radiogroup"><label><input type="radio" name="probe-nameless" value="a"> nameless a</label></div>
                <div role="radiogroup" aria-label="first half"><label><input type="radio" name="probe-split" value="a"> split a</label></div>
                <div role="radiogroup" aria-label="second half"><label><input type="radio" name="probe-split" value="b"> split b</label></div>
                <fieldset><legend>Kept</legend>
                  <label><input type="radio" name="probe-kept" value="a"> kept a</label>
                  <label><input type="radio" name="probe-kept" value="b"> kept b</label></fieldset>
                <div aria-hidden="true"><label><input type="radio" name="probe-hidden" value="a"> hidden a</label></div>
                <label class="field">probe title</label>
                <label for="probe-nowhere">probe pointing nowhere</label>
                <label>probe holding <input type="text" id="probe-held"></label>
                <label for="probe-held">probe pointing</label>
              </div>`)
            """);

        var found = (await Structure.UnsaidAsync(page)).Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, found);
        Assert.StartsWith("choice in no group | ", Assert.ContainsSingle(found.Where(line => line.Contains("probe-loose", StringComparison.Ordinal))), all);
        Assert.StartsWith("choice in a group with no name | ", Assert.ContainsSingle(found.Where(line => line.Contains("probe-nameless", StringComparison.Ordinal))), all);
        Assert.StartsWith("choices split between 2 groups | ", Assert.ContainsSingle(found.Where(line => line.Contains("probe-split", StringComparison.Ordinal))), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "label of nothing | \"probe title\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "label of nothing | \"probe pointing nowhere\" for=\"probe-nowhere\""), all);
        Assert.HasCount(5, found, all);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<label>a field <input type="text"></label>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await Structure.UnsaidAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task EveryView_AndEveryDialogTheViewsOpen_GroupItsChoices_AndLabelWhatTheyLabel()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var unsaid = new List<string>();
        var opened = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            unsaid.AddRange((await Structure.UnsaidAsync(page)).Select(found => $"{view}: {found}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                unsaid.AddRange((await Structure.UnsaidAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid.Distinct()));
    }

    [TestMethod]
    public async Task ASetsSettings_GroupTheirChoices_AndLabelWhatTheyLabel_InEverySection()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await page.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");

        var unsaid = new List<string>((await Structure.UnsaidAsync(page)).Select(found => $"summary: {found}"));
        var sections = await page.Locator("#dialog [data-action^=\"sec-\"]").EvaluateAllAsync<string[]>(
            "controls => [...new Set(controls.map(control => control.dataset.action))]"
            + ".filter(action => !['sec-save', 'sec-cancel'].includes(action))");
        Assert.Contains("sec-schedule", sections);
        foreach (var section in sections)
        {
            await page.ClickAsync($"#dialog [data-action=\"{section}\"]");
            await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", section["sec-".Length..]);
            unsaid.AddRange((await Structure.UnsaidAsync(page)).Select(found => $"{section}: {found}"));
            await page.ClickAsync("#dialog [data-action=\"sec-cancel\"]");
            await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        }

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));

        // Each group is named by the words shown over it, or for what it
        // chooses where nothing is shown over it.
        await page.ClickAsync("#dialog [data-action=\"sec-schedule\"]");
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "When to back up", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Full walk", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);
    }

    [TestMethod]
    public async Task TheNewSetWizard_GroupsItsChoices_AndLabelsWhatItLabels_AtEveryStep()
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
        var unsaid = new List<string>();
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

            unsaid.AddRange((await Structure.UnsaidAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));

        // The last step's parts are titled by headings a screen reader can
        // move between, and its choices are grouped by what they choose.
        foreach (var title in new[] { "Schedule", "Priority", "Storage shape", "Online-only files", "Volume snapshot" })
        {
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = title, Exact = true })).ToBeVisibleAsync();
        }

        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "When to back up", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Full walk", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);

        // A heading over a part is drawn as the label over a field is.
        var drawn = await page.Locator("#set-editor .field").EvaluateAllAsync<string[]>(
            "titles => titles.map(title => { const style = getComputedStyle(title); "
            + "return `${title.tagName.toLowerCase()} ${style.fontSize} ${style.fontWeight}`; })");
        Assert.HasCount(6, drawn);
        Assert.IsTrue(drawn.All(title => title == "h4 12.5px 600"), string.Join(Environment.NewLine, drawn));
    }

    [TestMethod]
    public async Task TheRestoreWizard_GroupsItsChoices_AndLabelsWhatItLabels_AtItsSourceAndTarget()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        await page.ClickAsync("#view-snapshots [data-action=\"restore\"] >> nth=0");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        var unsaid = new List<string>((await Structure.UnsaidAsync(page)).Select(found => $"source: {found}"));
        await Expect(page.GetByRole(AriaRole.Radiogroup, new() { Name = "Source", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(2);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-output")).ToBeVisibleAsync();
        unsaid.AddRange((await Structure.UnsaidAsync(page)).Select(found => $"target: {found}"));
        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
        await Expect(page.GetByRole(AriaRole.Group, new() { Name = "Where the files land", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(2);
        await Expect(page.GetByRole(AriaRole.Radiogroup, new() { Name = "If a file already exists there", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(2);
    }

    [TestMethod]
    public async Task TheVerifyAndInviteChoices_AreNamedByTheWordsOverThem()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "maintenance");
        await Expect(page.GetByRole(AriaRole.Radiogroup, new() { Name = "Depth", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);

        await ShowAsync(page, "config");
        await page.ClickAsync("[data-action=\"invite-open\"]");
        await Expect(page.GetByRole(AriaRole.Radiogroup, new() { Name = "Their role", Exact = true })
            .GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);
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
