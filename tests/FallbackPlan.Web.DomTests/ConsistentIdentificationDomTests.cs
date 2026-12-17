using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.TextSpacingDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The fortieth rule of NFR-UX-001's automated audit, WCAG 2.2's consistent
/// identification (3.2.4): whatever the console does, it names the same way
/// wherever it offers it (ADR-0036 Amendment 48). The rule is walked through
/// every view filled with sets, snapshots and jobs, every dialog the views
/// open, every screen one action inside a dialog moves to, a backup's listing
/// and one of its folders, the dialogs that follow issuing an invite and making
/// a pairing, every step of the new-set wizard, every screen of the restore
/// wizard to its result and both screens of the set-up, signed in as the
/// installation's owner. An action named for what it does in one place and not
/// another may take only the names <see cref="ConsistentIdentification"/> lists
/// for it, and the steps on and back that every wizard shares are named alike.
/// The check is shown to find an action named two ways, a name an action does
/// not take and a name that leaves its action's form, and to pass over a name
/// set by an attribute that matches, controls hidden from assistive technology
/// and one action shown twice under one name. Whether the words chosen are the
/// right ones is left for the manual audit. This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ConsistentIdentificationDomTests
{
    /// <summary>What moves the restore wizard on, screen by screen, where a screen has a way on.</summary>
    private static readonly string[] MovingOn =
        ["passphrase: Next ›", "source: Open source", "date: Next ›", "files: Next ›", "target: Next ›"];

    [TestMethod]
    public async Task EveryAction_IsNamedTheSameWay_WhereverTheConsoleOffersIt()
    {
        var seen = new List<(string Where, string Action, string Name)>();
        async Task SeeAsync(IPage page, string where) =>
            seen.AddRange((await ConsistentIdentification.NamedAsync(page)).Select(named => (where, named.Action, named.Name)));

        await EveryPlace.WalkAsync(SeeAsync);

        var places = seen.Select(sighting => sighting.Where).Distinct(StringComparer.Ordinal).Count();
        var actionsSeen = seen.Select(sighting => sighting.Action).ToHashSet(StringComparer.Ordinal);
        Assert.IsGreaterThan(80, places, $"the walk reached {places} places, too few to judge");
        CollectionAssert.IsSubsetOf(
            ConsistentIdentification.Names.Keys.ToArray(), actionsSeen.ToArray(), "an action the rule lists was offered nowhere the walk went");
        var inconsistent = ConsistentIdentification.Inconsistent(seen);
        Assert.IsEmpty(inconsistent, $"of {actionsSeen.Count} actions in {places} places:" + Environment.NewLine + string.Join(Environment.NewLine, inconsistent));
    }

    [TestMethod]
    public async Task TheDialogsThatSayWhatWasDone_AreLeftByClose_AfterAnInviteIsIssued_AndAPairingIsMade()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = EveryPlace.Pairing(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await EveryPlace.IssueInviteAsync(page);
        await Expect(page.Locator("#dialog [data-action=\"close-dialog\"]")).ToHaveAccessibleNameAsync("Close");
        await CloseAsync(page);

        await EveryPlace.PairAsync(page);
        await Expect(page.Locator("#dialog [data-action=\"close-dialog\"]")).ToHaveAccessibleNameAsync("Close");
    }

    [TestMethod]
    public async Task TheRestoreWizard_MovesOnByNext_AsTheNewSetWizardDoes()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        var moving = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
        {
            var on = page.Locator("#dialog [data-action=\"rst-continue\"]");
            if (await on.CountAsync() == 1)
            {
                moving.Add($"{screen}: {await on.EvaluateAsync<string>("element => element.textContent.trim()")}");
            }
        });

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.AreEqual(string.Join(" | ", MovingOn), string.Join(" | ", moving));

        await CloseAsync(page);
        await ShowAsync(page, "config");
        await EveryPlace.OpenNewSetWizardAsync(page);
        await Expect(page.Locator("[data-action=\"wiz-next\"]")).ToHaveAccessibleNameAsync("Next ›");
    }

    [TestMethod]
    public async Task TheCheck_FindsAnActionNamedTwoWays_ANameItDoesNotTake_AndOneOutOfItsForm()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync(
            """
            <main>
              <button data-action="probe-go">Go</button>
              <section aria-label="beside"><button data-action="probe-go" aria-label="Start">Go</button></section>
              <button data-action="close-dialog">Close</button>
              <button data-action="close-dialog">Done</button>
              <button data-action="sel-open" aria-label="Expand photos">▸</button>
              <button data-action="sel-open" aria-label="Expand notes">▸</button>
              <button data-action="sel-open">Open notes</button>
              <button data-action="probe-stop" hidden>Halt</button>
              <button data-action="probe-stop" aria-hidden="true" tabindex="-1">Halt</button>
              <button data-action="probe-stop">Stop</button>
              <a data-action="probe-view" href="#a">View</a>
              <a data-action="probe-view" href="#b"><span aria-hidden="true">» </span>View</a>
              <button data-action="dest-save" aria-label="Save changes">Save</button>
            </main>
            """);

        var seen = (await ConsistentIdentification.NamedAsync(page)).Select(named => ("probe", named.Action, named.Name)).ToList();
        var found = ConsistentIdentification.Inconsistent(seen);

        Assert.HasCount(3, found, string.Join(Environment.NewLine, found));
        Assert.ContainsSingle(found.Where(line => line.Contains("probe-go is named \"Go\" at probe, \"Start\" at probe", StringComparison.Ordinal)));
        Assert.ContainsSingle(found.Where(line => line.Contains("close-dialog is named \"Done\"", StringComparison.Ordinal)));
        Assert.ContainsSingle(found.Where(line => line.Contains("sel-open is named \"Open notes\"", StringComparison.Ordinal)));
    }
}
