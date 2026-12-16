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
    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    private static readonly string[] NewSetSteps = ["name", "sources", "destinations", "exclusions", "retention", "other"];

    /// <summary>What moves the restore wizard on, screen by screen, where a screen has a way on.</summary>
    private static readonly string[] MovingOn =
        ["passphrase: Next ›", "source: Open source", "date: Next ›", "files: Next ›", "target: Next ›"];

    [TestMethod]
    public async Task EveryAction_IsNamedTheSameWay_WhereverTheConsoleOffersIt()
    {
        var seen = new List<(string Where, string Action, string Name)>();
        async Task SeeAsync(IPage page, string where) =>
            seen.AddRange((await ConsistentIdentification.NamedAsync(page)).Select(named => (where, named.Action, named.Name)));

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Pairing(Service(NowMs)));
            await using var context = await BrowserSession.NewContextAsync();
            var page = await OpenAsync(harness, context);
            foreach (var view in Views)
            {
                await ShowAsync(page, view);
                await SeeAsync(page, view);
                var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
                for (var opener = 0; opener < openers; opener++)
                {
                    if (!await OpenFromAsync(page, view, opener))
                    {
                        continue;
                    }

                    var openerName = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(opener));
                    await SeeAsync(page, $"{view} {openerName}");
                    var actions = await page.Locator("#dialog [data-action]").CountAsync();
                    for (var action = 0; action < actions; action++)
                    {
                        if (await MoveToAsync(page, view, opener, action) is { } moved)
                        {
                            await SeeAsync(page, $"{view} {openerName} → {moved}");
                        }
                    }

                    await CloseAsync(page);
                }
            }

            await IssueInviteAsync(page);
            await SeeAsync(page, "the invite issued");
            await CloseAsync(page);
            await PairAsync(page);
            await SeeAsync(page, "the pairing made");
            await CloseAsync(page);
            await RestoreWizardWalk.WalkAsync(page, screen => SeeAsync(page, $"the restore wizard's {screen}"));
            await CloseAsync(page);
            await OpenListingAsync(page);
            await SeeAsync(page, "a backup's listing");
            await page.Locator("#dialog [data-action=\"browse-to\"][data-path=\"photos\"]").First.ClickAsync();
            await Expect(page.Locator("#dialog [data-action=\"restore\"][data-path=\"photos\"]")).ToBeVisibleAsync();
            await SeeAsync(page, "a folder's listing");
        }

        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = Service(NowMs, sets: []);
            await using var context = await BrowserSession.NewContextAsync();
            var page = await context.NewPageAsync();
            await page.GotoAsync($"{harness.TokenedUrl}#config");
            await OpenNewSetWizardAsync(page);
            foreach (var step in NewSetSteps)
            {
                await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", step);
                await SeeAsync(page, $"the new-set wizard's {step}");
                await FillNewSetStepAsync(page, step);
                if (step != NewSetSteps[^1])
                {
                    await page.ClickAsync("[data-action=\"wiz-next\"]");
                }
            }
        }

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
            await Expect(page.Locator("[data-action=\"setup-begin\"]")).ToBeVisibleAsync();
            await SeeAsync(page, "the set-up's first screen");
            await page.CheckAsync("#setup-ack");
            await page.ClickAsync("[data-action=\"setup-begin\"]");
            await Expect(page.Locator("[data-action=\"setup-back\"]")).ToBeVisibleAsync();
            await SeeAsync(page, "the set-up's passphrase");
        }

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
        harness.Clients.Client.Respond = Pairing(Service(NowMs));
        await using var context = await BrowserSession.NewContextAsync();
        var page = await OpenAsync(harness, context);

        await IssueInviteAsync(page);
        await Expect(page.Locator("#dialog [data-action=\"close-dialog\"]")).ToHaveAccessibleNameAsync("Close");
        await CloseAsync(page);

        await PairAsync(page);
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
        await OpenNewSetWizardAsync(page);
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

    /// <summary>The walked service, answering an invite's issue and a pairing's completion as well.</summary>
    private static Func<ServiceCommand, ServiceResult> Pairing(Func<ServiceCommand, ServiceResult> service) =>
        command => command switch
        {
            CreatePairingInviteCommand => new PairingInviteResult("code-1", "inv-2", NowMs + 86_400_000, null, null),
            PairWithInviteCommand pair => new PairingCompletedResult("MZXW6YTBOI2D", pair.Label, "stores-here", null),
            _ => service(command),
        };

    private static async Task IssueInviteAsync(IPage page)
    {
        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"invite-open\"]");
        await page.FillAsync("#inv-label", "anna's laptop");
        await page.ClickAsync("#dialog [data-action=\"invite-create\"]");
        await Expect(page.Locator("#dialog").GetByRole(AriaRole.Heading, new() { Name = "Invite issued" })).ToBeVisibleAsync();
    }

    private static async Task PairAsync(IPage page)
    {
        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"pair-open\"]");
        await page.FillAsync("#pair-code", "abcd-efgh-ijkl-mnop");
        await page.FillAsync("#pair-host", "203.0.113.7");
        await page.FillAsync("#pair-port", "7300");
        await page.FillAsync("#pair-label", "the vault");
        await page.ClickAsync("#dialog [data-action=\"pair-go\"]");
        await Expect(page.Locator("#dialog").GetByRole(AriaRole.Heading, new() { Name = "Paired" })).ToBeVisibleAsync();
    }

    /// <summary>Opens the newest backup's listing from the snapshots view, through the passphrase it asks for.</summary>
    private static async Task OpenListingAsync(IPage page)
    {
        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#dialog")).ToContainTextAsync("notes.txt");
    }

    private static async Task OpenNewSetWizardAsync(IPage page)
    {
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();
        await Expect(page.Locator("#set-editor")).ToHaveAttributeAsync("data-section", NewSetSteps[0]);
    }

    private static async Task FillNewSetStepAsync(IPage page, string step)
    {
        switch (step)
        {
            case "name":
                await page.FillAsync("#set-name", "docs");
                break;
            case "sources":
                await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                break;
            case "destinations":
                await page.CheckAsync("[data-dest-check=\"vault\"]");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Opens a view's dialog, presses one action in it from the keyboard and
    /// answers the action pressed if the dialog is still open, on whatever
    /// screen the action moved it to.
    /// </summary>
    private static async Task<string?> MoveToAsync(IPage page, string view, int opener, int action)
    {
        if (!await OpenFromAsync(page, view, opener))
        {
            return null;
        }

        var control = page.Locator("#dialog [data-action]").Nth(action);
        if (await control.CountAsync() == 0 || !await control.IsVisibleAsync() || !await control.IsEnabledAsync()
            || await control.EvaluateAsync<bool>("(element, selector) => element.matches(selector)", Closers))
        {
            return null;
        }

        var name = await NameAsync(control);
        await control.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(300);
        return await page.Locator("#dialog").IsVisibleAsync() ? name : null;
    }
}
