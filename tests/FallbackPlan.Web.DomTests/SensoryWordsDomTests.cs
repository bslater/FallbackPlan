using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.TextSpacingDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The forty-second rule of NFR-UX-001's automated audit, WCAG 2.2's sensory
/// characteristics (1.3.3): what the console says leans on no sense alone
/// (ADR-0036 Amendment 50). Every place <see cref="EveryPlace"/> walks is
/// read as the installation's owner sees it, with the places a pointer is
/// said from: the configuration with nothing declared, the banner of a
/// service gone, a set's save and what it did, and a kept plan held now. A
/// word of where something is drawn, of its colour, shape or size, or of a
/// sound may only be one of the uses <see cref="SensoryWords"/> lists; a
/// pointer among them leads to what it names, both as read and as drawn.
/// Where the console once said "see the message above" of a refusal shown
/// at the window's foot, a backup that would not open, a source that would
/// not open and a kept plan not made again say the service's reason where
/// the person is, and a comparison that could not be made says so without
/// pointing at a list it did not draw. The check is shown to find a colour
/// and a shape word no entry covers, one in a title, a pointer whose target
/// comes before it in the document and one whose target is drawn above it,
/// and an entry its places never showed. Whether the words chosen read well
/// is left for the manual audit. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class SensoryWordsDomTests
{
    private const string Refusal = "the drive holding it is not mounted (fake)";

    [TestMethod]
    public async Task EveryPlaceTheConsoleShows_LeansOnNoSenseAlone()
    {
        var faults = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var places = 0;
        await EveryPlace.WalkAsync(async (page, where) =>
        {
            places++;
            faults.AddRange(await SensoryWords.FaultsAsync(page, where, seen));
        });

        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        faults.AddRange(SensoryWords.Unseen(seen, SensoryWords.EveryPlace));
        Assert.IsEmpty(faults, $"in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, faults));
    }

    [TestMethod]
    public async Task WithNothingDeclared_AndTheServiceGone_WhatIsSaidBelowIsThere()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = Service(NowMs, []);
        harness.Clients.Client.Respond = command => command is ListDestinationsCommand
            ? new DestinationsResult([])
            : service(command);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        await ShowAsync(page, "config");
        await Expect(page.Locator("#view-config")).ToContainTextAsync("No backup sets yet.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var faults = new List<string>(await SensoryWords.FaultsAsync(page, "the configuration with nothing declared", seen));
        harness.Clients.Unreachable = true;
        await Expect(page.Locator("#stale-banner")).ToBeVisibleAsync();
        await Expect(page.Locator("#stale-banner")).ToContainTextAsync("as of last contact");
        faults.AddRange(await SensoryWords.FaultsAsync(page, "the banner of a service gone", seen));

        faults.AddRange(SensoryWords.Unseen(seen, SensoryWords.NothingDeclared));
        Assert.IsEmpty(faults, string.Join(Environment.NewLine, faults));
    }

    [TestMethod]
    public async Task ABackupOrSourceThatWouldNotOpen_SaysWhyWhereThePersonIs()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = RestoreWizardWalk.Answering(Service(NowMs));
        harness.Clients.Client.Respond = command => command is OpenRestoreSourceCommand
            ? new ServiceError(ServiceErrorReason.Unavailable, Refusal)
            : service(command);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var faults = new List<string>();

        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#gate-said")).ToContainTextAsync(Refusal);
        faults.AddRange(await SensoryWords.FaultsAsync(page, "a backup that would not open", seen));
        await CloseAsync(page);

        await page.Locator("#view-snapshots [data-action=\"restore\"]").First.ClickAsync();
        await page.FillAsync("#rst-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#dialog .warnings")).ToContainTextAsync(Refusal);
        faults.AddRange(await SensoryWords.FaultsAsync(page, "a source that would not open", seen));

        Assert.IsEmpty(faults, string.Join(Environment.NewLine, faults));
    }

    [TestMethod]
    public async Task AKeptPlanHeldNow_LeansOnNoSense_AndOneNotMadeAgainSaysWhyWhereThePersonIs()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var faults = new List<string>();
        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = RestoreKeptPlanDomTests.Fakes();
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await RestoreKeptPlanDomTests.WalkToTheKeptPlanAsync(page, harness, RestoreKeptPlanDomTests.KeptFile());
            await Expect(page.Locator("#rst-kept-go")).ToBeVisibleAsync();
            faults.AddRange(await SensoryWords.FaultsAsync(page, "a kept plan held", seen));
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            var fakes = RestoreKeptPlanDomTests.Fakes();
            harness.Clients.Client.Respond = command => command is PlanRestoreCommand
                ? new ServiceError(ServiceErrorReason.Unavailable, Refusal)
                : fakes(command);
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await RestoreKeptPlanDomTests.WalkToTheKeptPlanAsync(page, harness, RestoreKeptPlanDomTests.KeptFile());
            await Expect(page.Locator("#dialog .dlg-sub")).ToContainTextAsync(Refusal);
            faults.AddRange(await SensoryWords.FaultsAsync(page, "a kept plan not made again", seen));
        }

        faults.AddRange(SensoryWords.Unseen(seen, SensoryWords.KeptPlanHeld));
        Assert.IsEmpty(faults, string.Join(Environment.NewLine, faults));
    }

    [TestMethod]
    public async Task ASetsChange_SaysWhatItCannotCompare_AndWhatItsSaveDid_WithoutPointingAway()
    {
        await using var harness = await DomHarness.StartAsync();
        var service = Service(NowMs);
        harness.Clients.Client.Respond = command => command switch
        {
            PreviewSetChangesCommand => new ServiceError(ServiceErrorReason.Unavailable, Refusal),
            UpsertBackupSetCommand => new ConfigurationChangeResult(["Backup set 'docs' saved; nothing else changed."]),
            _ => service(command),
        };
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var faults = new List<string>();

        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-exclusions\"]");
        await page.FillAsync("#rule-new", "*.iso");
        await page.ClickAsync("#dialog [data-action=\"rule-add-raw\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-save\"]");
        await page.ClickAsync("#dialog [data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#set-confirm")).ToContainTextAsync(Refusal);
        faults.AddRange(await SensoryWords.FaultsAsync(page, "a change that could not be compared", seen));
        await page.ClickAsync("#dialog [data-action=\"set-save-back\"]");
        await CloseAsync(page);

        await page.ClickAsync("#view-config [data-action=\"cfg-edit-set\"][data-name=\"docs\"]");
        await page.ClickAsync("#dialog [data-action=\"sec-other\"]");
        await page.FillAsync("#set-priority", "5");
        await page.ClickAsync("#dialog [data-action=\"sec-save\"]");
        await page.ClickAsync("#dialog [data-action=\"set-confirm-all\"]");
        await Expect(page.Locator("#dialog pre.report")).ToContainTextAsync("nothing else changed");
        faults.AddRange(await SensoryWords.FaultsAsync(page, "what a set's save did", seen));

        faults.AddRange(SensoryWords.Unseen(seen, SensoryWords.SetSaved));
        Assert.IsEmpty(faults, string.Join(Environment.NewLine, faults));
    }

    [TestMethod]
    public async Task TheCheck_FindsAWordNoEntryCovers_APointerLeadingNowhere_AndAnEntryNotSeen()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        await page.SetContentAsync(
            """
            <main id="view-jobs">
              <p>Press the green button, then the round one.</p>
              <button title="the arrow beside it">Go</button>
              <p>error and above</p>
              <p>Live progress streams from the service; the list below is its authoritative job record.</p>
              <div class="card">History</div>
            </main>
            """);
        var faults = await SensoryWords.FaultsAsync(page, "planted", seen);
        Assert.HasCount(4, faults, string.Join(Environment.NewLine, faults));
        Assert.ContainsSingle(faults.Where(fault => fault.Contains("'green'", StringComparison.Ordinal)));
        Assert.ContainsSingle(faults.Where(fault => fault.Contains("'round'", StringComparison.Ordinal)));
        Assert.ContainsSingle(faults.Where(fault => fault.Contains("'arrow'", StringComparison.Ordinal)));
        Assert.ContainsSingle(faults.Where(fault => fault.Contains("'beside'", StringComparison.Ordinal)));
        CollectionAssert.IsSubsetOf(new[] { "log levels", "the job record" }, seen.ToArray());

        await page.SetContentAsync(
            """
            <main id="view-jobs">
              <div class="card">History</div>
              <p>Live progress streams from the service; the list below is its authoritative job record.</p>
            </main>
            """);
        var before = Assert.ContainsSingle(await SensoryWords.FaultsAsync(page, "planted", seen));
        Assert.Contains("points below", before, StringComparison.Ordinal);

        await page.SetContentAsync(
            """
            <main id="view-jobs" style="display: flex; flex-direction: column-reverse">
              <p>Live progress streams from the service; the list below is its authoritative job record.</p>
              <div class="card">History</div>
            </main>
            """);
        var drawnAbove = Assert.ContainsSingle(await SensoryWords.FaultsAsync(page, "planted", seen));
        Assert.Contains("points below", drawnAbove, StringComparison.Ordinal);

        var unseen = SensoryWords.Unseen(seen, SensoryWords.EveryPlace);
        Assert.Contains("'the log's ring' was not seen in every place", string.Join(Environment.NewLine, unseen), StringComparison.Ordinal);
        Assert.IsFalse(unseen.Any(fault => fault.Contains("'log levels'", StringComparison.Ordinal)), string.Join(Environment.NewLine, unseen));
        Assert.IsTrue(
            SensoryWords.Entries.All(entry => (entry.Sense is null) != (entry.Target is null)),
            "every entry either says what it means off the screen or names what it leads to");
    }
}
