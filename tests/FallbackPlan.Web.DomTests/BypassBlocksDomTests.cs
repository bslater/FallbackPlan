using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-fifth rule of NFR-UX-001's automated audit, WCAG 2.2's bypass
/// blocks (2.4.1), with the headings of info and relationships (1.3.1): a
/// person need not pass the bar to reach the view, and the page's headings
/// say how it is laid out (ADR-0036 Amendment 40). The first press of Tab on
/// every view reaches a link past the bar. It is drawn while it has focus,
/// above the bar, which it moves down rather than covers, and it is gone
/// again once focus leaves. Following it puts focus on the view's heading
/// without moving to another view, and the next Tab is the view's own first
/// control. Every view, and every screen that stands in for the console
/// before a person is in (its key, set-up, the first account and signing
/// in), has one first-level heading, and no heading on it is more than one
/// level below the one before. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class BypassBlocksDomTests
{
    private static readonly (string View, string Name)[] Views =
    [
        ("overview", "Overview"), ("snapshots", "Snapshots"), ("jobs", "Jobs"), ("notices", "Notices"),
        ("config", "Configuration"), ("maintenance", "Maintenance"), ("diagnostics", "Diagnostics"),
    ];

    private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// Each heading on show, in the order it reads: its level, its words and
    /// the view it sits in, if any.
    /// </summary>
    private const string HeadingsScript =
        """
        () => JSON.stringify([...document.querySelectorAll("h1, h2, h3, h4, h5, h6, [role=heading]")]
          .filter(heading => heading.checkVisibility())
          .map(heading => ({
            level: Number(heading.getAttribute("aria-level") ?? heading.tagName.slice(1)),
            text: heading.textContent.replace(/\s+/g, " ").trim(),
            view: heading.closest(".view")?.id ?? "",
          })))
        """;

    /// <summary>
    /// Where the link past the bar and the bar are drawn, and whether
    /// anything else is drawn over the link at its corners and centre.
    /// </summary>
    private const string PlacesScript =
        """
        () => {
          const link = document.querySelector(".skip-link");
          if (!link) return "null";
          const box = link.getBoundingClientRect();
          const bar = document.querySelector(".topbar").getBoundingClientRect();
          const inset = 2;
          const points = [
            [box.left + inset, box.top + inset], [box.right - inset, box.top + inset],
            [box.left + inset, box.bottom - inset], [box.right - inset, box.bottom - inset],
            [(box.left + box.right) / 2, (box.top + box.bottom) / 2],
          ];
          const covered = points.filter(([x, y]) => {
            const top = document.elementFromPoint(x, y);
            return !top || !(top === link || link.contains(top));
          }).length;
          return JSON.stringify({
            top: box.top, bottom: box.bottom, width: box.width, height: box.height,
            barTop: bar.top, viewport: innerHeight, covered,
            focused: document.activeElement === link,
          });
        }
        """;

    /// <summary>The first control in the view on show that Tab reaches.</summary>
    private const string FirstInViewScript =
        """
        view => {
          const host = document.getElementById(view);
          const first = [...host.querySelectorAll("button, a[href], input, select, textarea, summary, [tabindex]")]
            .find(element => !element.disabled && element.tabIndex >= 0 && element.checkVisibility());
          return first ? (first.id || first.outerHTML.slice(0, 120)) : "";
        }
        """;

    private const string FocusedScript =
        """
        () => {
          const focused = document.activeElement;
          return JSON.stringify({
            inView: focused?.closest(".view")?.id ?? "",
            inBar: Boolean(focused?.closest(".topbar")),
            tag: focused?.tagName.toLowerCase() ?? "",
            text: focused?.textContent.replace(/\s+/g, " ").trim() ?? "",
            name: focused ? (focused.id || focused.outerHTML.slice(0, 120)) : "",
          });
        }
        """;

    [TestMethod]
    public async Task TheFirstTab_OnEveryView_ReachesALinkPastTheBar_ThatLandsOnTheViewsHeading()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready();
        await using var context = await BrowserSession.NewContextAsync();

        foreach (var (view, name) in Views)
        {
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#{view}");
            await Expect(page.Locator($"#view-{view} h2")).ToHaveTextAsync(name);

            await page.Keyboard.PressAsync("Tab");
            var link = page.Locator(".skip-link");
            await Expect(link).ToBeFocusedAsync();
            await Expect(link).ToHaveAccessibleNameAsync("Skip to the view");

            await page.Keyboard.PressAsync("Enter");
            var heading = page.Locator($"#view-{view} h2");
            await Expect(heading).ToBeFocusedAsync();
            Assert.AreEqual($"#{view}", await page.EvaluateAsync<string>("() => location.hash"),
                $"Following the link past the bar on {name} moved to another view.");
            await Expect(page.Locator($"#view-{view}")).ToBeVisibleAsync();

            var first = await page.EvaluateAsync<string>(FirstInViewScript, $"view-{view}");
            await page.Keyboard.PressAsync("Tab");
            var focused = await ReadAsync<Focused>(page, FocusedScript);
            Assert.IsFalse(focused.InBar, $"On {name}, Tab after the link past the bar went back to the bar: {focused.Name}.");
            if (first.Length > 0)
            {
                Assert.AreEqual(first, focused.Name, $"On {name}, Tab after the link past the bar did not reach the view's first control.");
            }

            await page.CloseAsync();
        }
    }

    [TestMethod]
    public async Task TheLinkPastTheBar_IsDrawnWhileItHasFocus_MovingTheBarDown_AndIsGoneOnceFocusLeaves()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready();
        await using var context = await BrowserSession.NewContextAsync();

        foreach (var width in new[] { 1280, 320 })
        {
            var page = await context.NewPageAsync();
            await page.SetViewportSizeAsync(width, 800);
            await page.GotoAsync($"{harness.TokenedUrl}#overview");
            await Expect(page.Locator("#view-overview h2")).ToHaveTextAsync("Overview");

            var before = await ReadAsync<Places>(page, PlacesScript);
            Assert.IsLessThanOrEqualTo(0.5, before.Bottom, $"At {width} px the link past the bar is drawn before it has focus.");
            Assert.AreEqual(0d, before.BarTop, 0.5, $"At {width} px the bar does not start at the top of the page before the link has focus.");

            await page.Keyboard.PressAsync("Tab");
            var shown = await ReadAsync<Places>(page, PlacesScript);
            Assert.IsTrue(shown.Focused, $"At {width} px the first Tab did not reach the link past the bar.");
            Assert.IsGreaterThanOrEqualTo(-0.5, shown.Top, $"At {width} px the link past the bar starts above the page.");
            Assert.IsLessThanOrEqualTo(shown.Viewport, shown.Bottom, $"At {width} px the link past the bar ends below the window.");
            Assert.IsGreaterThanOrEqualTo(24, shown.Height, $"At {width} px the link past the bar is {shown.Height} px tall.");
            Assert.IsGreaterThanOrEqualTo(24, shown.Width, $"At {width} px the link past the bar is {shown.Width} px wide.");
            Assert.AreEqual(0, shown.Covered, $"At {width} px something is drawn over the link past the bar.");
            Assert.IsGreaterThanOrEqualTo(shown.Bottom - 0.5, shown.BarTop,
                $"At {width} px the link past the bar is drawn over the bar rather than above it.");

            await page.Keyboard.PressAsync("Tab");
            var after = await ReadAsync<Places>(page, PlacesScript);
            Assert.IsFalse(after.Focused);
            Assert.IsLessThanOrEqualTo(0.5, after.Bottom, $"At {width} px the link past the bar stays drawn once focus has left it.");
            Assert.AreEqual(0d, after.BarTop, 0.5, $"At {width} px the bar does not go back to the top once focus has left the link.");

            await page.CloseAsync();
        }
    }

    [TestMethod]
    public async Task EveryView_HasOneFirstLevelHeading_ItsOwnHeadingUnderIt_AndNoLevelPassedOver()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Ready();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var found = new List<string>();
        foreach (var (view, name) in Views)
        {
            await page.EvaluateAsync($"location.hash = '#{view}'");
            await Expect(page.Locator($"#view-{view} h2")).ToHaveTextAsync(name);

            var headings = await ReadAsync<Heading[]>(page, HeadingsScript);
            var top = headings.Where(heading => heading.Level == 1).ToList();
            if (top.Count != 1 || top[0].Text != "FallbackPlan")
            {
                found.Add($"{name}: first-level headings [{string.Join(", ", top.Select(heading => heading.Text))}]");
            }

            var own = headings.FirstOrDefault(heading => heading.View == $"view-{view}");
            if (own is null || own.Level != 2 || own.Text != name)
            {
                found.Add($"{name}: the view's first heading is {(own is null ? "missing" : $"\"{own.Text}\" at level {own.Level}")}");
            }

            found.AddRange(Passed(name, headings));
        }

        Assert.IsEmpty(found, string.Join("\n", found));
    }

    [TestMethod]
    public async Task EveryScreenBeforeTheConsole_HasOneFirstLevelHeading_AndNoLevelPassedOver()
    {
        var found = new List<string>();

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Ready();
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl.Split('?')[0]);
            await Expect(page.Locator("#gate")).ToBeVisibleAsync();
            found.AddRange(await JudgeAsync(page, "The screen asking for the console's key"));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = command => command switch
            {
                DescribeServiceCommand => Wire.Describe("ready"),
                _ => new ServiceError(ServiceErrorReason.Refused, "This connection has not signed in."),
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await Expect(page.Locator("#signin-user")).ToBeVisibleAsync();
            found.AddRange(await JudgeAsync(page, "Signing in"));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = command => command switch
            {
                DescribeServiceCommand => Wire.Describe("users_required"),
                _ => new AcknowledgedResult(),
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await Expect(page.Locator("#signin-user")).ToBeVisibleAsync();
            found.AddRange(await JudgeAsync(page, "Creating the first account"));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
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
            found.AddRange(await JudgeAsync(page, "Set-up's first step"));
            await page.CheckAsync("#setup-ack");
            await page.ClickAsync("[data-action=\"setup-begin\"]");
            await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
            found.AddRange(await JudgeAsync(page, "Choosing the passphrase"));
            await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
            await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
            await page.ClickAsync("[data-action=\"setup-finish\"]");
            await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
            found.AddRange(await JudgeAsync(page, "Set-up's first account"));
        }

        Assert.IsEmpty(found, string.Join("\n", found));
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>What a script returns as JSON, read as <typeparamref name="T"/>.</summary>
    private static async Task<T> ReadAsync<T>(IPage page, string script)
    {
        var json = await page.EvaluateAsync<string>(script);
        var read = JsonSerializer.Deserialize<T>(json, Json);
        Assert.IsNotNull(read, "There is no link past the bar.");
        return read;
    }

    private static async Task<IEnumerable<string>> JudgeAsync(IPage page, string screen)
    {
        var headings = await ReadAsync<Heading[]>(page, HeadingsScript);
        var top = headings.Count(heading => heading.Level == 1);
        var found = new List<string>();
        if (top != 1)
        {
            found.Add($"{screen}: {top} first-level headings among [{string.Join(", ", headings.Select(heading => $"{heading.Level} \"{heading.Text}\""))}]");
        }

        found.AddRange(Passed(screen, headings));
        return found;
    }

    /// <summary>Each heading more than one level below the one before it.</summary>
    private static IEnumerable<string> Passed(string screen, IReadOnlyList<Heading> headings)
    {
        for (var i = 1; i < headings.Count; i++)
        {
            if (headings[i].Level > headings[i - 1].Level + 1)
            {
                yield return $"{screen}: \"{headings[i].Text}\" at level {headings[i].Level} follows \"{headings[i - 1].Text}\" at level {headings[i - 1].Level}";
            }
        }
    }

    private static Func<ServiceCommand, ServiceResult> Ready() =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult("vault-host", [], (ulong)NowMs, []),
            ListBackupSetsCommand => new BackupSetsResult([]),
            ListSnapshotsCommand => new SnapshotsResult([]),
            ListJobsCommand => new JobsResult([]),
            ListNoticesCommand => new NoticesResult([]),
            ListDestinationsCommand => new DestinationsResult([]),
            ListPairingsCommand => new PairingsResult([]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            _ => new AcknowledgedResult(),
        };

    private sealed record Heading(int Level, string Text, string View);

    private sealed record Places(
        double Top, double Bottom, double Width, double Height, double BarTop, double Viewport, int Covered, bool Focused);

    private sealed record Focused(string InView, bool InBar, string Tag, string Text, string Name);
}
