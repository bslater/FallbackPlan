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
/// The twenty-fourth rule of NFR-UX-001's automated audit, WCAG 2.2's error
/// prevention for data (3.3.4): what the console does that deletes or
/// changes what is kept beyond having it back, it asks first, in a dialog
/// that names what will go, and does only once that is answered (ADR-0036
/// Amendment 29). Every control in every view, once what it fetched has
/// arrived, is pressed from the keyboard, and none sends a command that
/// deletes a set, a destination or a snapshot, lets retention delete, lets a
/// restore's run or receipt go, revokes an invite, ends a pairing, retires a
/// staging archive, re-points or acknowledges a replica or upgrades a set's
/// format. Revoking an invite asks first, names the invite, sends nothing
/// when cancelled, and revokes that invite once confirmed. The check is
/// shown to find a control in a view that sends such a command as it is
/// pressed, and to pass over one that opens a dialog asking first. This
/// does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ErrorPreventionDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsAControlInAViewThatLosesSomethingAsItIsPressed_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "diagnostics");
        await page.EvaluateAsync(
            """
            () => document.getElementById("main").insertAdjacentHTML("beforeend",
              `<section id="probe">
                 <button type="button" id="probe-loses" class="btn small" data-action="cfg-delete-dest-go" data-name="vault">Remove now</button>
                 <button type="button" id="probe-asks" class="btn small" data-action="cfg-delete-dest" data-name="vault">Delete…</button>
               </section>`)
            """);

        var found = await LossesAsync(page, "diagnostics", sent, "#probe");

        Assert.AreEqual(
            "diagnostics: button#probe-loses[data-action=\"cfg-delete-dest-go\"][data-name=\"vault\"] sent DeleteDestinationCommand",
            Assert.ContainsSingle(found),
            string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EveryControlInEveryView_LosesNothing_AsItIsPressed()
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var found = new List<string>();
        var pressed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var view in Views)
        {
            found.AddRange(await LossesAsync(page, view, sent, pressed: pressed));
        }

        var unreached = new[] { "cfg-delete-set", "cfg-delete-dest", "delete-snapshot", "retention-apply", "forget-receipt", "unpair-open", "invite-revoke" }
            .Where(action => !pressed.Contains(action)).ToList();
        Assert.IsEmpty(unreached, "the views did not offer: " + string.Join(", ", unreached));
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task RevokingAnInvite_AsksFirst_NamingTheInvite_AndRevokesItOnlyOnceConfirmed()
    {
        await using var harness = await DomHarness.StartAsync();
        var sent = Recorded(harness, Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        var revoke = page.Locator("#view-config [data-action=\"invite-revoke\"][data-id=\"inv-1\"]");
        var dialog = page.Locator("#dialog");

        await PressAsync(page, revoke);
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Heading).First).ToContainTextAsync("Revoke");
        await Expect(dialog).ToContainTextAsync("laptop");
        Assert.IsFalse(sent.Any(command => command is RevokePairingInviteCommand), "revoked before it was confirmed");

        await PressAsync(page, dialog.Locator("[data-action=\"close-dialog\"]").Last);
        await Expect(dialog).ToBeHiddenAsync();
        Assert.IsFalse(sent.Any(command => command is RevokePairingInviteCommand), "revoked though the dialog was cancelled");

        await PressAsync(page, revoke);
        await PressAsync(page, dialog.Locator("[data-action=\"invite-revoke-go\"]"));
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.Locator("#toasts")).ToContainTextAsync("Invite revoked.");
        Assert.AreEqual("inv-1", Assert.ContainsSingle(sent.OfType<RevokePairingInviteCommand>()).InviteId);
    }

    /// <summary>
    /// Whether a command deletes or changes what is kept beyond having it
    /// back: a dry run of retention or of a snapshot's deletion changes
    /// nothing, and is not one.
    /// </summary>
    private static bool Loses(ServiceCommand command) => command switch
    {
        DeleteSnapshotsCommand deletion => deletion.Apply,
        RetentionCommand retention => retention.Apply,
        DeleteBackupSetCommand or DeleteDestinationCommand or ForgetRestoreRunCommand or ForgetRestoreReceiptCommand
            or RevokePairingInviteCommand or UnpairCommand or RetireStagingCommand or ReattributeReplicaCommand
            or AcknowledgeReplicaClaimCommand or UpgradeSetFormatCommand => true,
        _ => false,
    };

    /// <summary>
    /// Presses each control a view shows from the keyboard, the view drawn
    /// afresh and no dialog open before each, and answers each one that sent
    /// a command that <see cref="Loses"/> something.
    /// </summary>
    private static async Task<IReadOnlyList<string>> LossesAsync(
        IPage page, string view, ConcurrentQueue<ServiceCommand> sent, string? within = null, HashSet<string>? pressed = null)
    {
        var scope = within ?? $"#view-{view}";
        var found = new List<string>();
        await ShowAsync(page, view);
        var count = await SettledCountAsync(page, $"{scope} [data-action]");
        for (var index = 0; index < count; index++)
        {
            await CloseAsync(page);
            await ShowAsync(page, view);
            var control = page.Locator($"{scope} [data-action]").Nth(index);
            if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync())
            {
                continue;
            }

            var name = await NameAsync(control);
            pressed?.Add(await control.GetAttributeAsync("data-action") ?? "");
            sent.Clear();
            await PressAsync(page, control);
            found.AddRange(sent.Where(Loses).Select(command => $"{view}: {name} sent {command.GetType().Name}"));
        }

        await CloseAsync(page);
        return found;
    }

    /// <summary>
    /// How many elements match once two readings agree: a view's rows can
    /// arrive after the control <see cref="ShowAsync"/> waits for.
    /// </summary>
    private static async Task<int> SettledCountAsync(IPage page, string selector)
    {
        var count = -1;
        for (var reading = 0; reading < 20; reading++)
        {
            await SettleAsync(page);
            var now = await page.Locator(selector).CountAsync();
            if (now == count)
            {
                return now;
            }

            count = now;
        }

        return count;
    }

    private static async Task PressAsync(IPage page, ILocator control)
    {
        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await SettleAsync(page);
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

    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    private static async Task CloseAsync(IPage page)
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

    private static async Task ShowAsync(IPage page, string view)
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
    }

    /// <summary>Waits until nothing the page started is still under way.</summary>
    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
    }

    private static Task<string> NameAsync(ILocator control) =>
        control.EvaluateAsync<string>(
            """
            element => element.tagName.toLowerCase() + (element.id ? "#" + element.id : "")
              + [...element.attributes].filter(attribute => attribute.name.startsWith("data-"))
                .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("")
            """);

    private static async Task<IPage> OpenAsync(DomHarness harness, IBrowserContext context, bool expectSet = true)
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
    private static ILocator Controls(IPage page, string view) =>
        page.Locator($"#view-{view}").Locator("button, a, input, select").Filter(new() { Visible = true }).First;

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
