using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-seventh rule of NFR-UX-001's automated audit, WCAG 2.2's
/// pause, stop, hide (2.2.2) for what updates of itself: a person can hold
/// the console's figures still (ADR-0036 Amendment 42). The console asks the
/// service for its status, its jobs, its sets and its snapshots every few
/// seconds, and draws each progress event a run sends. A button in the bar,
/// "Hold updates", says whether it is pressed. While it is, nothing the
/// console fetches or is sent of itself redraws the page, and the bar says
/// the updates are held. Letting go redraws at once with the latest. What a
/// person does while the figures are held, moving between views or opening
/// a dialog, still shows its result. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class HoldUpdatesDomTests
{
    private const long MiB = 1024 * 1024;

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static JobProgress Packing(long done) => new(
        "job-1", JobState.Packing, FilesSeen: done, FilesDone: done, FilesReused: 0, FilesFailed: 0,
        BytesSeen: done * MiB, BytesStored: done * MiB, TotalFiles: 1000, TotalBytes: 1000 * MiB,
        BytesBackedUp: done * MiB, FilesBackedUp: done);

    [TestMethod]
    public async Task TheFigures_MoveOfThemselves_StayStillWhileHeld_AndCatchUpTheMomentTheyAreLetGo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers(new Counter());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        var count = page.Locator("#jobs-count");
        var notices = page.Locator("#notices-count");
        var jobs = page.Locator("#view-jobs");
        await Expect(count).ToBeVisibleAsync();
        await Expect(notices).ToBeVisibleAsync();

        // The page's clock stands still from here, so that nothing the
        // console fetches or draws of itself happens unless the test moves
        // the clock on.
        await page.Clock.PauseAtAsync(DateTimeOffset.FromUnixTimeMilliseconds(await page.EvaluateAsync<long>("() => Date.now() + 1000")).UtcDateTime);
        var first = await count.TextContentAsync();
        await page.Clock.RunForAsync(3_100);
        await Expect(count).Not.ToHaveTextAsync(first!, new() { Timeout = 5_000 });
        var before = await jobs.InnerTextAsync();
        harness.Clients.Client.Emit(Packing(123));
        await page.WaitForTimeoutAsync(500);
        await page.Clock.RunForAsync(100);
        await Expect(jobs).Not.ToHaveTextAsync(before, new() { UseInnerText = true, Timeout = 5_000 });

        var hold = page.GetByRole(AriaRole.Button, new() { Name = "Hold updates", Exact = true });
        await hold.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(hold).ToHaveAttributeAsync("aria-pressed", "true");
        var heldCount = await count.TextContentAsync();
        var heldNotices = await notices.TextContentAsync();
        var heldJobs = await jobs.InnerTextAsync();

        // Long enough for every poller to have asked, the slowest twice.
        harness.Clients.Client.Emit(Packing(789));
        await page.WaitForTimeoutAsync(500);
        await page.Clock.RunForAsync(61_000);
        await page.WaitForTimeoutAsync(1_000);
        Assert.AreEqual(heldCount, await count.TextContentAsync(), "the count of jobs moved while the figures were held");
        Assert.AreEqual(heldNotices, await notices.TextContentAsync(), "the count of notices moved while the figures were held");
        Assert.AreEqual(heldJobs, await jobs.InnerTextAsync(), "the jobs view moved while the figures were held");

        // Letting go redraws with the latest without the clock moving on, so
        // no poll of its own can be what redraws it.
        await page.Keyboard.PressAsync("Enter");
        await Expect(hold).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(count).Not.ToHaveTextAsync(heldCount!, new() { Timeout = 5_000 });
        await Expect(notices).Not.ToHaveTextAsync(heldNotices!, new() { Timeout = 5_000 });
        await Expect(jobs).Not.ToHaveTextAsync(heldJobs, new() { UseInnerText = true, Timeout = 5_000 });
    }

    [TestMethod]
    public async Task TheSnapshotsView_StaysStillWhileHeld_AndCatchesUpTheMomentItIsLetGo()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers(new Counter());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        var snapshots = page.Locator("#view-snapshots");
        await Expect(snapshots).ToContainTextAsync("snap-1");
        await page.Clock.PauseAtAsync(DateTimeOffset.FromUnixTimeMilliseconds(await page.EvaluateAsync<long>("() => Date.now() + 1000")).UtcDateTime);

        var before = await snapshots.InnerTextAsync();
        await page.Clock.RunForAsync(30_100);
        await Expect(snapshots).Not.ToHaveTextAsync(before, new() { UseInnerText = true, Timeout = 5_000 });

        await page.ClickAsync("#hold-updates");
        await Expect(page.Locator("#hold-updates")).ToHaveAttributeAsync("aria-pressed", "true");
        var held = await snapshots.InnerTextAsync();
        await page.Clock.RunForAsync(61_000);
        await page.WaitForTimeoutAsync(1_000);
        Assert.AreEqual(held, await snapshots.InnerTextAsync(), "the snapshots view moved while the figures were held");

        await page.ClickAsync("#hold-updates");
        await Expect(snapshots).Not.ToHaveTextAsync(held, new() { UseInnerText = true, Timeout = 5_000 });
    }

    [TestMethod]
    public async Task TheHold_IsAButtonInTheBar_ThatSaysWhetherItIsPressed_AndTheBarSaysTheUpdatesAreHeld()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers(new Counter());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var hold = page.Locator(".topbar").GetByRole(AriaRole.Button, new() { Name = "Hold updates", Exact = true });
        var said = page.Locator("#conn-text");
        await Expect(hold).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(said).ToHaveTextAsync("service reachable");
        Assert.IsGreaterThanOrEqualTo(0, await hold.EvaluateAsync<int>("button => button.tabIndex"), "the hold is not in the tab order");

        await hold.FocusAsync();
        await page.Keyboard.PressAsync("Space");
        await Expect(hold).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(said).ToHaveTextAsync("updates held");
        await Expect(page.Locator("#conn")).ToHaveAttributeAsync("role", "status");

        // Pressed, the hold is filled with the accent colour, and its glyph
        // must stand out from that fill as any text must, in either theme.
        Assert.IsEmpty(await TextContrast.BelowAsync(page), "light theme");
        await page.ClickAsync("#theme-toggle");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        Assert.IsEmpty(await TextContrast.BelowAsync(page), "dark theme");
        await hold.FocusAsync();

        await page.Keyboard.PressAsync("Space");
        await Expect(hold).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(said).ToHaveTextAsync("service reachable");
    }

    [TestMethod]
    public async Task WhileTheFiguresAreHeld_WhatAPersonDoes_StillShowsItsResult()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers(new Counter());
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();

        await page.ClickAsync("#hold-updates");
        await Expect(page.Locator("#hold-updates")).ToHaveAttributeAsync("aria-pressed", "true");

        await page.ClickAsync(".nav a[data-view=\"config\"]");
        var edit = page.Locator("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await Expect(edit).ToBeVisibleAsync();
        await edit.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveAccessibleNameAsync("Backup set settings");
    }

    /// <summary>
    /// A service with one set that has one more job running each time its
    /// jobs are asked for, one more notice each time its status is, and one
    /// more snapshot each time its snapshots are, so that what the console
    /// draws of itself moves.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Answers(Counter asked) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
        GetStatusCommand => new StatusResult(
            "vm",
            [new BackupSetStatusDescriptor("docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null, Destinations: [])],
            NowMs,
            [.. Enumerable.Range(1, Math.Min(asked.Status(), 90)).Select(index => $"notice {index}")]),
        ListJobsCommand => new JobsResult(
            [.. Enumerable.Range(1, Math.Min(asked.Jobs(), 90)).Select(index =>
                new JobDescriptor($"job-{index}", Wire.SetId, JobState.Packing, NowMs, NowMs, null, null))]),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        ListPairingsCommand => new PairingsResult([]),
        ListSnapshotsCommand => new SnapshotsResult(
            [.. Enumerable.Range(1, Math.Min(asked.Snapshots(), 90)).Select(index =>
                Wire.Snapshot(NowMs - ((ulong)index * 60_000), id: $"snap-{index}"))]),
        GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
        _ => new AcknowledgedResult(),
    };

    /// <summary>How many times the service has been asked for each of what moves.</summary>
    private sealed class Counter
    {
        private int _jobs;
        private int _status;
        private int _snapshots;

        /// <summary>Counts one more ask for the jobs, and answers how many there have been.</summary>
        public int Jobs() => Interlocked.Increment(ref _jobs);

        /// <summary>Counts one more ask for the status, and answers how many there have been.</summary>
        public int Status() => Interlocked.Increment(ref _status);

        /// <summary>Counts one more ask for the snapshots, and answers how many there have been.</summary>
        public int Snapshots() => Interlocked.Increment(ref _snapshots);
    }
}
