using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Domain.Status;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The sixteenth rule of NFR-UX-001's automated audit, WCAG 2.2's name, role,
/// value (4.1.2) for the state of being current: where a person is in the
/// console is said as well as shown (ADR-0036 Amendment 20). The section on
/// show in the nav says it is the page, and the step each of the three
/// wizards is at says it is the step: set-up, a new set and a restore. Each
/// is checked at every section and every step a person reaches. The check is
/// shown to find a place shown but not said, a place said as the wrong kind,
/// and a place said but not shown, and to pass over a list that says its
/// place and anything behind an open modal dialog. This does not establish
/// NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class CurrentPlaceDomTests
{
    private static readonly string[] Views = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

    private const string StrongPassphrase = "Vault-Door-19-Kestrel-Harbour";

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task TheCheck_FindsAPlaceShownButNotSaid_SaidAsTheWrongKind_OrSaidButNotShown_AndOnlyThat()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "diagnostics");

        await page.EvaluateAsync(
            """
            () => document.body.insertAdjacentHTML("beforeend", `
              <div class="rst-steps" id="probe-unsaid"><span class="rst-step now">probe unsaid</span><span class="rst-step">probe other</span></div>
              <div class="rst-steps" id="probe-kind"><span class="rst-step now" aria-current="page">probe kind</span></div>
              <div class="rst-steps" id="probe-stale"><span class="rst-step" aria-current="step">probe stale</span><span class="rst-step now" aria-current="step">probe here</span></div>
              <div class="rst-steps" id="probe-said"><span class="rst-step done">probe done</span><span class="rst-step now" aria-current="step">probe said</span></div>
              <div class="rst-steps" aria-hidden="true"><span class="rst-step now">probe hidden</span></div>`)
            """);

        var everything = await CurrentPlace.UnsaidAsync(page);
        var found = everything.Where(line => line.Contains("probe", StringComparison.Ordinal)).ToList();
        var all = string.Join(Environment.NewLine, everything);
        _ = Assert.ContainsSingle(found.Where(line => line == "shown as the place but not said | .rst-steps \"probe unsaid\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "said as page where step is meant | .rst-steps \"probe kind\""), all);
        _ = Assert.ContainsSingle(found.Where(line => line == "said as the place but not shown | .rst-steps \"probe stale\""), all);
        Assert.HasCount(3, found, all);

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.textContent = "a dialog with no steps";
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await CurrentPlace.UnsaidAsync(page);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    [TestMethod]
    public async Task TheSectionsNav_SaysWhichSectionIsOnShow_AsEachIsShown()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var unsaid = new List<string>();
        foreach (var view in Views)
        {
            await ShowAsync(page, view);
            unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"{view}: {found}"));
            var current = page.Locator("#nav a[aria-current=\"page\"]");
            await Expect(current).ToHaveCountAsync(1);
            await Expect(current).ToHaveAttributeAsync("data-view", view);
        }

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }

    [TestMethod]
    public async Task TheSetUpCeremony_SaysWhichStepItIsAt_AtEachStep()
    {
        await using var harness = await DomHarness.StartAsync();
        var provisioned = false;
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => SetUp(provisioned ? "users_required" : "setup_required"),
            ProvisionInstallationCommand => Provision(),
            _ => new AcknowledgedResult(),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var unsaid = new List<string>();
        var step = page.Locator("#setup .rst-step[aria-current=\"step\"]");
        await Expect(page.Locator("#setup-ack")).ToBeVisibleAsync();
        unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"1: {found}"));
        await Expect(step).ToHaveTextAsync("What this is");

        await page.CheckAsync("#setup-ack");
        await page.ClickAsync("[data-action=\"setup-begin\"]");
        await Expect(page.Locator("#setup-pass")).ToBeVisibleAsync();
        unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"2: {found}"));
        await Expect(step).ToHaveTextAsync("Passphrase");

        await page.FillAsync("#setup-pass", StrongPassphrase);
        await page.FillAsync("#setup-confirm", StrongPassphrase);
        var finish = page.Locator("[data-action=\"setup-finish\"]");
        await Expect(finish).ToBeEnabledAsync();
        await finish.ClickAsync();
        await Expect(page.Locator("#setup-user")).ToBeVisibleAsync();
        unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"3: {found}"));
        await Expect(step).ToHaveTextAsync("Account");

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));

        ServiceResult Provision()
        {
            provisioned = true;
            return new ConfigurationChangeResult(["This installation is set up."]);
        }
    }

    [TestMethod]
    public async Task TheNewSetWizard_SaysWhichStepItIsAt_AtEachStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context, expectSet: false);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var editor = page.Locator("#set-editor");
        var step = page.Locator("#dialog .rst-step[aria-current=\"step\"]");
        var unsaid = new List<string>();
        var sections = new[] { "name", "sources", "destinations", "exclusions", "retention", "other" };
        for (var at = 0; at < sections.Length; at++)
        {
            await Expect(editor).ToHaveAttributeAsync("data-section", sections[at]);
            unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"{sections[at]}: {found}"));
            await Expect(step).ToHaveCountAsync(1);
            Assert.StartsWith($"{at + 1}. ", await step.TextContentAsync());
            switch (sections[at])
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await Expect(editor).ToContainTextAsync("data");
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            if (at < sections.Length - 1)
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }

    [TestMethod]
    public async Task TheRestoreWizard_SaysWhichStepItIsAt_AtEachStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();

        var step = page.Locator("#dialog .rst-step[aria-current=\"step\"]");
        var unsaid = new List<string>();
        async Task AtAsync(int number, string name)
        {
            await Expect(step).ToHaveTextAsync($"{number}. {name}");
            unsaid.AddRange((await CurrentPlace.UnsaidAsync(page)).Select(found => $"{number}: {found}"));
        }

        await Expect(page.Locator("#rst-passphrase")).ToBeVisibleAsync();
        await AtAsync(1, "Unlock");
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await AtAsync(2, "Source");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await AtAsync(3, "Date");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await AtAsync(4, "Files");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#rst-output", "/restore/out");
        await AtAsync(5, "Target");
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-run-go")).ToBeVisibleAsync();
        await AtAsync(6, "Restore");

        Assert.IsEmpty(unsaid, string.Join(Environment.NewLine, unsaid));
    }

    private static ServiceDescriptionResult SetUp(string setupState) =>
        new(
            "1.18", "test", "vm", "/state", false, 0,
            ArchivesRoot: "/archives",
            RestoreGrantRecipient: Convert.ToHexStringLower(
                ContentSealing.PublicKeyOf(RandomNumberGenerator.GetBytes(32))),
            SetupState: setupState,
            DeviceId: "00112233445566778899aabbccddeeff");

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
                ]),
            BrowseFoldersCommand { Path: "/data" } => new FolderListingResult(
                "/data", "", [new FolderDescriptor("docs", "/data/docs", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [new FolderDescriptor("data", "/data", false, false), new FolderDescriptor(".cache", "/.cache", true, false)],
                []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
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
