using FallbackPlan.Api;
using Microsoft.Playwright;
using static FallbackPlan.Web.DomTests.TextSpacingDomTests;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Every place the console shows the installation's owner, walked in turn:
/// every view filled with sets, snapshots and jobs, every dialog the views
/// open, every screen one action inside a dialog moves to, the dialogs that
/// follow issuing an invite and making a pairing, every screen of the restore
/// wizard to its result, a backup's listing and one of its folders, every step
/// of the new-set wizard and both screens of the set-up (ADR-0036 Amendments
/// 48 and 50).
/// </summary>
internal static class EveryPlace
{
    private const string Closers = "[data-action=\"close-dialog\"], [data-action=\"set-cancel-all\"]";

    /// <summary>The new-set wizard's steps, in the order it shows them.</summary>
    internal static readonly string[] NewSetSteps = ["name", "sources", "destinations", "exclusions", "retention", "other"];

    /// <summary>
    /// Walks every place, handing each to <paramref name="see"/> with a name
    /// that says where it is, while it is on show. The views and their dialogs
    /// are drawn from <paramref name="service"/>, or from the console's
    /// filled service when none is given.
    /// </summary>
    internal static async Task WalkAsync(Func<IPage, string, Task> see, Func<ServiceCommand, ServiceResult>? service = null)
    {
        await using (var harness = await DomHarness.StartAsync())
        {
            harness.Clients.Client.Respond = RestoreWizardWalk.Answering(Pairing(service ?? Service(NowMs)));
            await using var context = await BrowserSession.NewContextAsync();
            var page = await OpenAsync(harness, context);
            foreach (var view in Views)
            {
                await ShowAsync(page, view);
                await see(page, view);
                var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
                for (var opener = 0; opener < openers; opener++)
                {
                    if (!await OpenFromAsync(page, view, opener))
                    {
                        continue;
                    }

                    var openerName = await NameAsync(page.Locator($"#view-{view} [data-action]").Nth(opener));
                    await see(page, $"{view} {openerName}");
                    var actions = await page.Locator("#dialog [data-action]").CountAsync();
                    for (var action = 0; action < actions; action++)
                    {
                        if (await MoveToAsync(page, view, opener, action) is { } moved)
                        {
                            await see(page, $"{view} {openerName} → {moved}");
                        }
                    }

                    await CloseAsync(page);
                }
            }

            await IssueInviteAsync(page);
            await see(page, "the invite issued");
            await CloseAsync(page);
            await PairAsync(page);
            await see(page, "the pairing made");
            await CloseAsync(page);
            await RestoreWizardWalk.WalkAsync(page, screen => see(page, $"the restore wizard's {screen}"));
            await CloseAsync(page);
            await OpenListingAsync(page);
            await see(page, "a backup's listing");
            await page.Locator("#dialog [data-action=\"browse-to\"][data-path=\"photos\"]").First.ClickAsync();
            await Expect(page.Locator("#dialog [data-action=\"restore\"][data-path=\"photos\"]")).ToBeVisibleAsync();
            await see(page, "a folder's listing");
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
                await see(page, $"the new-set wizard's {step}");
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
            await see(page, "the set-up's first screen");
            await page.CheckAsync("#setup-ack");
            await page.ClickAsync("[data-action=\"setup-begin\"]");
            await Expect(page.Locator("[data-action=\"setup-back\"]")).ToBeVisibleAsync();
            await see(page, "the set-up's passphrase");
        }
    }

    /// <summary>The walked service, answering an invite's issue and a pairing's completion as well.</summary>
    internal static Func<ServiceCommand, ServiceResult> Pairing(Func<ServiceCommand, ServiceResult> service) =>
        command => command switch
        {
            CreatePairingInviteCommand => new PairingInviteResult("code-1", "inv-2", NowMs + 86_400_000, null, null),
            PairWithInviteCommand pair => new PairingCompletedResult("MZXW6YTBOI2D", pair.Label, "stores-here", null),
            _ => service(command),
        };

    internal static async Task IssueInviteAsync(IPage page)
    {
        await ShowAsync(page, "config");
        await page.ClickAsync("#view-config [data-action=\"invite-open\"]");
        await page.FillAsync("#inv-label", "anna's laptop");
        await page.ClickAsync("#dialog [data-action=\"invite-create\"]");
        await Expect(page.Locator("#dialog").GetByRole(AriaRole.Heading, new() { Name = "Invite issued" })).ToBeVisibleAsync();
    }

    internal static async Task PairAsync(IPage page)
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
    internal static async Task OpenListingAsync(IPage page)
    {
        await ShowAsync(page, "snapshots");
        await page.Locator("#view-snapshots [data-action=\"browse\"]").First.ClickAsync();
        await page.FillAsync("#gate-passphrase", Wire.Passphrase);
        await page.ClickAsync("[data-action=\"gate-unlock\"]");
        await Expect(page.Locator("#dialog")).ToContainTextAsync("notes.txt");
    }

    internal static async Task OpenNewSetWizardAsync(IPage page)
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
