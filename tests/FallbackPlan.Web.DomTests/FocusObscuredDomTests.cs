using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The sixth rule of NFR-UX-001's automated audit, WCAG 2.2's focus not
/// obscured (2.4.11): wherever a keyboard moves focus in the console, some of
/// what it lands on can be seen, and is not entirely hidden behind the top bar,
/// the banner that says the service stopped answering, or the heading the
/// folder picker keeps in place (ADR-0036 Amendment 6). Focus is walked by
/// Tab and by Shift and Tab through every view in a window short enough that
/// each scrolls, with the banner and without it, and through the folder
/// picker's list. A warning raised again while it shows is shown once and
/// counts the times it came, rather than stacking a copy over the page each
/// time. A control with focus that a
/// toast then arrives over is moved just clear of it, and one scrolled out of
/// view is left where it is (ADR-0036 Amendment 27). The
/// check is shown to find a control entirely covered, one kept outside the
/// window and rows scrolled up under a heading that stays put, and to pass a
/// control covered but for a fifth of it, one whose own content is what is hit
/// and one with no size. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FocusObscuredDomTests
{
    private const int Width = 1280;

    private const int Height = 420;

    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EveryView_ShowsWhereFocusIs_WithNothingLaidOverIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);

        var hidden = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            hidden.AddRange((await FocusObscured.HiddenAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(hidden, string.Join(Environment.NewLine, hidden));
    }

    [TestMethod]
    public async Task EveryView_ShowsWhereFocusIs_UnderTheBannerSayingTheServiceStoppedAnswering()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        var shown = new Dictionary<string, bool>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }
        }

        harness.Clients.Unreachable = true;
        await Expect(page.Locator("body")).ToHaveClassAsync(new Regex("\\bstale\\b"));
        await Expect(page.Locator("#stale-banner")).ToBeVisibleAsync();

        var hidden = new List<string>();
        foreach (var view in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(Controls(page, view)).ToBeVisibleAsync();
            if (view == "config")
            {
                await Expect(page.Locator("#svc-cpu-limit")).ToBeVisibleAsync();
            }

            hidden.AddRange((await FocusObscured.HiddenAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(hidden, string.Join(Environment.NewLine, hidden));
    }

    [TestMethod]
    public async Task AToastArrivingOverTheControlWithFocus_MovesTheControlClearOfIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await ShowConfigurationAsync(page);

        // The lowest control in the corner the toasts stand in has focus, just
        // above the foot of the window, where nothing yet covers it.
        Assert.AreEqual(string.Empty, await page.EvaluateAsync<string>(InTheToastsCorner, "lowest"));
        Assert.AreEqual("ok", await FocusObscured.WhereFocusIsAsync(page));

        await RaiseAToastAsync(harness, page);

        Assert.AreEqual("ok", await FocusObscured.WhereFocusIsAsync(page));

        // Moved only as far as it had to be: just clear of the toasts, not to
        // the head of the window.
        var gap = await page.EvaluateAsync<double>(
            "() => document.getElementById('toasts').getBoundingClientRect().top - document.activeElement.getBoundingClientRect().bottom");
        Assert.IsInRange(0, 24, gap);
    }

    [TestMethod]
    [DataRow("above", Height)]
    [DataRow("below", 300)]
    public async Task AToastArriving_LeavesThePageWhereItWas_WhenFocusIsScrolledOutOfView(string where, int height)
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, height);
        var page = await OpenAsync(harness, context);
        await ShowConfigurationAsync(page);

        // A person who scrolls away from the control with focus is left where
        // they scrolled to.
        Assert.AreEqual(string.Empty, await page.EvaluateAsync<string>(InTheToastsCorner, where));
        Assert.StartsWith("out of view", await FocusObscured.WhereFocusIsAsync(page));

        await RaiseAToastAsync(harness, page);

        Assert.StartsWith("out of view", await FocusObscured.WhereFocusIsAsync(page));
    }

    /// <summary>
    /// Opens the configuration view and waits for the drawing its own reading
    /// ends in. The view is drawn first from what the page already holds, and
    /// again once the destinations it asks for come back, which moves every
    /// control below them: a control placed before then is not where it is
    /// measured.
    /// </summary>
    private static async Task ShowConfigurationAsync(IPage page)
    {
        await page.EvaluateAsync("location.hash = '#config'");
        await Expect(page.Locator("#view-config [data-action=\"pair-open\"]")).ToBeVisibleAsync();
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-set\"]").First).ToBeVisibleAsync();
        await Expect(page.Locator("#view-config [data-action=\"cfg-edit-dest\"][data-id=\"dest-7\"]")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => document.documentElement.scrollHeight > innerHeight + 200");
    }

    /// <summary>
    /// Focuses a control drawn in the right-hand corner a toast stands in:
    /// the lowest, scrolled to sit just above the foot of the window; the
    /// highest, with the page scrolled to its foot so the control is above the
    /// window; or the lowest, with the page scrolled to its head so the
    /// control is below the window. Answers why not, if it cannot.
    /// </summary>
    private const string InTheToastsCorner =
        """
        where => {
          const controls = [...document.querySelectorAll("#view-config button, #view-config a[href], #view-config input, #view-config select")]
            .filter(element => element.checkVisibility() && !element.disabled && element.getBoundingClientRect().left > innerWidth - 400);
          const control = where === "above" ? controls.at(0) : controls.at(-1);
          if (!control) return "no control stands where the toasts do";
          control.focus({ preventScroll: true });
          if (document.activeElement !== control) return "the control took no focus";
          if (where === "lowest") window.scrollBy(0, control.getBoundingClientRect().bottom - innerHeight + 24);
          else window.scrollTo(0, where === "above" ? document.documentElement.scrollHeight : 0);
          const box = control.getBoundingClientRect();
          const placed = where === "lowest" ? box.top > innerHeight / 2 && box.bottom < innerHeight
            : where === "above" ? box.bottom < 0 : box.top > innerHeight;
          return placed ? "" : `the control is at ${box.top} to ${box.bottom} of ${innerHeight}, scrolled to ${scrollY}`;
        }
        """;

    /// <summary>
    /// Stops the service answering and asks it for a backup from the
    /// overview's button without moving focus, so its refusal comes up as a
    /// toast while focus stays where it was; then waits until the browser has
    /// drawn the page twice, as a person sees it.
    /// </summary>
    private static async Task RaiseAToastAsync(DomHarness harness, IPage page)
    {
        harness.Clients.Unreachable = true;
        await Expect(page.Locator("body")).ToHaveClassAsync(new Regex("\\bstale\\b"));
        await page.EvaluateAsync("() => document.querySelector('#view-overview [data-action=\"backup\"]').click()");
        await Expect(page.Locator("#toasts .toast")).ToBeVisibleAsync();
        await page.EvaluateAsync("() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))");
    }

    [TestMethod]
    public async Task TheFolderPicker_ShowsWhereFocusIs_WithItsHeadingOverItsList()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#config'");
        await page.ClickAsync("[data-action=\"dest-add-local\"]");
        await page.ClickAsync("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync("folder-29");

        var hidden = await FocusObscured.HiddenAsync(page);
        Assert.IsEmpty(hidden, string.Join(Environment.NewLine, hidden));
    }

    [TestMethod]
    public async Task AWarningThatKeepsComing_IsShownOnce_ForAsLongAsItKeepsComing()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync(Width, Height);
        var page = await OpenAsync(harness, context);
        var sync = page.Locator("#view-overview [data-action=\"sync\"][data-set=\"docs\"]");
        await Expect(sync).ToBeEnabledAsync();

        // The views' own polls answer an unreachable service quietly; only an
        // action someone takes raises the warning, so these clicks are its only
        // showings.
        harness.Clients.Unreachable = true;
        var unreachable = page.Locator("#toasts .toast.warn").Filter(new() { HasText = "Service unreachable" });
        await sync.ClickAsync();
        await Expect(unreachable).ToHaveCountAsync(1);
        await Expect(sync).ToBeEnabledAsync();
        await sync.ClickAsync();
        await Expect(sync).ToBeEnabledAsync();
        await Expect(unreachable).ToHaveCountAsync(1);
        await Expect(unreachable).ToContainTextAsync("(2 times)");
        await sync.ClickAsync();
        await Expect(sync).ToBeEnabledAsync();
        await Expect(unreachable).ToContainTextAsync("(3 times)");
        await Expect(unreachable).ToHaveCountAsync(1);
        await Expect(unreachable.GetByRole(AriaRole.Button, new() { Name = "Dismiss" }))
            .ToHaveAccessibleDescriptionAsync(new Regex(@"^Service unreachable.*\(3 times\)$"));
    }

    [TestMethod]
    public async Task TheCheck_FindsFocusThatCannotBeSeen_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await page.EvaluateAsync("location.hash = '#diagnostics'");
        await Expect(Controls(page, "diagnostics")).ToBeVisibleAsync();

        // The samples sit below every view, which the page re-renders as it
        // polls, and are styled through the object model, as the page's policy
        // refuses style written into markup.
        await page.EvaluateAsync(
            """
            () => {
              const make = (tag, id, style, text) => {
                const element = document.createElement(tag);
                if (id) element.id = id;
                Object.assign(element.style, style);
                if (text !== undefined) element.textContent = text;
                return element;
              };
              const button = (id, style) => {
                const element = make("button", id, { position: "absolute", width: "80px", height: "30px", padding: "0", margin: "0", ...style }, id);
                element.type = "button";
                return element;
              };
              const cover = (id, style) => make("div", id, { position: "absolute", height: "40px", background: "#808080", zIndex: "5", ...style });
              const probes = make("div", "probes", { position: "relative", height: "300px", width: "800px" });
              const inner = button("probe-inner", { left: "400px", top: "0" });
              inner.textContent = "";
              inner.append(make("span", null, { display: "block", width: "100%", height: "100%" }, "probe-inner"));
              const box = make("div", "probe-box", { position: "absolute", left: "0", top: "100px", width: "200px", height: "64px", overflow: "auto" });
              box.append(make("div", "probe-box-head", { position: "sticky", top: "0", height: "32px", background: "#808080" }, "head"));
              for (let n = 1; n <= 4; n++) {
                const row = make("button", `probe-row-${n}`, { display: "block", width: "100%", height: "32px", padding: "0", margin: "0" }, `row ${n}`);
                row.type = "button";
                box.append(row);
              }
              probes.append(
                // Covered entirely: hidden whichever way focus comes.
                button("probe-covered", { left: "0", top: "0" }),
                cover("probe-cover", { left: "0", top: "0", width: "90px" }),
                // Covered but for its last fifth: seen.
                button("probe-mostly-covered", { left: "200px", top: "0" }),
                cover("probe-cover-most", { left: "195px", top: "0", width: "69px" }),
                // Whatever is hit is inside it: seen.
                inner,
                // Nothing a pointer could hit: the focus-visible check's to report.
                button("probe-no-size", { left: "600px", top: "0", width: "0", height: "0", border: "0", overflow: "hidden" }),
                // Kept outside the window by its own position.
                button("probe-away", { position: "fixed", left: "0", top: "-200px" }),
                // A list under a heading that stays put: reached from below, a
                // row stops under the heading.
                box);
              document.body.append(probes);
            }
            """);

        static List<string> Probes(IEnumerable<string> found) =>
            [.. found.Where(line => line.Split(" | ")[^2].Contains("#probe", StringComparison.Ordinal))];

        var hidden = Probes(await FocusObscured.HiddenAsync(page));
        IEnumerable<string> Of(string id) => hidden.Where(line => line.Contains($"#{id} | ", StringComparison.Ordinal));
        Assert.HasCount(2, Of("probe-covered"));
        Assert.IsTrue(Of("probe-covered").All(line => line.Contains("hidden | behind div#probes > div#probe-cover |", StringComparison.Ordinal)), string.Join(Environment.NewLine, hidden));
        Assert.HasCount(2, Of("probe-away"));
        Assert.IsTrue(Of("probe-away").All(line => line.Contains("out of view", StringComparison.Ordinal)), string.Join(Environment.NewLine, hidden));
        var rows = hidden.Where(line => line.Contains("#probe-row-", StringComparison.Ordinal)).ToList();
        Assert.IsNotEmpty(rows, string.Join(Environment.NewLine, hidden));
        Assert.IsTrue(rows.All(line => line.StartsWith("Shift+Tab: hidden | behind div#probes > div#probe-box > div#probe-box-head |", StringComparison.Ordinal)), string.Join(Environment.NewLine, rows));
        Assert.HasCount(4 + rows.Count, hidden, string.Join(Environment.NewLine, hidden));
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
                [.. Enumerable.Range(0, 30).Select(i => Wire.Snapshot(now - ((ulong)i * 60_000), $"snap-{i}"))]),
            ListJobsCommand => new JobsResult(
                [.. Enumerable.Range(0, 30).Select(i => new JobDescriptor(
                    $"job-{i}", Wire.SetId, JobState.Complete, now - ((ulong)(i + 1) * 3_600_000), now - ((ulong)(i + 1) * 3_500_000), null, null))]),
            ListNoticesCommand => new NoticesResult(
                [.. Enumerable.Range(0, 12).Select(i => new NoticeDescriptor($"n-{i}", $"drill-overdue:docs-{i}", "A drill is overdue.", now, null))]),
            ListDestinationsCommand => new DestinationsResult(
                [.. Enumerable.Range(0, 8).Select(i => new DestinationDescriptor($"dest-{i}", $"vault-{i}", "local-path", $"/backups/{i}", null, null))]),
            BrowseFoldersCommand => new FolderListingResult(
                null, null, [.. Enumerable.Range(0, 30).Select(i => new FolderDescriptor($"folder-{i}", $"/folder-{i}", false, false))], []),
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
