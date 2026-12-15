using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The twenty-eighth rule of NFR-UX-001's automated audit, WCAG 2.2's
/// redundant entry (3.3.7): what a person has entered in a process of
/// several steps is there again when they come back to it, so nothing is
/// asked twice (ADR-0036 Amendment 33). In the restore wizard, a step left by
/// Back keeps what it held as surely as one left by Continue: the set and
/// the copy chosen to read from, the day chosen, the folder typed and the
/// choices of where the files land and what happens to a file already
/// there. The backup the wizard was opened on gives the set and the day it
/// first shows, and once shown they are the person's: going back past them
/// and on again does not put the backup's back. The set-up ceremony keeps
/// the passphrase typed, and its confirmation, across its Back; the new-set
/// wizard's Back is held by <see cref="NewSetWizardDomTests"/>. This does
/// not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class RedundantEntryDomTests
{
    private const string RightPassphrase = Wire.Passphrase;

    private static ulong NowMs => (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static Func<ServiceCommand, ServiceResult> Service(ulong now) =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner"),
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set(), Wire.Set("photos", id: "set-photos")]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            ListSnapshotsCommand => new SnapshotsResult([Wire.Snapshot(now)]),
            OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                "src-1", "docs", "staging", [Wire.Snapshot(now)], []),
            ListDirectoryCommand => new DirectoryResult(
                "",
                [
                    new DirectoryEntryDescriptor("notes.txt", "file", 42, now, "same"),
                    new DirectoryEntryDescriptor("photos", "directory", 0),
                ]),
            PlanRestoreCommand => new RestorePlanResult(1, 42, []),
            _ => new AcknowledgedResult(),
        };

    /// <summary>The wizard opened on the backup the snapshots view lists, unlocked, at its source step.</summary>
    private static async Task<IPage> OpenAtTheSourceAsync(DomHarness harness, IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{harness.TokenedUrl}#snapshots");
        await page.ClickAsync("[data-action=\"restore\"]");
        await page.FillAsync("#rst-passphrase", RightPassphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        return page;
    }

    private static string UtcDay(ulong ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)ms).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [TestMethod]
    public async Task TheRestoreWizard_BackFromWhereTheFilesLand_KeepsTheFolderTyped_AndBothChoices()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAtTheSourceAsync(harness, context);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.CheckAsync("input[data-rst-mark=\"notes.txt\"]");
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await page.FillAsync("#rst-output", "/restore/kept");
        await page.CheckAsync("input[name=rst-target][value=original]");
        await page.CheckAsync("input[name=rst-existing][value=overwrite]");
        await page.ClickAsync("[data-action=\"rst-back\"]");
        await Expect(page.Locator("input[data-rst-mark=\"notes.txt\"]")).ToBeCheckedAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-output")).ToHaveValueAsync("/restore/kept");
        await Expect(page.Locator("input[name=rst-target][value=original]")).ToBeCheckedAsync();
        await Expect(page.Locator("input[name=rst-existing][value=overwrite]")).ToBeCheckedAsync();
    }

    [TestMethod]
    public async Task TheRestoreWizard_BackFromTheDate_KeepsTheDayChosen()
    {
        var now = NowMs;
        var dayAfter = UtcDay(now + 86_400_000);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(now);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAtTheSourceAsync(harness, context);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-date")).ToHaveValueAsync(UtcDay(now));

        await page.FillAsync("#rst-date", dayAfter);
        await page.ClickAsync("[data-action=\"rst-back\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-date")).ToHaveValueAsync(dayAfter);
    }

    [TestMethod]
    public async Task TheRestoreWizard_ADayContinuedPast_IsStillTheDayChosen_AfterBackToTheSourceAndOnAgain()
    {
        // The backup the wizard was opened on names the first day shown, not
        // every day after it.
        var now = NowMs;
        var dayAfter = UtcDay(now + 86_400_000);
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(now);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAtTheSourceAsync(harness, context);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await page.FillAsync("#rst-date", dayAfter);
        await page.ClickAsync("[data-action=\"rst-continue\"]");
        await Expect(page.Locator("#rst-tree")).ToBeVisibleAsync();

        await page.ClickAsync("[data-action=\"rst-back\"]");
        await page.ClickAsync("[data-action=\"rst-back\"]");
        await Expect(page.Locator("#rst-set")).ToBeVisibleAsync();
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-date")).ToHaveValueAsync(dayAfter);
    }

    [TestMethod]
    public async Task TheRestoreWizard_BackFromTheSource_KeepsTheSetAndTheCopyChosen()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service(NowMs);
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAtTheSourceAsync(harness, context);
        await Expect(page.Locator("#rst-set")).ToHaveValueAsync("docs");

        await page.SelectOptionAsync("#rst-set", "photos");
        await page.CheckAsync("input[name=rst-src][value=vault]");
        await page.ClickAsync("[data-action=\"rst-back\"]");
        await Expect(page.Locator("#rst-passphrase")).ToHaveValueAsync(RightPassphrase);
        await page.ClickAsync("[data-action=\"rst-continue\"]");

        await Expect(page.Locator("#rst-set")).ToHaveValueAsync("photos");
        await Expect(page.Locator("input[name=rst-src][value=vault]")).ToBeCheckedAsync();
    }

    [TestMethod]
    public async Task TheSetUpCeremony_BackFromThePassphrase_KeepsItAndItsConfirmation()
    {
        await using var harness = await DomHarness.StartAsync();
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

        await page.FillAsync("#setup-pass", "Vault-Door-19-Kestrel-Harbour");
        await page.FillAsync("#setup-confirm", "Vault-Door-19-Kestrel-Harbour");
        await page.ClickAsync("[data-action=\"setup-back\"]");
        await Expect(page.Locator("#setup-ack")).ToBeCheckedAsync();
        await page.ClickAsync("[data-action=\"setup-begin\"]");

        await Expect(page.Locator("#setup-pass")).ToHaveValueAsync("Vault-Door-19-Kestrel-Harbour");
        await Expect(page.Locator("#setup-confirm")).ToHaveValueAsync("Vault-Door-19-Kestrel-Harbour");
    }
}
