using System.Collections.Concurrent;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-fourth rule of NFR-UX-001's automated audit holds what the
/// WCAG coverage review found met by construction, so that a change cannot
/// undo it unseen (ADR-0036 Amendment 39): no key pressed on its own does
/// anything (character key shortcuts, 2.1.4); pressing a pointer down acts on
/// nothing, and a press taken away before release is let go (pointer
/// cancellation, 2.5.2); the page listens for no gesture, drag or motion and
/// nothing on it can be dragged (pointer gestures, 2.5.1; dragging
/// movements, 2.5.7); nothing locks or is laid out by the screen's
/// orientation (orientation, 1.3.4); nothing is drawn as an image (images of
/// text, 1.4.5); and the bar is the same, in the same place, on every view
/// (consistent navigation, 3.2.3). This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ByConstructionDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    /// <summary>
    /// The kinds of event the console listens for. A kind not on this list is
    /// a new way of acting on what a person does, to be judged against WCAG
    /// before it joins.
    /// </summary>
    private static readonly HashSet<string> Judged =
        ["click", "change", "input", "keydown", "focusin", "pointerdown", "hashchange", "visibilitychange", "cancel", "toggle"];

    /// <summary>
    /// The keys a person may press on their own: every letter, digit and
    /// mark a keyboard types. Enter and the space bar press the control with
    /// focus, and Tab and the arrows move between controls, so they are not
    /// shortcuts.
    /// </summary>
    private static readonly string[] Characters =
        [.. "abcdefghijklmnopqrstuvwxyz0123456789`-=[];',./\\".Select(character => character.ToString()), "A", "N", "?", "!", "+", "*", "#"];

    private const string State =
        """
        () => JSON.stringify({
          hash: location.hash,
          dialog: document.getElementById("dialog").open,
          focus: document.activeElement === document.body ? "body"
            : document.activeElement.tagName.toLowerCase() + (document.activeElement.id ? "#" + document.activeElement.id : "")
              + (document.activeElement.dataset.view ? `[data-view="${document.activeElement.dataset.view}"]` : ""),
          checked: [...document.querySelectorAll("input[type=checkbox], input[type=radio]")].map(box => box.checked).join(""),
        })
        """;

    /// <summary>What a press could change, leaving out where focus is, which a press moves by design.</summary>
    private const string Effects =
        """
        () => JSON.stringify({
          hash: location.hash,
          dialog: document.getElementById("dialog").open,
          checked: [...document.querySelectorAll("input[type=checkbox], input[type=radio]")].map(box => box.checked).join(""),
        })
        """;

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task ThePageListensOnlyForTheJudgedEvents_AndNothingOnItCanBeDragged()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new ConcurrentQueue<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var found = new List<string>();
        var keydown = new HashSet<int>();
        var pointerdown = new HashSet<int>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            await CollectAsync(page, view, found, keydown, pointerdown);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var opener = 0; opener < openers; opener++)
            {
                if (await OpenFromAsync(page, view, opener))
                {
                    await CollectAsync(page, $"{view}, a dialog", found, keydown, pointerdown);
                    await CloseAsync(page);
                }
            }
        }

        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
        Assert.HasCount(2, keydown, "two key listeners are judged: Enter in the exclusion-rule field, and the clock of the last key or click");
        Assert.HasCount(2, pointerdown, "two press listeners are judged: letting go of the keyboard's place, and the clock of the last key or click");
    }

    [TestMethod]
    public async Task NoCharacterKey_PressedOnItsOwn_DoesAnything()
    {
        await using var harness = await DomHarness.StartAsync();
        var commands = new ConcurrentQueue<string>();
        harness.Clients.Client.Respond = Service(NowMs, commands);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var acted = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            foreach (var place in new[] { "the page", "the view's place in the bar" })
            {
                if (place == "the page")
                {
                    await page.EvaluateAsync("() => document.activeElement?.blur()");
                }
                else
                {
                    await page.Locator($"#nav [data-view=\"{view}\"]").FocusAsync();
                }

                var before = await page.EvaluateAsync<string>(State);
                commands.Clear();
                foreach (var key in Characters)
                {
                    await page.Keyboard.PressAsync(key);
                    var after = await page.EvaluateAsync<string>(State);
                    if (after != before)
                    {
                        acted.Add($"{view}, focus on {place}, {key}: {before} became {after}");
                        await CloseAsync(page);
                        await ShowAsync(page, view);
                        before = await page.EvaluateAsync<string>(State);
                    }
                }

                await SettleAsync(page);
                acted.AddRange(Actions(commands).Select(command => $"{view}, focus on {place}: the keys sent {command}"));
            }
        }

        Assert.IsEmpty(acted, string.Join(Environment.NewLine, acted));
    }

    [TestMethod]
    public async Task APointerPressedDownOnAnyControl_ActsOnNothing_AndTakenAwayBeforeRelease_IsLetGo()
    {
        await using var harness = await DomHarness.StartAsync();
        var commands = new ConcurrentQueue<string>();
        harness.Clients.Client.Respond = Service(NowMs, commands);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        // The pollers draw the jobs view again every three seconds and the
        // overview every five, each control in a new element: one drawn again
        // while it is scrolled to or pressed is no longer the one judged.
        // Held, the page keeps every control where it is.
        await page.ClickAsync("#hold-updates");
        await Expect(page.Locator("#hold-updates")).ToHaveAttributeAsync("aria-pressed", "true");

        var acted = new List<string>();
        var pressed = 0;
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            var controls = page.Locator($"#view-{view}, #nav").Locator("button, a[href], input, summary, [data-action]");
            var count = await controls.CountAsync();
            for (var index = 0; index < count; index++)
            {
                var control = controls.Nth(index);
                if (!await control.IsVisibleAsync())
                {
                    continue;
                }

                await control.ScrollIntoViewIfNeededAsync();
                var point = await control.EvaluateAsync<double[]>(
                    """
                    element => {
                      const box = element.getBoundingClientRect();
                      const x = box.left + box.width / 2, y = box.top + box.height / 2;
                      return box.width > 0 && box.height > 0 && element.contains(document.elementFromPoint(x, y)) ? [x, y] : [];
                    }
                    """);
                if (point.Length == 0)
                {
                    continue;
                }

                var name = await control.EvaluateAsync<string>("element => element.outerHTML.slice(0, 80)");
                var before = await page.EvaluateAsync<string>(Effects);
                commands.Clear();
                await page.Mouse.MoveAsync((float)point[0], (float)point[1]);
                await page.Mouse.DownAsync();
                pressed++;
                var down = await page.EvaluateAsync<string>(Effects);
                await page.Mouse.MoveAsync(2, 2);
                await page.Mouse.UpAsync();
                var up = await page.EvaluateAsync<string>(Effects);
                if (down != before)
                {
                    acted.Add($"{view}, pressed down on {name}: {before} became {down}");
                }
                else if (up != before)
                {
                    acted.Add($"{view}, pressed on {name} and released elsewhere: {before} became {up}");
                }

                acted.AddRange(Actions(commands).Select(command => $"{view}, pressed on {name}: sent {command}"));
                if (down != before || up != before)
                {
                    await CloseAsync(page);
                    await ShowAsync(page, view);
                }
            }
        }

        Assert.IsGreaterThan(60, pressed, "too few controls pressed to judge");
        Assert.IsEmpty(acted, string.Join(Environment.NewLine, acted));
    }

    [TestMethod]
    public async Task NothingLocksOrLaysOutByOrientation_AndNothingIsDrawnAsAnImage()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new ConcurrentQueue<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync(
            """
            window.orientationLocks = [];
            if (screen.orientation) {
              screen.orientation.lock = kind => { window.orientationLocks.push(String(kind)); return Promise.resolve(); };
            }
            """);
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();

        var found = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            found.AddRange((await page.EvaluateAsync<string[]>(Images)).Select(image => $"{view}: {image}"));
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var opener = 0; opener < openers; opener++)
            {
                if (await OpenFromAsync(page, view, opener))
                {
                    found.AddRange((await page.EvaluateAsync<string[]>(Images)).Select(image => $"{view}, a dialog: {image}"));
                    await CloseAsync(page);
                }
            }
        }

        found.AddRange((await page.EvaluateAsync<string[]>("() => window.orientationLocks")).Select(kind => $"the orientation was locked to {kind}"));
        found.AddRange((await page.EvaluateAsync<string[]>(OrientationRules)).Select(rule => $"a rule is laid out by orientation: {rule}"));
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task TheBar_IsTheSameAndInTheSamePlace_OnEveryView()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, new ConcurrentQueue<string>());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        const string Bar =
            """
            () => {
              const nav = document.getElementById("nav").getBoundingClientRect();
              return [...document.querySelectorAll("#nav a")].map(link => link.getAttribute("href") + " " + link.textContent.replace(/\s+/g, " ").replace(/ \d+$/, "").trim()).join(" | ")
                + ` at ${Math.round(nav.left)},${Math.round(nav.top)}`;
            }
            """;
        await ShowAsync(page, "overview");
        var first = await page.EvaluateAsync<string>(Bar);
        var differs = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            await page.EvaluateAsync("() => window.scrollTo(0, 0)");
            var bar = await page.EvaluateAsync<string>(Bar);
            if (bar != first)
            {
                differs.Add($"{view}: {bar}");
            }
        }

        Assert.IsEmpty(differs, $"the overview's bar: {first}" + Environment.NewLine + string.Join(Environment.NewLine, differs));
    }

    /// <summary>
    /// Each element shown that is drawn as an image, or whose box paints one;
    /// a drawing hidden from assistive technology beside the words it stands
    /// for is not.
    /// </summary>
    private const string Images =
        """
        () => [...document.querySelectorAll("*")]
          .filter(element => element.checkVisibility())
          .flatMap(element => {
            const name = element.tagName.toLowerCase() + (element.id ? "#" + element.id : "") + (element.classList.length ? "." + element.classList[0] : "");
            const found = [];
            if (["img", "picture", "canvas", "object", "embed", "iframe"].includes(element.tagName.toLowerCase())) found.push(`${name} is an image`);
            if (element.tagName.toLowerCase() === "svg" && !element.closest("[aria-hidden=true]")) found.push(`${name} is a drawing assistive technology reads`);
            for (const pseudo of [null, "::before", "::after"]) {
              const image = getComputedStyle(element, pseudo).backgroundImage;
              if (image.includes("url(")) found.push(`${name}${pseudo ?? ""} paints ${image.slice(0, 60)}`);
              const content = pseudo ? getComputedStyle(element, pseudo).content : "";
              if (content.includes("url(")) found.push(`${name}${pseudo} draws ${content.slice(0, 60)}`);
            }
            return found;
          })
        """;

    /// <summary>Each rule in the console's stylesheets that applies by the screen's orientation.</summary>
    private const string OrientationRules =
        """
        () => {
          const found = [];
          const walk = rules => {
            for (const rule of rules) {
              if (rule.conditionText && /orientation/i.test(rule.conditionText)) found.push(rule.conditionText);
              if (rule.cssRules) walk(rule.cssRules);
            }
          };
          for (const sheet of document.styleSheets) walk(sheet.cssRules);
          return found;
        }
        """;

    /// <summary>
    /// Adds to <paramref name="found"/> each listener of a kind not judged and
    /// each element that can be dragged, and records the key and press
    /// listeners by where they are.
    /// </summary>
    private static async Task CollectAsync(IPage page, string where, List<string> found, HashSet<int> keydown, HashSet<int> pointerdown)
    {
        foreach (var listener in await Listeners.OnPageAsync(page))
        {
            if (!Judged.Contains(listener.Type))
            {
                found.Add($"{where}: a {listener.Type} listener on {listener.Target}");
            }

            if (listener.Type == "keydown")
            {
                _ = keydown.Add(listener.Identity);
            }

            if (listener.Type == "pointerdown")
            {
                _ = pointerdown.Add(listener.Identity);
            }
        }

        found.AddRange((await page.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('[draggable=true]')].map(element => element.outerHTML.slice(0, 80))"))
            .Select(element => $"{where}: {element} can be dragged"));
    }

    /// <summary>The commands sent that change something, as against the reads the views poll with.</summary>
    private static IEnumerable<string> Actions(ConcurrentQueue<string> commands) =>
        commands.Distinct().Where(command =>
            !command.StartsWith("Get", StringComparison.Ordinal) && !command.StartsWith("List", StringComparison.Ordinal)
            && !command.StartsWith("Describe", StringComparison.Ordinal) && !command.StartsWith("Read", StringComparison.Ordinal));

    /// <summary>Presses a view's control and answers whether a dialog opened.</summary>
    private static async Task<bool> OpenFromAsync(IPage page, string view, int index)
    {
        await CloseAsync(page);
        await ShowAsync(page, view);
        var control = page.Locator($"#view-{view} [data-action]").Nth(index);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync())
        {
            return false;
        }

        await control.ClickAsync();
        await SettleAsync(page);
        return await page.Locator("#dialog").IsVisibleAsync();
    }

    /// <summary>
    /// Closes whatever dialog is open, by script, and lets go of any toast an
    /// action left standing over the controls still to be pressed: the test's
    /// own tidying.
    /// </summary>
    private static async Task CloseAsync(IPage page)
    {
        var standing = page.Locator("#toasts [data-action=\"toast-dismiss\"]");
        for (var count = await standing.CountAsync(); count > 0; count--)
        {
            await standing.First.ClickAsync();
        }

        if (await page.Locator("#dialog").IsVisibleAsync())
        {
            var closer = page.Locator("#dialog").Locator("[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]").Filter(new() { Visible = true });
            if (await closer.CountAsync() > 0 && await closer.Last.IsEnabledAsync())
            {
                await closer.Last.ClickAsync();
                await SettleAsync(page);
            }

            if (await page.Locator("#dialog").IsVisibleAsync())
            {
                await page.EvaluateAsync("() => { const d = document.getElementById('dialog'); d.close(); d.innerHTML = ''; }");
            }
        }
    }

    private static async Task ShowAsync(IPage page, string view)
    {
        if (await page.EvaluateAsync<string>("() => location.hash") != $"#{view}")
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
        }

        await Expect(page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First).ToBeVisibleAsync();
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

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, ConcurrentQueue<string> commands) =>
        InstallationOwner.Sees(command =>
        {
            commands.Enqueue(command.GetType().Name);
            return command switch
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
            };
        });
}
