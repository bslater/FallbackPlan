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
/// The twenty-sixth rule of NFR-UX-001's automated audit, WCAG 2.2's timing
/// adjustable (2.2.1), for the console's toasts: what the console says in
/// answer to an action stays on show until the person lets it go (ADR-0036
/// Amendment 31). A toast, a refusal among them, is still there an hour after
/// it came, and each has its own control, named Dismiss and described by what
/// the toast says, that lets it go from the keyboard and gives focus to the
/// next toast's control, or back to where it was. A toast that arrives while a
/// dialog is open, or is on show when one opens, sits in the dialog, where its
/// control can be reached, rather than over the dialog, which leaves
/// everything outside it inert. It stays as the dialog moves to its next
/// screen, and the dialog leaves room for the toasts, so none stands over what
/// it holds. When the dialog closes, the toasts it held stay on show. This
/// does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ToastDomTests
{
    private static readonly TimeSpan AnHour = TimeSpan.FromHours(1);

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task AToast_StaysOnShow_UntilItsOwnControlLetsItGo_AndFocusGoesBack()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await RevokeAsync(page);
        var toast = page.Locator("#toasts .toast.ok").Filter(new() { HasText = "Invite revoked." });
        await Expect(toast).ToBeVisibleAsync();

        await page.Clock.FastForwardAsync((long)AnHour.TotalMilliseconds);
        await page.WaitForTimeoutAsync(300);
        await Expect(toast).ToBeVisibleAsync();

        var before = page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]");
        await before.FocusAsync();
        var letGo = toast.GetByRole(AriaRole.Button, new() { Name = "Dismiss", Exact = true });
        await Expect(letGo).ToHaveAccessibleDescriptionAsync("Invite revoked.");
        await letGo.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(toast).ToHaveCountAsync(0);
        await Expect(before).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task ARefusalRaisedOverADialog_StaysInTheDialog_AndCanBeLetGoThere()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, refuseRevoke: true);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]"));
        var dialog = page.Locator("#dialog");
        var go = dialog.Locator("[data-action=\"invite-revoke-go\"]");
        await PressAsync(page, go);
        await PressAsync(page, go);

        var first = page.Locator("#toasts .toast.bad").Filter(new() { HasText = "Refusal 1." });
        var second = page.Locator("#toasts .toast.bad").Filter(new() { HasText = "Refusal 2." });
        await Expect(first).ToBeVisibleAsync();
        await Expect(second).ToBeVisibleAsync();
        await Expect(dialog.Locator("#toasts")).ToHaveCountAsync(1);
        await page.Clock.FastForwardAsync((long)AnHour.TotalMilliseconds);
        await page.WaitForTimeoutAsync(300);
        await Expect(first).ToBeVisibleAsync();
        await Expect(second).ToBeVisibleAsync();

        // Letting one go from the keyboard moves on to the next, so a person
        // can let them all go without leaving the keys.
        await first.GetByRole(AriaRole.Button).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(first).ToHaveCountAsync(0);
        await Expect(second.GetByRole(AriaRole.Button)).ToBeFocusedAsync();

        await second.GetByRole(AriaRole.Button).ClickAsync(new() { Timeout = 5_000 });
        await Expect(second).ToHaveCountAsync(0);
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(go).ToBeFocusedAsync();
    }

    [TestMethod]
    public async Task AToastInADialog_StaysThere_AsTheDialogMovesToItsNextScreen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"invite-open\"]"));
        var dialog = page.Locator("#dialog");
        var issue = dialog.Locator("[data-action=\"invite-create\"]");
        await PressAsync(page, issue);
        var warning = dialog.Locator("#toasts .toast.warn").Filter(new() { HasText = "Name the peer this invite is for." });
        await Expect(warning).ToBeVisibleAsync();

        await dialog.Locator("#inv-label").FillAsync("anna's laptop");
        await PressAsync(page, issue);
        await Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = "Invite issued" })).ToBeVisibleAsync();
        await Expect(warning).ToBeVisibleAsync();
        await warning.GetByRole(AriaRole.Button).ClickAsync(new() { Timeout = 5_000 });
        await Expect(warning).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task AToastOnShowWhenADialogOpens_CanBeReachedInIt_AndIsBackOnThePageWhenItCloses()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await RevokeAsync(page);
        var toast = page.Locator("#toasts .toast.ok").Filter(new() { HasText = "Invite revoked." });
        await Expect(toast).ToBeVisibleAsync();

        var dialog = page.Locator("#dialog");
        await PressAsync(page, page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]"));
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator("#toasts")).ToHaveCountAsync(1);
        await toast.GetByRole(AriaRole.Button).FocusAsync();
        await Expect(toast.GetByRole(AriaRole.Button)).ToBeFocusedAsync();

        await PressAsync(page, dialog.Locator("[data-action=\"close-dialog\"]").Last);
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.Locator("body > #toasts")).ToHaveCountAsync(1);
        await Expect(toast).ToBeVisibleAsync();
        await toast.GetByRole(AriaRole.Button).ClickAsync(new() { Timeout = 5_000 });
        await Expect(toast).ToHaveCountAsync(0);
    }

    [TestMethod]
    public async Task ADialog_LeavesRoomForTheToasts()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, refuseRevoke: true);
        await using var context = await BrowserSession.NewContextAsync(800, 480);
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await PressAsync(page, page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]"));
        var go = page.Locator("#dialog [data-action=\"invite-revoke-go\"]");
        for (var refusal = 1; refusal <= 4; refusal++)
        {
            await PressAsync(page, go);
            await Expect(page.Locator("#toasts .toast.bad").Filter(new() { HasText = $"Refusal {refusal}." })).ToBeVisibleAsync();
        }

        var overlap = await page.EvaluateAsync<double>(
            """
            () => {
              const dialog = document.getElementById("dialog").getBoundingClientRect();
              const toasts = document.getElementById("toasts").getBoundingClientRect();
              const wide = Math.min(dialog.right, toasts.right) - Math.max(dialog.left, toasts.left);
              const tall = Math.min(dialog.bottom, toasts.bottom) - Math.max(dialog.top, toasts.top);
              return wide > 0 && tall > 0 ? tall : 0;
            }
            """);
        Assert.AreEqual(0, overlap, $"the toasts stand {overlap} pixels over the dialog");
    }

    private static async Task RevokeAsync(IPage page)
    {
        await ShowAsync(page, "config");
        var dialog = page.Locator("#dialog");
        await PressAsync(page, page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]"));
        await PressAsync(page, dialog.Locator("[data-action=\"invite-revoke-go\"]"));
        await Expect(dialog).ToBeHiddenAsync();
    }

    private static async Task PressAsync(IPage page, ILocator control)
    {
        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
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

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#view-overview").GetByText("docs").First).ToBeVisibleAsync();
        return page;
    }

    private static Func<ServiceCommand, ServiceResult> Service(ulong now, bool refuseRevoke = false)
    {
        var refusals = 0;
        return command => command switch
        {
            CreatePairingInviteCommand => new PairingInviteResult("code-1", "inv-2", now + 86_400_000, null, null),
            RevokePairingInviteCommand when refuseRevoke =>
                new ServiceError(ServiceErrorReason.Refused, $"Refusal {Interlocked.Increment(ref refusals)}."),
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
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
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
}
