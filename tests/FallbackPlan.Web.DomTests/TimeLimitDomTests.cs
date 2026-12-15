using System.Collections.Concurrent;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
using ApiRestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-fifth rule of NFR-UX-001's automated audit, WCAG 2.2's timing
/// adjustable (2.2.1), for the time limit a restore source carries: it does
/// not run out on a person while they are still at it (ADR-0036 Amendment
/// 30). The service closes a
/// restore source nothing has touched for thirty minutes, and the restore
/// wizard and a look at a backup's files each hold one open while a person
/// chooses. Each keeps its source open for as long as its dialog is open, at
/// the step that chooses a date and at the one that chooses files, with the
/// page on show or hidden behind another, and lets it go once the dialog
/// closes. A source held twenty hours past the person's last key or press is
/// let go as well, under the criterion's twenty-hour exception. This does not
/// establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TimeLimitDomTests
{
    /// <summary>How long the service keeps a restore source nothing touches.</summary>
    private static readonly TimeSpan SourceLifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How far the clock moves at a time: less than the console's touches are
    /// apart, so each comes due on its own move.
    /// </summary>
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    [DataRow("date", false)]
    [DataRow("files", false)]
    [DataRow("files", true)]
    public async Task TheRestoreWizard_KeepsItsSourceOpen_ForAsLongAsItIsOpen(string step, bool hidden)
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");

        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        if (step == "files")
        {
            await page.ClickAsync("[data-action=\"rst-continue\"]");
            await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeVisibleAsync();
        }

        var open = await HeldAsync(page, sent, hidden, TimeSpan.FromHours(2));
        Assert.IsLessThan(SourceLifetime, open, $"the source went {open} untouched at the {step} step{(hidden ? ", the page hidden" : "")}");

        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog")).ToBeHiddenAsync();
        var closed = await LongestUntouchedAsync(page, TimeSpan.FromHours(1));
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromHours(1), closed, "the source was still touched once the wizard had closed");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ALookAtABackupsFiles_KeepsItsSourceOpen_ForAsLongAsItIsOpen(bool hidden)
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await BrowseAsync(page);

        var open = await HeldAsync(page, sent, hidden, TimeSpan.FromHours(2));
        Assert.IsLessThan(SourceLifetime, open, $"the source went {open} untouched{(hidden ? ", the page hidden" : "")}");

        await page.ClickAsync("#dialog [data-action=\"close-dialog\"]");
        await Expect(page.Locator("#dialog")).ToBeHiddenAsync();
        var closed = await LongestUntouchedAsync(page, TimeSpan.FromHours(1));
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromHours(1), closed, "the source was still touched once its dialog had closed");
    }

    [TestMethod]
    [DataRow("click")]
    [DataRow("key")]
    public async Task ASourceInAPageLeftAlone_IsLetGo_TwentyHoursAfterThePersonsLastPress(string press)
    {
        await using var harness = await DomHarness.StartAsync();
        Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await BrowseAsync(page);

        // The last press comes two hours after the page opened, so a limit
        // reckoned from the page's opening is told from one reckoned from it.
        await page.Clock.FastForwardAsync((long)TimeSpan.FromHours(2).TotalMilliseconds);
        var photos = page.Locator("#dialog [data-action=\"browse-to\"][data-path=\"photos\"]");
        if (press == "click")
        {
            await photos.ClickAsync();
        }
        else
        {
            await photos.PressAsync("Enter");
        }

        await Expect(page.Locator("#dialog .link-button[data-action=\"browse-to\"][data-path=\"\"]")).ToBeVisibleAsync();

        await page.Clock.FastForwardAsync((long)TimeSpan.FromHours(19).TotalMilliseconds);
        var nineteen = await LongestUntouchedAsync(page, TimeSpan.FromMinutes(50));
        Assert.IsLessThan(SourceLifetime, nineteen, $"the source went {nineteen} untouched nineteen hours after the last {press}");

        var twenty = await LongestUntouchedAsync(page, TimeSpan.FromHours(1));
        Assert.IsGreaterThanOrEqualTo(SourceLifetime, twenty, $"the source was still touched twenty hours after the last {press}");
    }

    /// <summary>
    /// Answers the longest the source went untouched over <paramref name="span"/>,
    /// with the page hidden behind another first if <paramref name="hidden"/>,
    /// and holds that the page hidden asked the service for nothing it shows.
    /// </summary>
    private static async Task<TimeSpan> HeldAsync(IPage page, ConcurrentQueue<ServiceCommand> sent, bool hidden, TimeSpan span)
    {
        if (hidden)
        {
            await page.EvaluateAsync(
                """
                () => {
                  Object.defineProperty(document, "hidden", { configurable: true, get: () => true });
                  Object.defineProperty(document, "visibilityState", { configurable: true, get: () => "hidden" });
                  document.dispatchEvent(new Event("visibilitychange"));
                }
                """);
        }

        sent.Clear();
        var longest = await LongestUntouchedAsync(page, span);
        if (hidden)
        {
            Assert.IsFalse(sent.Any(command => command is GetStatusCommand), "the page went on polling: it was not hidden");
        }
        else
        {
            Assert.IsTrue(sent.Any(command => command is GetStatusCommand), "the page stopped polling while on show");
        }

        return longest;
    }

    /// <summary>
    /// Moves the page's clock on by <paramref name="span"/> a
    /// <see cref="Step"/> at a time and answers, by that clock, the longest
    /// the restore source the service opened went with nothing naming it.
    /// </summary>
    private static async Task<TimeSpan> LongestUntouchedAsync(IPage page, TimeSpan span)
    {
        var from = await page.EvaluateAsync<double>("() => Date.now()");
        for (var elapsed = TimeSpan.Zero; elapsed < span; elapsed += Step)
        {
            await page.Clock.FastForwardAsync((long)Step.TotalMilliseconds);
            await page.WaitForTimeoutAsync(300);
        }

        var to = await page.EvaluateAsync<double>("() => Date.now()");
        var touches = await page.EvaluateAsync<double[]>("() => window.sourceTouches");
        var longest = 0d;
        var last = from;
        foreach (var at in touches.Where(at => at > from && at <= to).Order())
        {
            longest = Math.Max(longest, at - last);
            last = at;
        }

        return TimeSpan.FromMilliseconds(Math.Max(longest, to - last));
    }

    private static async Task BrowseAsync(IPage page)
    {
        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#dialog [data-action=\"browse-to\"][data-path=\"photos\"]")).ToBeVisibleAsync();
    }

    private static ConcurrentQueue<ServiceCommand> Recorded(DomHarness harness, Func<ServiceCommand, ServiceResult> service)
    {
        var sent = new ConcurrentQueue<ServiceCommand>();
        harness.Clients.Client.Respond = command =>
        {
            sent.Enqueue(command);
            return service(command);
        };
        return sent;
    }

    private static async Task ShowAsync(IPage page, string view)
    {
        await page.EvaluateAsync($"location.hash = '#{view}'");
        await Expect(page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First).ToBeVisibleAsync();
    }

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();

        // Each command naming the source is noted at the page's own time: the
        // service's clock does not move on with the page's.
        await page.AddInitScriptAsync(
            """
            window.sourceTouches = [];
            const send = window.fetch;
            window.fetch = function (resource, init) {
              try {
                const command = JSON.parse(init?.body ?? "null");
                if (command?.command === "list_directory" && command.source === "src-1") window.sourceTouches.push(Date.now());
              } catch { }
              return send.apply(this, arguments);
            };
            """);
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations:
                        [
                            new DestinationStatusDescriptor(
                                "vault", "local-path", "in-sync", now, null, "independent", "verified",
                                BaselineCompletedAt: now - 86_400_000),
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
                ],
                Deleted: ["old.txt"],
                PreviousSnapshotId: "snap-1"),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], [new FileEntryDescriptor("readme.txt", 42, false)]),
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
                [
                    new NoticeDescriptor("n-1", "drill-overdue:docs", "A drill is overdue.", now, null),
                    new NoticeDescriptor("n-0", "drill-overdue:music", "A drill was overdue.", now - 7_200_000, now - 3_600_000),
                ]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            GetServiceSettingsCommand => new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2),
            GetDiagnosticsCommand => new DiagnosticsResult(
                "information", new Dictionary<string, string> { ["FallbackPlan.Repository"] = "debug" }, DurableSink: true, RetainFiles: 5,
                MaximumFileBytes: 8 * 1024 * 1024, RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
            ReadLogCommand => new LogRecordsResult(
                [
                    new LogRecordDescriptor(
                        1, (long)now, "information", 3730, "FallbackPlan.Agent.AgentHost",
                        "Service listening on the local binding"),
                ],
                NextSequence: 2,
                Dropped: false),
            ListPairingsCommand => new PairingsResult([new PairingDescriptor("fp-peer", "office", "peer", now)]),
            ListPairingInvitesCommand => new PairingInvitesResult(
                [new PairingInviteDescriptor("inv-1", "laptop", "peer", now + 3_600_000, null)]),
            ListReplicaAttributionsCommand => new ReplicaAttributionsResult(
                [new ReplicaAttributionDescriptor("repo-1", "fp-peer", "office", Claimable: true)]),
            ListRestoreReceiptsCommand => new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("run-1", "complete", now, "snap-2", "/restore", 3, 0, 0, 0, 0, Set: "docs")], 1),
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
            RunRestoreCommand => new ApiRestoreResult(1, 0, "/restore/out", "complete", ReceiptPath: "/restore/out/receipt.json"),
            ListReceiptsCommand => new ReceiptsResult(
                [
                    new ReceiptDescriptor(
                        "push", "peer", now, "verified", Verified: true, Problem: null, "fp-peer", "docs", "vault", "repo-1",
                        now, SessionPrefix: null, DeletedCount: null, NotHeld: null, CommittedCount: 2, HeldObjects: 40, HeldBytes: 4096),
                ],
                1),
            DiscoverArchivesCommand discover => new ArchivesDiscoveredResult(
                discover.DestinationName,
                [
                    new DiscoveredArchiveDescriptor(
                        "repo-found-000000", 12, now, "an earlier installation", "c2FsdA==", 65536, 3, 1, "a2V5",
                        SnapshotObjects: 2, HighestPublicationSequence: 2, OwnedBySet: null, SameInstallation: false),
                ],
                []),
            _ => new AcknowledgedResult(),
        };
}
