using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The Jobs view read in the pseudo-localised culture (NFR-UX-002, ADR-0237
/// Amendment 2): a browser asking for <c>qps-ploc</c> reads a live card in
/// every state a job is shown in, its counts, sizes, estimate and rate in each
/// form, a cancel commanded, the history of settled runs and the empty view in
/// it, with no word cut short and none the page wrote in English. A job's
/// detail is the service's, quoted as it came; a run's date is the browser's
/// own formatting; a job's and a snapshot's identity and a set's name are
/// names. The view is marked with the words' language while the page is
/// declared English (ADR-0036 Amendment 57). A browser naming no language
/// reads the same view in English, a count of one in the singular, unmarked.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class JobsPseudoLocalisedDomTests
{
    private const long MiB = 1024 * 1024;

    private const string Owner = "owner";

    /// <summary>The view as a person reads it: its words on show and each name a control or region is given.</summary>
    private const string ViewScript =
        """
        () => { const view = document.getElementById("view-jobs");
          return [view.textContent, ...[view, ...view.querySelectorAll("*")].flatMap(el =>
            ["title", "aria-label"].map(name => el.getAttribute(name)).filter(said => said))]; }
        """;

    /// <summary>Each run's date as the browser formatted it, which is the platform's to say.</summary>
    private const string DatesScript =
        """() => [...document.querySelectorAll("#view-jobs table .link-button")].map(el => el.textContent.trim())""";

    private static readonly string[] Details =
    [
        "3 files could not be read.", "The destination 'vault' did not answer.", "The repository refused the key.",
        "No destination was reachable.",
    ];

    private static JobDescriptor Job(string id, JobState state, ulong now, string? snapshot = null, string? detail = null) =>
        new(id, Wire.SetId, state, now, now, snapshot, detail);

    private static JobDescriptor[] Live(ulong now) =>
    [
        Job("job-waiting", JobState.Pending, now), Job("job-reading", JobState.Reading, now),
        Job("job-segmenting", JobState.Segmenting, now), Job("job-uploading", JobState.Uploading, now),
        Job("job-verifying", JobState.Verifying, now), Job("job-retrying", JobState.Retrying, now),
        Job("job-paused", JobState.Paused, now), Job("job-scanning", JobState.Scanning, now),
        Job("job-soon", JobState.Packing, now), Job("job-seconds", JobState.Packing, now),
        Job("job-minutes", JobState.Packing, now), Job("job-hours", JobState.Packing, now),
        Job("job-finishing", JobState.Publishing, now), Job("job-sealing", JobState.Publishing, now),
        Job("job-cancel", JobState.Packing, now), Job("job-files", JobState.Packing, now),
    ];

    private static JobDescriptor[] Settled(ulong now) =>
    [
        Job("job-done", JobState.Complete, now - 86_400_000, snapshot: "0f1e2d3c4b5a69788796a5b4c3d2e1f0"),
        Job("job-partial", JobState.CompletedWithFailures, now - 80_000_000, snapshot: "1a2b3c4d5e6f70819a8b7c6d5e4f3021", detail: Details[0]),
        Job("job-stopped", JobState.Cancelled, now - 70_000_000),
        Job("job-again", JobState.FailedRecoverable, now - 60_000_000, detail: Details[1]),
        Job("job-broken", JobState.FailedPermanent, now - 50_000_000, detail: Details[2]),
        Job("job-skipped", JobState.Skipped, now - 40_000_000, detail: Details[3]),
    ];

    /// <summary>A determinate run of a hundred files, stored up to <paramref name="backedUpMiB"/> of <paramref name="totalMiB"/>.</summary>
    private static JobProgress Storing(string id, long backedUpMiB, long totalMiB, long failed = 0) =>
        new(id, JobState.Packing, FilesSeen: 100, FilesDone: 50, FilesReused: 10, FilesFailed: failed,
            BytesSeen: backedUpMiB * MiB, BytesStored: backedUpMiB * MiB, TotalFiles: 100, TotalBytes: totalMiB * MiB,
            BytesBackedUp: backedUpMiB * MiB, FilesBackedUp: 20);

    /// <summary>The first event of each run that reports, before the estimate has settled.</summary>
    private static JobProgress[] First() =>
    [
        new("job-reading", JobState.Reading, FilesSeen: 1, FilesDone: 1, FilesReused: 0, FilesFailed: 0, BytesSeen: MiB, BytesStored: MiB),
        new("job-segmenting", JobState.Segmenting, FilesSeen: 2, FilesDone: 2, FilesReused: 0, FilesFailed: 0, BytesSeen: MiB, BytesStored: MiB),
        new("job-scanning", JobState.Scanning, FilesSeen: 412, FilesDone: 0, FilesReused: 0, FilesFailed: 0, BytesSeen: 0, BytesStored: 0),
        Storing("job-soon", 20, 100, failed: 3), Storing("job-seconds", 100, 1_000),
        Storing("job-minutes", 100, 10_000), Storing("job-hours", 100, 100_000),
        new("job-finishing", JobState.Publishing, FilesSeen: 100, FilesDone: 100, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 100 * MiB, BytesStored: 100 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB,
            BytesBackedUp: 100 * MiB, HintsWritten: 347, HintsTotal: 912, FilesBackedUp: 100),
        new("job-sealing", JobState.Publishing, FilesSeen: 100, FilesDone: 100, FilesReused: 0, FilesFailed: 0,
            BytesSeen: 100 * MiB, BytesStored: 100 * MiB, TotalFiles: 100, TotalBytes: 100 * MiB,
            BytesBackedUp: 100 * MiB, FilesBackedUp: 100),
        Storing("job-cancel", 10, 100),
        new("job-files", JobState.Packing, FilesSeen: 1_000, FilesDone: 10, FilesReused: 10, FilesFailed: 0,
            BytesSeen: 0, BytesStored: 0, TotalFiles: 1_000),
    ];

    /// <summary>Six seconds on: ten mebibytes a second stored, or ten files a second processed.</summary>
    private static JobProgress[] Later() =>
    [
        Storing("job-soon", 80, 100, failed: 3), Storing("job-seconds", 160, 1_000),
        Storing("job-minutes", 160, 10_000), Storing("job-hours", 160, 100_000),
        new("job-files", JobState.Packing, FilesSeen: 1_000, FilesDone: 70, FilesReused: 70, FilesFailed: 0,
            BytesSeen: 0, BytesStored: 0, TotalFiles: 1_000),
    ];

    private static Func<ServiceCommand, ServiceResult> Answers(Func<JobDescriptor[]> jobs) => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: Owner),
        ListJobsCommand => new JobsResult(jobs()),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        _ => new AcknowledgedResult(),
    };

    private static ILocator Card(IPage page, string job) =>
        page.Locator($"#view-jobs .job-live:has([data-job=\"{job}\"])");

    [TestMethod]
    public async Task TheJobsView_IsSaidInTheLanguageTheBrowserAsksFor_AndMarkedAsSo()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var jobs = Live(now).Concat(Settled(now)).ToArray();
        harness.Clients.Client.Respond = Answers(() => jobs);

        await using var context = await BrowserSession.NewContextAsync("qps-ploc");
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        await Expect(page.Locator("#view-jobs .job-live")).ToHaveCountAsync(Live(now).Length);

        var said = new List<(string Verb, string Line)>();
        var names = new List<string>([Owner, "docs", .. Live(now).Concat(Settled(now)).Select(job => job.Id), .. Details]);

        foreach (var progress in First())
        {
            harness.Clients.Client.Emit(progress);
        }

        await Expect(Card(page, "job-files").Locator(".meter")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("indeterminate"));
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("estimating", line)));
        names.AddRange(await page.EvaluateAsync<string[]>(DatesScript));

        var before = (await Card(page, "job-files").Locator(".job-stats").TextContentAsync())!;
        await page.Clock.RunForAsync(6_000);
        foreach (var progress in Later())
        {
            harness.Clients.Client.Emit(progress);
        }

        await Expect(Card(page, "job-files").Locator(".job-stats")).Not.ToHaveTextAsync(before);
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("estimated", line)));

        // The button is disabled while the command is in flight; the card the
        // answer redraws has a button disabled and not busy.
        var cancel = Card(page, "job-cancel").Locator("[data-action=cancel-job]");
        await cancel.ClickAsync();
        await Expect(cancel).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\bbusy\b"));
        await Expect(cancel).ToBeDisabledAsync();
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("cancelling", line)));

        jobs = [];
        await page.Clock.RunForAsync(3_100);
        await Expect(page.Locator("#view-jobs .card.empty")).ToBeVisibleAsync();
        said.AddRange((await page.EvaluateAsync<string[]>(ViewScript)).Select(line => ("none", line)));

        Assert.IsEmpty(PseudoLocalisedReading.CutShort(said));
        Assert.IsEmpty(PseudoLocalisedReading.EnglishWords(
            said, Path.Combine(Path.GetTempPath(), "fbp-jobs-nowhere"), names));
        Assert.AreEqual("qps-ploc", await page.Locator("#view-jobs").GetAttributeAsync("lang"), ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", await page.EvaluateAsync<string>("document.documentElement.lang"));
    }

    [TestMethod]
    public async Task TheJobsView_ForABrowserNamingNoLanguage_IsSaidInEnglish_AndCarriesNoMark()
    {
        await using var harness = await DomHarness.StartAsync();
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        harness.Clients.Client.Respond = Answers(() => [.. Live(now), .. Settled(now)]);

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#jobs");
        await Expect(page.Locator("#view-jobs .job-live")).ToHaveCountAsync(Live(now).Length);
        foreach (var progress in First())
        {
            harness.Clients.Client.Emit(progress);
        }

        var view = page.Locator("#view-jobs");
        await Expect(view.Locator("h2")).ToHaveTextAsync("Jobs");
        await Expect(view).ToHaveAccessibleNameAsync("Jobs");
        await Expect(Card(page, "job-scanning")).ToContainTextAsync("Scanning for files… 412 found");
        await Expect(Card(page, "job-reading")).ToContainTextAsync("1 file so far");
        await Expect(Card(page, "job-segmenting")).ToContainTextAsync("2 files so far");
        await Expect(Card(page, "job-soon")).ToContainTextAsync("3 failed");
        await Expect(Card(page, "job-soon")).ToContainTextAsync("20.0 MiB of 100 MiB stored");
        await Expect(Card(page, "job-finishing")).ToContainTextAsync("Finishing: recording file identities · 347 of 912");
        await Expect(Card(page, "job-paused")).ToContainTextAsync("Suspended for a higher-priority run");
        await Expect(Card(page, "job-waiting")).ToContainTextAsync("Waiting for the first progress event…");
        await Expect(view.Locator("table")).ToContainTextAsync("Failed — needs attention");
        await Expect(view.Locator("table th").First).ToHaveTextAsync("Started");
        Assert.IsNull(await view.GetAttributeAsync("lang"));
    }
}
