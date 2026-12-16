using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-second rule of NFR-UX-001's automated audit, from WCAG 2.2's
/// pause, stop, hide (2.2.2): nothing the console draws of itself moves for
/// more than five seconds beside the rest of the page, since a person has
/// no way to stop it (ADR-0036 Amendment 37). A run whose files are not yet
/// counted is shown by a meter drawn still and full across, which claims no
/// share of the work done, on the overview's set card, its live row and the
/// jobs view. Views are drawn again on every poll, so none of them carries a
/// keyframe animation at all. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class MotionDomTests
{
    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Still counting the run's files: no plan yet, so no share of it done.</summary>
    private static JobProgress Scanning => new(
        "job-1", JobState.Scanning, FilesSeen: 412, FilesDone: 0, FilesReused: 0, FilesFailed: 0,
        BytesSeen: 0, BytesStored: 0);

    private static Func<ServiceCommand, ServiceResult> Answers() => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        GetStatusCommand => new StatusResult(
            "vm",
            [
                new BackupSetStatusDescriptor(
                    "docs",
                    new BackupSetStatus(ProtectionState.Protected, null, []),
                    NextRun: null,
                    Destinations:
                    [
                        new DestinationStatusDescriptor(
                            "vault", "local-path", "in-sync", NowMs, null, "independent", "verified",
                            FilesHeld: 400, FilesTotal: 400, HoldsNewest: true, InRun: true, Syncing: false),
                    ]),
            ],
            NowMs,
            []),
        ListJobsCommand => new JobsResult([new JobDescriptor("job-1", Wire.SetId, JobState.Scanning, NowMs, NowMs, null, null)]),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        _ => new AcknowledgedResult(),
    };

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, string view)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#{view}");
        return page;
    }

    private static async Task AssertStillAsync(IPage page)
    {
        var moving = await Motion.MovingAsync(page);
        Assert.IsEmpty(moving, string.Join("\n", moving));
    }

    /// <summary>
    /// Each meter for a run not yet counted is drawn across its whole track,
    /// so that, drawn still, it claims no share of the work done.
    /// </summary>
    private static async Task AssertFullAcrossAsync(ILocator meters)
    {
        var count = await meters.CountAsync();
        Assert.IsGreaterThan(0, count, "No meter for a run not yet counted is drawn.");
        for (var index = 0; index < count; index++)
        {
            var share = await meters.Nth(index).EvaluateAsync<double>(
                "meter => meter.querySelector('i').getBoundingClientRect().width / meter.getBoundingClientRect().width");
            Assert.IsGreaterThan(0.99, share, $"Meter {index} is drawn {share:P0} across while the run is not yet counted.");
        }
    }

    [TestMethod]
    public async Task TheOverview_WithARunStarting_MovesNothingOfItself()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, "overview");
        await Expect(page.Locator("#view-overview .set-live")).ToContainTextAsync("Backup starting…");
        var meters = page.Locator("#view-overview .meter.indeterminate");
        await Expect(meters).ToHaveCountAsync(2);

        await AssertStillAsync(page);
        await AssertFullAcrossAsync(meters);
    }

    [TestMethod]
    public async Task TheOverview_WithARunCountingItsFiles_MovesNothingOfItself()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, "overview");
        await Expect(page.Locator("#view-overview .set-live")).ToBeVisibleAsync();

        harness.Clients.Client.Emit(Scanning);
        await Expect(page.Locator("#view-overview .set-live")).ToContainTextAsync("Scanning for files… 412 found");
        var meters = page.Locator("#view-overview .meter.indeterminate");
        await Expect(meters).ToHaveCountAsync(2);

        await AssertStillAsync(page);
        await AssertFullAcrossAsync(meters);
    }

    [TestMethod]
    public async Task TheJobsView_WithARunCountingItsFiles_MovesNothingOfItself()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Answers();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, "jobs");
        await Expect(page.GetByText("Waiting for the first progress event")).ToBeVisibleAsync();

        harness.Clients.Client.Emit(Scanning);
        var card = page.Locator(".job-live");
        await Expect(card).ToContainTextAsync("Scanning for files… 412 found");
        var meters = card.Locator(".meter.indeterminate");
        await Expect(meters).ToHaveCountAsync(1);

        await AssertStillAsync(page);
        await AssertFullAcrossAsync(meters);
    }
}
