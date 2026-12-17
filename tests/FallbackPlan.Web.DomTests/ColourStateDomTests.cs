using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-sixth rule of NFR-UX-001's automated audit, WCAG 2.2's use of
/// colour (1.4.1): whatever the console draws in the colour of a state, ok,
/// warn, serious or bad, also tells that state by words a person sees and a
/// screen reader speaks, in the element or in the one that holds it, so a
/// step done is marked and named done, the strength of a passphrase is said
/// beside its meter, a draft's defect and its warning each say which they
/// are, an exclusion says it excludes, and the connection's dot is told by
/// the words beside it or drawn in no state colour at all
/// (ADR-0036 Amendment 54). Every place <see cref="EveryPlace"/> walks is
/// read, and so are the places it does not reach: the passphrase's strength
/// at set-up, a draft with a defect, a warning, an exclusion and a root read
/// live, a destination whose drill failed and whose sweep stopped, the count
/// of notices, updates held, a service gone, and the records a service
/// logged at warning with some dropped. Each element is judged by its
/// family in <see cref="StateColours"/>, and an element no family judges, a
/// family no place showed, and a rule of the stylesheet drawing in a state
/// colour that no family names are findings. The check is shown to find a
/// state told by its colour alone, a mark hidden from assistive technology,
/// a dot with no words beside it, an element no family judges and a rule no
/// family names, and to pass over a mark given words, a state said in
/// words, a dot told by the words beside it, what is hidden and every
/// element behind an open modal dialog. Whether the words chosen tell the
/// state well is left for the manual audit. This does not establish
/// NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ColourStateDomTests
{
    /// <summary>The families only the places this class visits itself show.</summary>
    private static readonly string[] OutsideTheWalk =
    [
        "the banner of a service gone", "the count of notices", "a draft's defect", "a draft's warning",
        "a destination's failure", "an exclusion", "the passphrase's strength", "a root read live",
        "records dropped", "a record's level",
    ];

    /// <summary>The families the planted page is judged by.</summary>
    private static readonly StateColours.Family[] Planted =
    [
        new("a pill done", [".pill.done"], null, new Regex(@"\bdone\b", RegexOptions.CultureInvariant)),
        new("a tag", [".tag.bad"], null, null),
        new("a dot", [".c.ok .d"], ".c", new Regex(@"\breachable\b", RegexOptions.CultureInvariant)),
        new("a family of nothing", [".nowhere"], null, null),
    ];

    private const string PlacementRefusal =
        "Destination 'vault' shares a volume with root '/data' — a backup on the drive the files live on dies "
        + "with them. Choose a local destination on a different drive (ADR-0051).";

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [TestMethod]
    public async Task EverythingTheWalkDrawsInAStateColour_TellsItsStateBesides()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var places = 0;
        await EveryPlace.WalkAsync(async (page, where) =>
        {
            places++;
            found.AddRange(await StateColours.FindAsync(page, where, seen));
        });

        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        found.AddRange(StateColours.Unseen(seen, StateColours.Families.Select(f => f.Name).Except(OutsideTheWalk)));
        Assert.IsEmpty(found, $"in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EverythingThePlacesPastTheWalkDrawInAStateColour_TellsItsStateBesides()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = command => command switch
            {
                DescribeServiceCommand => Wire.Describe("setup_required"),
                _ => new AcknowledgedResult(),
            };
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await page.CheckAsync("#setup-ack");
            await page.ClickAsync("[data-action=\"setup-begin\"]");
            await page.FillAsync("#setup-pass", "short");
            await Expect(page.Locator("#setup-strength .meter.meter-too_short")).ToBeVisibleAsync();
            found.AddRange(await StateColours.FindAsync(page, "a passphrase too short", seen));
            await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
            await Expect(page.Locator("#setup-strength .meter.meter-strong")).ToBeVisibleAsync();
            found.AddRange(await StateColours.FindAsync(page, "a strong passphrase", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Watched();
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync(harness.TokenedUrl);
            await Expect(page.Locator("#notices-count")).ToBeVisibleAsync();
            var vault = page.Locator("details.dest[data-dest=\"docs|vault\"]");
            await vault.Locator("> summary").ClickAsync();
            await Expect(vault.Locator(".dest-body b.bad")).ToBeVisibleAsync();
            found.AddRange(await StateColours.FindAsync(page, "a destination whose drill failed and whose sweep stopped", seen));

            var hold = page.Locator("#hold-updates");
            await hold.ClickAsync();
            await Expect(page.Locator("#conn-text")).ToHaveTextAsync("updates held");
            found.AddRange(await StateColours.FindAsync(page, "updates held", seen));
            await hold.ClickAsync();
            await Expect(page.Locator("#conn-text")).ToHaveTextAsync("service reachable");

            harness.Clients.Unreachable = true;
            await Expect(page.Locator("#stale-banner")).ToBeVisibleAsync();
            await Expect(page.Locator("#conn-text")).ToHaveTextAsync("service unreachable");
            found.AddRange(await StateColours.FindAsync(page, "a service gone", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Logged();
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#diagnostics");
            await Expect(page.Locator("table.data tr.lvl-warning")).ToBeVisibleAsync();
            await Expect(page.Locator("#view-diagnostics .dropped")).ToBeVisibleAsync();
            await page.ClickAsync("[data-action=\"set-log-level\"]");
            await Expect(page.Locator("#toasts .toast.bad")).ToBeVisibleAsync();
            found.AddRange(await StateColours.FindAsync(page, "records at warning, some dropped, and a level refused", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Drafting();
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#config");
            var add = page.Locator("[data-action=\"cfg-add-set\"]");
            await Expect(add).ToBeEnabledAsync();
            await add.ClickAsync();
            var step = page.Locator("#set-editor");
            await page.FillAsync("#set-name", "docs");
            await page.ClickAsync("[data-action=\"wiz-next\"]");
            await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
            await page.ClickAsync("[data-action=\"wiz-next\"]");
            await Expect(step).ToHaveAttributeAsync("data-section", "destinations");
            await page.CheckAsync("[data-dest-check=\"vault\"]");
            await Expect(page.Locator("#draft-defects li:not(.advisory)")).ToContainTextAsync("shares a volume");
            await Expect(page.Locator("#draft-defects li.advisory")).ToContainTextAsync("one destination");
            found.AddRange(await StateColours.FindAsync(page, "a draft with a defect and a warning", seen));

            await page.UncheckAsync("[data-dest-check=\"vault\"]");
            await page.CheckAsync("[data-dest-check=\"spare\"]");
            await Expect(page.Locator("#draft-defects li:not(.advisory)")).ToHaveCountAsync(0);
            await page.ClickAsync("[data-action=\"wiz-next\"]");
            await Expect(step).ToHaveAttributeAsync("data-section", "exclusions");
            await page.FillAsync("#rule-new", "*.iso");
            await page.ClickAsync("[data-action=\"rule-add-raw\"]");
            await Expect(page.Locator("#rule-chips .chip.removable")).ToHaveCountAsync(1);
            found.AddRange(await StateColours.FindAsync(page, "a draft's exclusion", seen));

            await page.ClickAsync("[data-action=\"wiz-next\"]");
            await page.ClickAsync("[data-action=\"wiz-next\"]");
            await Expect(step).ToHaveAttributeAsync("data-section", "other");
            await Expect(page.Locator("#volume-report [data-live]")).ToBeVisibleAsync();
            found.AddRange(await StateColours.FindAsync(page, "a draft with a root read live", seen));
        }

        found.AddRange(StateColours.Unseen(seen, OutsideTheWalk));
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EveryRuleOfTheStylesheetThatDrawsInAStateColour_IsNamedByAFamily()
    {
        await using var harness = await DomHarness.StartAsync();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        await Expect(page.Locator("#conn")).ToBeVisibleAsync();

        var unjudged = await StateColours.UnjudgedRulesAsync(page, StateColours.Families);
        Assert.IsEmpty(unjudged, string.Join(Environment.NewLine, unjudged));
    }

    [TestMethod]
    public async Task TheCheck_FindsAStateToldByColourAlone_AColourNoFamilyJudges_AndARuleNoFamilyNames()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync(
            """
            <style>
              :root {
                --ok: rgb(0, 120, 0); --warn: rgb(150, 90, 0); --serious: rgb(180, 60, 0); --bad: rgb(190, 0, 0);
                --ok-soft: rgb(220, 240, 220); --warn-soft: rgb(250, 240, 210);
                --serious-soft: rgb(250, 225, 210); --bad-soft: rgb(250, 220, 220);
              }
              .pill.done { color: var(--ok); }
              .tag.bad { background: var(--bad-soft); color: var(--bad); }
              .c.ok .d { display: inline-block; width: 8px; height: 8px; background: var(--ok); }
              .loose { border-left: 3px solid var(--warn); }
              .orphan { color: var(--serious); }
            </style>
            <main>
              <span class="pill done" id="probe-unsaid">2. Step</span>
              <span class="pill done" id="probe-said">1. Step <span role="img" aria-label="done">✓</span></span>
              <span class="pill done" id="probe-deaf">3. Step <span aria-hidden="true">✓ done</span></span>
              <span class="tag bad" id="probe-mute"><span aria-hidden="true">●</span></span>
              <span class="tag bad" id="probe-worded">failed</span>
              <span class="c ok"><span class="d" id="probe-beside"></span> service reachable</span>
              <span class="c ok"><span class="d" id="probe-alone"></span></span>
              <p class="loose" id="probe-loose">Something</p>
              <span class="pill done" id="probe-gone" hidden>4. Step</span>
              <span class="tag bad" id="probe-invisible" style="visibility: hidden">5. Step</span>
            </main>
            """);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = await StateColours.FindAsync(page, "planted", seen, Planted);
        var all = string.Join(Environment.NewLine, found);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: span#probe-unsaid.pill.done, a pill done, is told by its colour alone — \"2. Step\""), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: span#probe-deaf.pill.done, a pill done, is told by its colour alone — \"3. Step\""), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: span#probe-mute.tag.bad, a tag, is told by its colour alone — \"\""), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: span#probe-alone.d, a dot, is told by its colour alone — \"\""), all);
        _ = Assert.ContainsSingle(
            found.Where(line => line == "planted: p#probe-loose.loose is drawn in a state colour no family judges — \"Something\""), all);
        Assert.HasCount(5, found, all);
        CollectionAssert.AreEquivalent(new[] { "a pill done", "a tag", "a dot" }, seen.ToArray());
        _ = Assert.ContainsSingle(StateColours.Unseen(seen, Planted.Select(f => f.Name)));

        var rules = await StateColours.UnjudgedRulesAsync(page, Planted);
        CollectionAssert.AreEquivalent(
            new[]
            {
                ".loose draws in a state colour and no family names it",
                ".orphan draws in a state colour and no family names it",
                ".nowhere is named by a family but draws no state colour",
            },
            rules.ToArray(),
            string.Join(Environment.NewLine, rules));

        // Behind an open modal dialog, nothing is judged.
        await page.EvaluateAsync(
            """
            () => {
              const modal = document.createElement("dialog");
              modal.innerHTML = `<p>Nothing told here</p>`;
              document.body.append(modal);
              modal.showModal();
            }
            """);
        var behind = await StateColours.FindAsync(page, "behind", seen, Planted);
        Assert.IsEmpty(behind, string.Join(Environment.NewLine, behind));
    }

    /// <summary>
    /// A service with one set, whose destination's last drill failed and
    /// whose sweep stopped, and a notice to read.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Watched() => command => command switch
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
                            "vault", "local-path", "in-sync", NowMs, null, "independent", "verified",
                            DrilledAt: NowMs - 3_600_000, DrillFiles: 3, DrillFailure: "a file did not match its record",
                            DeepSweep: new DeepSweepDescriptor(7, null, Stalls: 2, StalledOn: "blob-1"),
                            FilesHeld: 400, FilesTotal: 400, HoldsNewest: true),
                    ]),
            ],
            NowMs,
            ["The set 'docs' has not been backed up in two days."]),
        ListJobsCommand => new JobsResult([]),
        ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
        ListDestinationsCommand => new DestinationsResult([]),
        _ => new AcknowledgedResult(),
    };

    /// <summary>
    /// A service whose log holds a record at warning with records dropped
    /// before it, and which refuses a change of level.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Logged() => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
        GetDiagnosticsCommand => new DiagnosticsResult(
            "information", new Dictionary<string, string>(),
            DurableSink: true, RetainFiles: 5, MaximumFileBytes: 8 * 1024 * 1024,
            RingCapacity: 2048, OldestSequence: 0, NextSequence: 2),
        ReadLogCommand => new LogRecordsResult(
            [
                new LogRecordDescriptor(
                    1, (long)NowMs, "warning", 3730, "FallbackPlan.Agent.AgentHost", "A destination answered slowly"),
            ],
            NextSequence: 2, Dropped: true),
        SetLogLevelCommand => new ServiceError(ServiceErrorReason.Refused, "The level cannot be changed now."),
        _ => new AcknowledgedResult(),
    };

    /// <summary>
    /// A service a set is drafted against: one folder to tick, two places to
    /// keep it, a draft that names a defect while it keeps a copy on the
    /// folder's own drive and always a warning, and a root it would read live.
    /// </summary>
    private static Func<ServiceCommand, ServiceResult> Drafting() => command => command switch
    {
        DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
        ListDestinationsCommand => new DestinationsResult(
            [new("dest-1", "vault", "local-path", "/backups", null, null), new("dest-2", "spare", "local-path", "/media/spare", null, null)]),
        ListBackupSetsCommand => new BackupSetsResult([]),
        BrowseFoldersCommand { Path: null } => new FolderListingResult(
            null, null, [new FolderDescriptor("data", "/data", false, false)], []),
        BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
        ValidateSetDraftCommand draft => new SetDraftValidationResult(
            draft.Destinations?.Contains("vault") == true ? [PlacementRefusal] : [],
            [],
            Warnings: ["The set is kept at one destination."],
            RootVolumes: [new RootVolumeDescriptor("/data", "/data", "ext4", null, ThroughVolumeSnapshot: false, LiveBecause: "ext4 offers no volume snapshot")]),
        _ => new AcknowledgedResult(),
    };
}
