using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The ninth rule of NFR-UX-001's automated audit, WCAG 2.2's text spacing
/// (1.4.12): with lines 1.5 times the font size apart, paragraphs followed by
/// twice it, letters 0.12 times it apart and words 0.16 times it, the console
/// loses nothing. No text is cut off or spills out of its box, and nothing
/// but a table in a box of its own needs scrolling across, in every view and
/// the dialogs with the most words in them (ADR-0036 Amendment 9). Nor is
/// anything cut off above or below by a box around it that hides what does
/// not fit, in every dialog the views open and every step of the new-set
/// wizard, at 1 280 and at 320 pixels wide (ADR-0036 Amendment 13), and a
/// box that scrolls up and down shows three of its own lines (ADR-0036
/// Amendment 15). The restore wizard is walked too, at both widths, from its
/// passphrase to its result (ADR-0036 Amendment 46).
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TextSpacingDomTests
{
    internal static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    internal static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task EveryView_LosesNothing_WithItsTextSpacedOut(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context);
        await TextSpacing.ApplyAsync(page);

        var lost = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task TheDialogsMostFullOfWords_LoseNothing_WithTheirTextSpacedOut()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var lost = new List<string>();
        async Task<IPage> SpacedAsync(string view)
        {
            var page = await OpenAsync(harness, context);
            await TextSpacing.ApplyAsync(page);
            await page.EvaluateAsync($"location.hash = '#{view}'");
            return page;
        }

        async Task JudgeAsync(IPage page, string where) =>
            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{where}: {found}"));

        var settings = await SpacedAsync("config");
        await settings.ClickAsync("[data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(settings.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
        await JudgeAsync(settings, "settings");
        await settings.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(settings.Locator("#set-editor")).ToHaveAttributeAsync("data-section", "schedule");
        await JudgeAsync(settings, "schedule");

        var destination = await SpacedAsync("config");
        await destination.ClickAsync("[data-action=\"dest-add-local\"]");
        await JudgeAsync(destination, "destination");
        await destination.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(destination.Locator("#dest-browser")).ToContainTextAsync(".cache");
        await JudgeAsync(destination, "picker");

        var run = await SpacedAsync("jobs");
        await run.ClickAsync("#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]");
        await Expect(run.GetByRole(AriaRole.Dialog)).ToContainTextAsync("what this run did");
        await JudgeAsync(run, "run");

        var listing = await SpacedAsync("snapshots");
        await listing.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await listing.FillAsync("#gate-passphrase", Wire.Passphrase);
        await listing.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(listing.Locator("#dialog")).ToContainTextAsync("notes.txt");
        await JudgeAsync(listing, "listing");

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task EveryDialogTheViewsOpen_LosesNothing_WithItsTextSpacedOut(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context);
        await TextSpacing.ApplyAsync(page);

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
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheNewSetWizard_LosesNothing_AtEveryStep_WithItsTextSpacedOut(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context, expectSet: false);
        await TextSpacing.ApplyAsync(page);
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

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    [DataRow(1280, 800)]
    [DataRow(320, 640)]
    public async Task TheRestoreWizard_LosesNothing_AtEveryScreen_WithItsTextSpacedOut(int width, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync(width, height);
        var page = await OpenAsync(harness, context);
        await TextSpacing.ApplyAsync(page);

        var lost = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{screen}: {found}")));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task TheCheck_SpacesTheTextOut_AndFindsTextThatNoLongerFits_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await TextSpacing.ApplyAsync(page);

        // The samples sit below every view, which the page re-renders as it
        // polls, and are styled through the object model, as the page's policy
        // refuses style written into markup.
        var spacing = await page.EvaluateAsync<double[]>(
            """
            () => {
              const make = (tag, id, style, text) => {
                const element = document.createElement(tag);
                element.id = id;
                Object.assign(element.style, style);
                element.textContent = text;
                return element;
              };
              const words = "words enough to need more than one line in a narrow box, and then some more";
              const probes = make("div", "probes", { width: "300px", fontSize: "16px" }, "");
              probes.append(
                // A box of fixed height its words no longer fit: they spill.
                make("div", "probe-spills", { width: "100px", height: "20px" }, words),
                // Words that reach past the start of the line or the top of the box.
                make("div", "probe-leftward", { width: "60px", direction: "rtl", whiteSpace: "nowrap" }, words),
                make("div", "probe-upward", { width: "100px", height: "20px", display: "flex", flexDirection: "column", justifyContent: "flex-end" }, words),
                // A box that hides what does not fit: its words are cut short.
                make("div", "probe-cut", { width: "60px", overflow: "hidden", whiteSpace: "nowrap" }, words),
                // A box that scrolls its overflow: the reflow check's to judge,
                // and it scrolls across.
                make("div", "probe-scrolls", { width: "100px", overflow: "auto", whiteSpace: "nowrap" }, ""),
                // Words running inline: judged by the box they sit in.
                make("span", "probe-inline", {}, words),
                make("div", "probe-holds-inline", { width: "100px", height: "20px" }, ""),
                // A box whose only words are in a box of its own: judged by that box.
                make("div", "probe-holds-block", { width: "100px", height: "20px" }, ""),
                // Words that fit, one box inside a wide border.
                make("div", "probe-fits", {}, "fits"),
                make("div", "probe-bordered", { width: "100px", border: "10px solid" }, words),
                // Words no one is shown.
                make("div", "probe-hidden", { width: "100px", height: "20px", visibility: "hidden" }, words),
                make("p", "probe-paragraph", {}, "a paragraph"),
                // Words in a box of their own that a box around them cuts off
                // below, or above, without letting them be scrolled to; and the
                // same words in a box that scrolls them and shows three lines.
                make("div", "probe-clips-below", { width: "100px", height: "30px", overflow: "hidden" }, ""),
                make("div", "probe-clips-above", { width: "100px", height: "30px", overflow: "hidden", display: "flex", flexDirection: "column", justifyContent: "flex-end" }, ""),
                make("div", "probe-clips-scrolls", { width: "100px", height: "80px", overflow: "auto" }, ""),
                // Boxes that scroll their words but show fewer than three of
                // their lines: one a little short, one too thin to count as shown.
                make("div", "probe-squeezed", { width: "100px", height: "30px", overflow: "auto" }, words),
                make("div", "probe-sliver", { width: "100px", height: "1px", overflow: "auto" }, words));
              probes.querySelector("#probe-scrolls").append(make("span", "", {}, words));
              probes.querySelector("#probe-holds-inline").append(make("span", "", {}, words));
              probes.querySelector("#probe-holds-block").append(make("div", "", { height: "40px" }, "fits"));
              probes.querySelector("#probe-clips-below").append(make("div", "probe-clipped-below", { flex: "none" }, words));
              probes.querySelector("#probe-clips-above").append(make("div", "probe-clipped-above", { flex: "none" }, words));
              probes.querySelector("#probe-clips-scrolls").append(make("div", "probe-scrolled-to", {}, words));
              document.body.append(probes);
              const style = getComputedStyle(document.getElementById("probe-paragraph"));
              return [style.lineHeight, style.letterSpacing, style.wordSpacing, style.marginBottom].map(parseFloat);
            }
            """);

        var found = await TextSpacing.LostAsync(page);
        var probes = found.Where(line => line.Contains("#probe", StringComparison.Ordinal)).ToList();

        CollectionAssert.AreEqual(new[] { 24.0, 1.92, 2.56, 32.0 }, spacing, "lines 1.5, letters 0.12, words 0.16 and paragraphs 2 times a 16px font");
        Assert.HasCount(10, probes, string.Join(Environment.NewLine, found));
        Assert.StartsWith("spills out of its box | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-spills |", StringComparison.Ordinal))));
        Assert.StartsWith("cut short | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-cut |", StringComparison.Ordinal))));
        Assert.StartsWith("scrolls across | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-scrolls", StringComparison.Ordinal))));
        Assert.StartsWith("spills out of its box | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-holds-inline |", StringComparison.Ordinal))));
        Assert.StartsWith("spills out of its box | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-leftward |", StringComparison.Ordinal))));
        Assert.StartsWith("spills out of its box | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-upward |", StringComparison.Ordinal))));
        Assert.StartsWith("cut off below | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-clipped-below |", StringComparison.Ordinal))));
        Assert.StartsWith("cut off above | ", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-clipped-above |", StringComparison.Ordinal))));
        Assert.StartsWith("shows too little of what it scrolls | 30 high", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-squeezed", StringComparison.Ordinal))));
        Assert.StartsWith("shows too little of what it scrolls | 1 high", Assert.ContainsSingle(probes.Where(line => line.Contains("#probe-sliver", StringComparison.Ordinal))));

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.textContent = "a dialog that fits";
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await TextSpacing.LostAsync(page);
        Assert.IsFalse(behind.Any(line => line.Contains("#probe", StringComparison.Ordinal)), string.Join(Environment.NewLine, behind));
    }

    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    /// <summary>Presses a view's control from the keyboard and answers whether a dialog opened.</summary>
    internal static async Task<bool> OpenFromAsync(IPage page, string view, int index)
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

    internal static async Task CloseAsync(IPage page)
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

    internal static async Task ShowAsync(IPage page, string view)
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

        if (view == "diagnostics")
        {
            // The view is drawn again once the service says where its log's
            // records go; a reading before then never sees that card.
            await Expect(page.Locator("#view-diagnostics").GetByRole(AriaRole.Rowheader, new() { Name = "Durable file", Exact = true }))
                .ToBeVisibleAsync();
        }
    }

    /// <summary>Waits until nothing the page started is still under way.</summary>
    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
    }

    internal static Task<string> NameAsync(ILocator control) =>
        control.EvaluateAsync<string>(
            """
            element => element.tagName.toLowerCase()
              + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
                .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("")
            """);

    internal static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool expectSet = true)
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
    internal static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    internal static Func<ServiceCommand, ServiceResult> Service(ulong now, IReadOnlyList<BackupSetDescriptor>? sets = null) =>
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
