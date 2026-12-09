using FallbackPlan.Api;
using FallbackPlan.Domain.Status;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The console sets a set's full walk and shows the last one (FR-SNP-012,
/// ADR-0189 Amendment 1). The full walk is set beside the set's schedule, in
/// the same choices: weekly by default (a day until ADR-0189 Amendment 5),
/// every so many minutes, hours or days, or daily at a time. The set's summary says it, an edit always sends what
/// it shows (empty for the default, never the silence that keeps whatever
/// stands), and the new-set wizard's last step takes it with the schedule.
/// A set's card on the overview says when it was last walked in full, and
/// nothing for a set whose backups ask no change journal. It says when the
/// next full walk falls due, or that the next backup walks in full once it
/// has (ADR-0189 Amendment 3). The schedule section asks the service about
/// the full walk as it is typed, and shows a defect before the save refuses
/// it (ADR-0189 Amendment 4). A set's card offers a full walk by hand, which
/// asks for one and not a full backup, and the schedule section says a
/// scheduled set's full walk starts a backup of its own (ADR-0189
/// Amendment 6).
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class FullWalkDomTests
{
    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static DestinationDescriptor Vault =>
        new("dest-1", "vault", "local-path", "/backups", null, null);

    [TestMethod]
    public async Task AnExistingSet_SaysWhenItIsWalkedInFull_AndItsScheduleSectionChangesIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set() with { Schedule = "every 1h", FullWalk = "daily at 02:00" }]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);
        await Expect(page.Locator("#set-summary")).ToContainTextAsync("walked in full daily at 02:00");

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("input[name=fw-mode][value=daily]")).ToBeCheckedAsync();
        await Expect(page.Locator("#fw-time")).ToHaveValueAsync("02:00");
        await page.CheckAsync("input[name=fw-mode][value=every]");
        await page.FillAsync("#fw-n", "7");
        await page.SelectOptionAsync("#fw-unit", "d");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await Expect(page.Locator("#set-summary")).ToContainTextAsync("walked in full every 7 days");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.AreEqual("every 7d", upsert.Set.FullWalk);
        Assert.AreEqual("every 1h", upsert.Set.Schedule, "the set's schedule is its own");
    }

    [TestMethod]
    public async Task AnExistingSet_PutBackToTheDefault_SendsTheEmptyThatClearsIt()
    {
        // Contract 1.82: null keeps what stands, so the default has to be
        // spoken as empty.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set() with { FullWalk = "every 3d" }]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("input[name=fw-mode][value=every]")).ToBeCheckedAsync();
        await Expect(page.Locator("#fw-n")).ToHaveValueAsync("3");
        await page.CheckAsync("input[name=fw-mode][value=default]");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await Expect(page.Locator("#set-summary")).ToContainTextAsync("walked in full weekly (the default)");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.AreEqual(string.Empty, upsert.Set.FullWalk);
    }

    [TestMethod]
    public async Task AnEditThatLeavesTheFullWalkAlone_SendsWhatTheSetHas()
    {
        // The editor shows the full walk, so it says what it shows: a rename
        // carries the set's own, and a set naming none sends the default.
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets:
        [
            Wire.Set() with { FullWalk = "every 6h" },
            Wire.Set("photos", new string('b', 32)),
        ]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);
        await page.ClickAsync("[data-action=\"sec-name\"]");
        await page.FillAsync("#set-name", "documents");
        await page.ClickAsync("[data-action=\"sec-save\"]");
        await page.ClickAsync("[data-action=\"set-confirm-all\"]");
        Assert.AreEqual("every 6h", (await harness.ReceivedAsync<UpsertBackupSetCommand>()).Set.FullWalk);

        var photos = await OpenSummaryAsync(harness, context, "photos");
        await Expect(photos.Locator("#set-summary")).ToContainTextAsync("walked in full weekly (the default)");
        await photos.ClickAsync("[data-action=\"sec-name\"]");
        await photos.FillAsync("#set-name", "pictures");
        await photos.ClickAsync("[data-action=\"sec-save\"]");
        await photos.ClickAsync("[data-action=\"set-confirm-all\"]");
        var renamed = await harness.ReceivedAsync<UpsertBackupSetCommand>(upsert => upsert.Set.Name == "pictures");
        Assert.AreEqual(string.Empty, renamed.Set.FullWalk);
    }

    [TestMethod]
    public async Task TheNewSetWizard_TakesTheFullWalkOnItsLastStep()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        await page.FillAsync("#set-name", "docs");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.CheckAsync("[data-dest-check=\"vault\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");
        await page.ClickAsync("[data-action=\"wiz-next\"]");

        var step = page.Locator("#set-editor");
        await Expect(step).ToHaveAttributeAsync("data-section", "other");
        await Expect(page.Locator("input[name=fw-mode][value=default]")).ToBeCheckedAsync();
        await Expect(page.Locator("label:has(input[name=fw-mode][value=default])")).ToHaveTextAsync("weekly (the default)");
        await page.CheckAsync("input[name=fw-mode][value=daily]");
        await page.FillAsync("#fw-time", "01:30");
        await page.ClickAsync("[data-action=\"wiz-create\"]");

        var upsert = await harness.ReceivedAsync<UpsertBackupSetCommand>();
        Assert.AreEqual("daily at 01:30", upsert.Set.FullWalk);
    }

    [TestMethod]
    public async Task Overview_ASetsCard_SaysWhenItWasLastWalkedInFull_AndOneThatAsksNoJournalSaysNothing()
    {
        var now = NowMs;
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], LastFullWalkAt: now - (3 * 3_600_000)),
                    new BackupSetStatusDescriptor(
                        "photos", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: []),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var docs = page.Locator("details.set[data-set=\"docs\"]");
        await docs.Locator("summary").ClickAsync();
        await Expect(docs).ToContainTextAsync("walked in full 3 h ago");

        var photos = page.Locator("details.set[data-set=\"photos\"]");
        await photos.Locator("summary").ClickAsync();
        await Expect(photos).Not.ToContainTextAsync("walked in full");
    }

    [TestMethod]
    public async Task Overview_ASetsCard_SaysWhenItsNextFullWalkFallsDue_OrThatTheNextBackupWalksInFull()
    {
        var now = NowMs;
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], LastFullWalkAt: now - (3 * 3_600_000), NextFullWalkAt: now + (21 * 3_600_000)),
                    new BackupSetStatusDescriptor(
                        "photos", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], LastFullWalkAt: now - (25 * 3_600_000), NextFullWalkAt: now),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);

        var docs = page.Locator("details.set[data-set=\"docs\"]");
        await docs.Locator("summary").ClickAsync();
        await Expect(docs).ToContainTextAsync("walked in full 3 h ago, next in 21 h");

        var photos = page.Locator("details.set[data-set=\"photos\"]");
        await photos.Locator("summary").ClickAsync();
        await Expect(photos).ToContainTextAsync("walked in full 25 h ago; the next backup walks in full");
    }

    [TestMethod]
    public async Task Overview_ASetsCard_OffersAFullWalk_WhichAsksForOne_NotAFullBackup()
    {
        // ADR-0189 Amendment 6, contract 1.112: every folder walked, and no
        // file that did not change read again.
        var now = NowMs;
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            GetStatusCommand => new StatusResult(
                "vm",
                [
                    new BackupSetStatusDescriptor(
                        "docs", new BackupSetStatus(ProtectionState.Protected, null, []), NextRun: null,
                        Destinations: [], LastFullWalkAt: now - (3 * 3_600_000)),
                ],
                now,
                []),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            RunBackupCommand => new JobAcceptedResult("job-9"),
            _ => new AcknowledgedResult(),
        };

        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(harness.TokenedUrl);
        // A set alone on the overview opens on its own.
        var walk = page.Locator("details.set[data-set=\"docs\"] [data-action=\"backup-walk\"]");
        await Expect(walk).ToHaveTextAsync("Walk every folder");
        await walk.ClickAsync();

        var queued = await harness.ReceivedAsync<RunBackupCommand>();
        Assert.AreEqual("docs", queued.SetName);
        Assert.IsTrue(queued.WalkInFull);
        Assert.IsFalse(queued.Full);
        await Expect(page.GetByText("Full walk of 'docs' queued as job job-9")).ToBeVisibleAsync();
        Assert.AreEqual("#jobs", await page.EvaluateAsync<string>("location.hash"));
    }

    [TestMethod]
    public async Task TheScheduleSection_SaysAScheduledSetsFullWalkStartsABackupOfItsOwn()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(sets: [Wire.Set() with { Schedule = "daily at 02:00" }]);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);

        await page.ClickAsync("[data-action=\"sec-schedule\"]");

        var section = page.Locator("#set-editor");
        await Expect(section).ToContainTextAsync("When it falls due, a set with a schedule starts a backup that walks in full");
        await Expect(section).ToContainTextAsync("a set backed up only by hand walks in full at its next backup");
        await Expect(section).Not.ToContainTextAsync("starts no backup of its own");
    }

    [TestMethod]
    public async Task TheScheduleSection_AsksAboutTheFullWalkAsItIsTyped_AndShowsWhatTheServiceSays()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = Service(sets: [Wire.Set() with { FullWalk = "every 7d" }]);
        harness.Clients.Client.Respond = command => command is ValidateSetDraftCommand { FullWalk: "every xd" }
            ? new SetDraftValidationResult(["The full walk 'every xd' does not read."], [])
            : service(command);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenSummaryAsync(harness, context);

        await page.ClickAsync("[data-action=\"sec-schedule\"]");
        await Expect(page.Locator("input[name=fw-mode][value=every]")).ToBeCheckedAsync();

        // The dialog asks once as it opens; that answer is waited out, or
        // its debounce would carry the typing below and prove nothing of it.
        await harness.ReceivedAsync<ValidateSetDraftCommand>(draft => draft.FullWalk == "every 7d");

        // Typed, not filled: a key fires only input, as a person's typing
        // does until they leave the field.
        await page.Locator("#fw-n").SelectTextAsync();
        await page.Keyboard.TypeAsync("x");

        await harness.ReceivedAsync<ValidateSetDraftCommand>(draft => draft.FullWalk == "every xd");
        await Expect(page.Locator("#draft-defects")).ToContainTextAsync("The full walk 'every xd' does not read.");

        // Leaving the field asks again; that answer too is waited out, so
        // the choice below is what asks.
        await page.Keyboard.PressAsync("Tab");
        await DraftsAsync(harness, "every xd", 2);

        // Choosing another of the full walk's choices asks again, and the
        // defect goes with the answer that no longer names it.
        await page.CheckAsync("input[name=fw-mode][value=daily]");
        await harness.ReceivedAsync<ValidateSetDraftCommand>(draft => draft.FullWalk == "daily at 02:00");
        await Expect(page.Locator("#draft-defects")).Not.ToContainTextAsync("The full walk");
    }

    private static async Task DraftsAsync(DomHarness harness, string fullWalk, int count)
    {
        var deadline = Environment.TickCount64 + 30_000;
        while (harness.Clients.Client.Received.OfType<ValidateSetDraftCommand>().Count(draft => draft.FullWalk == fullWalk) < count)
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail($"The console never sent {count} drafts with the full walk '{fullWalk}'.");
            }

            await Task.Delay(50);
        }
    }

    private static Func<ServiceCommand, ServiceResult> Service(IReadOnlyList<BackupSetDescriptor>? sets = null) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListDestinationsCommand => new DestinationsResult([Vault]),
            ListBackupSetsCommand => new BackupSetsResult(sets ?? []),
            BrowseFoldersCommand { Path: null } => new FolderListingResult(
                null, null, [new FolderDescriptor("data", "/data", false, false)], []),
            BrowseFoldersCommand => new FolderListingResult("/data", null, [], []),
            ValidateSetDraftCommand => new SetDraftValidationResult([], []),
            UpsertBackupSetCommand => new ConfigurationChangeResult(["The set is saved."]),
            _ => new AcknowledgedResult(),
        };

    private static async Task<IPage> OpenSummaryAsync(DomHarness harness, IBrowserContext context, string name = "docs")
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#config");
        await page.ClickAsync($"[data-action=\"cfg-edit-set\"][data-name=\"{name}\"]");
        await Expect(page.Locator("#set-summary")).ToBeVisibleAsync();
        return page;
    }
}
