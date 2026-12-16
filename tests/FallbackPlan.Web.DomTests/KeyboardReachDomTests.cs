using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The fourth rule of NFR-UX-001's automated audit, WCAG 2.2's keyboard
/// criterion (2.1.1): whatever a click does in the console, a keyboard can do
/// too (ADR-0036 Amendment 4). Every element the console acts on when clicked
/// is a control a keyboard reaches; a row that acts on a click holds a control
/// that does the same; a control hidden until its row is hovered is shown
/// when focus comes to the row. The views draw again as the service's answers
/// arrive, every few seconds, and a keyboard keeps its place through it. Each
/// journey a keyboard could not make is made here from the keyboard alone:
/// a run's details, a snapshot's folders and the path back up, and the folder
/// picker. The check is shown to find a link with nowhere to go, an element
/// that is no control, a control taken out of the tab order, a row with
/// nothing to reach and a control shown only to a hovering pointer, and to
/// pass the controls and rows that are reached. This does not establish
/// NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class KeyboardReachDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_ActsOnlyThroughControlsAKeyboardReaches()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var unreached = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            unreached.AddRange((await KeyboardReach.UnreachedAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(unreached, string.Join(Environment.NewLine, unreached));
    }

    [TestMethod]
    public async Task ARunsDetails_OpenFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#jobs'");

        var details = page.Locator("#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]");
        await Expect(details).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, details);
        await page.Keyboard.PressAsync("Enter");

        await Expect(page.GetByRole(AriaRole.Dialog)).ToContainTextAsync("what this run did");
    }

    [TestMethod]
    public async Task AKeyboard_KeepsItsPlace_WhenAViewDrawsAgain()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        // The overview and the jobs view draw again with every answer about
        // jobs, which the console asks for every three seconds.
        foreach (var (view, target) in new[]
        {
            ("overview", "#view-overview [data-action=\"sync\"][data-set=\"docs\"]"),
            ("jobs", "#view-jobs [data-action=\"job-details\"][data-job=\"job-0\"]"),
        })
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            var control = page.Locator(target);
            await Expect(control).ToBeVisibleAsync();
            await KeyboardReach.TabToAsync(page, control);

            await page.EvaluateAsync("() => { window.focusedBefore = document.activeElement; }");
            await page.WaitForFunctionAsync("() => !window.focusedBefore.isConnected", null, new() { Timeout = 10_000 });
            Assert.IsTrue(
                await control.EvaluateAsync<bool>("element => element === document.activeElement"),
                $"{view}: focus was on {await page.EvaluateAsync<string>("() => document.activeElement.outerHTML.slice(0, 120)")}");
        }
    }

    [TestMethod]
    public async Task ASnapshotsFolders_AndThePathBackUp_AreWalkedFromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#snapshots'");

        var browse = page.Locator("#view-snapshots [data-action=\"browse\"]").First;
        await Expect(browse).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, browse);
        await page.Keyboard.PressAsync("Enter");
        var passphrase = page.Locator("#gate-passphrase");
        await Expect(passphrase).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, passphrase);
        await page.Keyboard.TypeAsync(Wire.Passphrase);
        await KeyboardReach.TabToAsync(page, page.Locator("[data-action=\"gate-unlock\"]"));
        await page.Keyboard.PressAsync("Enter");

        var dialog = page.Locator("#dialog");
        await Expect(dialog).ToContainTextAsync("notes.txt");
        var unreached = (await KeyboardReach.UnreachedAsync(page)).ToList();

        var photos = dialog.Locator("[data-action=\"browse-to\"][data-path=\"photos\"]");
        await Expect(photos).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, photos);
        await page.Keyboard.PressAsync("Enter");
        await Expect(dialog).ToContainTextAsync("beach.jpg");
        unreached.AddRange(await KeyboardReach.UnreachedAsync(page));

        var root = dialog.Locator(".crumbs [data-action=\"browse-to\"][data-path=\"\"]");
        await Expect(root).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, root);
        await page.Keyboard.PressAsync("Enter");
        await Expect(dialog).ToContainTextAsync("notes.txt");

        Assert.IsEmpty(unreached, string.Join(Environment.NewLine, unreached));
    }

    [TestMethod]
    public async Task TheFolderPicker_IsWalkedAndChosenFrom_FromTheKeyboard()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");

        var add = page.Locator("[data-action=\"dest-add-local\"]");
        await Expect(add).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, add);
        await page.Keyboard.PressAsync("Enter");
        var browse = page.Locator("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await Expect(browse).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, browse);
        await page.Keyboard.PressAsync("Enter");

        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        var unreached = (await KeyboardReach.UnreachedAsync(page)).ToList();

        var data = picker.Locator("[data-action=\"picker-to\"][data-path=\"/data\"]");
        await Expect(data).ToBeVisibleAsync();
        await KeyboardReach.TabToAsync(page, data);
        await page.Keyboard.PressAsync("Enter");
        await Expect(picker).ToContainTextAsync("docs");
        unreached.AddRange(await KeyboardReach.UnreachedAsync(page));

        await KeyboardReach.TabToAsync(page, picker.Locator("[data-action=\"picker-choose\"][data-path=\"/data/docs\"]"));
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#dest-path")).ToHaveValueAsync("/data/docs");

        Assert.IsEmpty(unreached, string.Join(Environment.NewLine, unreached));
    }

    [TestMethod]
    public async Task TheCheck_FindsWhatAKeyboardCannotReach_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#diagnostics'");
        await Expect(Controls(page, "diagnostics")).ToBeVisibleAsync();

        // The samples sit outside every view, which the page re-renders as it
        // polls; the styles for a hovered or a focused row are a sheet the page
        // adopts, as its policy refuses style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const make = (tag, id, attributes, text) => {
                const element = document.createElement(tag);
                if (id) element.id = id;
                for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
                element.textContent = text ?? id ?? "";
                return element;
              };
              const button = (id, attributes) => make("button", id, { type: "button", "data-action": "probe", ...attributes });
              const row = (id, attributes, ...inside) => {
                const element = make("div", id, attributes, "");
                element.append(make("span", null, {}, id), ...inside);
                return element;
              };
              const probes = make("div", "probes", {}, "");
              probes.append(
                make("a", "probe-no-href", { "data-action": "probe" }),
                make("span", "probe-span", { "data-action": "probe" }),
                button("probe-button", {}),
                button("probe-untabbable", { tabindex: "-1" }),
                button("probe-disabled", { disabled: "" }),
                make("a", "probe-link", { href: "#diagnostics", "data-action": "probe" }),
                row("probe-row-bare", { "data-action-row": "probe-open", "data-key": "1" }),
                row("probe-row-reached", { "data-action-row": "probe-open", "data-key": "2" },
                  button(null, { "data-action": "probe-open", "data-key": "2" })),
                row("probe-row-other", { "data-action-row": "probe-open", "data-key": "3" },
                  button(null, { "data-action": "probe-open", "data-key": "4" })),
                row("probe-hover", { class: "probe-hover" },
                  button(null, { "data-action": "probe-beside" }),
                  button("probe-hover-only", { class: "reveal" })),
                row("probe-focus", { class: "probe-focus" },
                  button(null, { "data-action": "probe-beside" }),
                  button("probe-focus-shown", { class: "reveal" })));
              document.body.append(probes);
              const sheet = new CSSStyleSheet();
              sheet.replaceSync(
                ".probe-hover .reveal, .probe-focus .reveal { visibility: hidden; }" +
                ".probe-hover:hover .reveal, .probe-focus:hover .reveal, .probe-focus:focus-within .reveal { visibility: visible; }");
              document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
            }
            """);

        static List<string> Probes(IEnumerable<string> found) =>
            [.. found.Where(line => line.Contains("#probe", StringComparison.Ordinal))];

        var unreached = Probes(await KeyboardReach.UnreachedAsync(page));
        string Of(string id) => Assert.ContainsSingle(unreached.Where(
            line => line.Contains($"#{id} ", StringComparison.Ordinal) || line.Contains($"#{id}.", StringComparison.Ordinal)));
        Assert.HasCount(6, unreached, string.Join(Environment.NewLine, unreached));
        Assert.StartsWith("no keyboard reaches it", Of("probe-no-href"), StringComparison.Ordinal);
        Assert.StartsWith("no keyboard reaches it", Of("probe-span"), StringComparison.Ordinal);
        Assert.StartsWith("no keyboard reaches it", Of("probe-untabbable"), StringComparison.Ordinal);
        Assert.StartsWith("acts only on a click", Of("probe-row-bare"), StringComparison.Ordinal);
        Assert.StartsWith("acts only on a click", Of("probe-row-other"), StringComparison.Ordinal);
        Assert.StartsWith("shown only to a pointer", Of("probe-hover-only"), StringComparison.Ordinal);

        // While a modal dialog is open, only what it holds can be reached.
        await page.EvaluateAsync(
            """
            () => {
              const dialog = document.createElement("dialog");
              const inside = document.createElement("span");
              inside.id = "probe-in-modal";
              inside.dataset.action = "probe";
              inside.textContent = "in the dialog";
              dialog.append(inside);
              document.body.append(dialog);
              dialog.showModal();
            }
            """);
        var modal = Probes(await KeyboardReach.UnreachedAsync(page));
        Assert.Contains("#probe-in-modal", Assert.ContainsSingle(modal, string.Join(Environment.NewLine, modal)), StringComparison.Ordinal);
    }

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    /// <summary>The first control a view shows, once it has rendered.</summary>
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

    private static Func<ServiceCommand, ServiceResult> Service(ulong now) =>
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
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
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
