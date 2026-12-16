using FallbackPlan.Api;
using FallbackPlan.TestSupport;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-first rule of NFR-UX-001's automated audit, from WCAG 2.2's
/// content on hover or focus (1.4.13): what the console shows under a
/// pointer or focus takes room kept for it, so that it covers and moves
/// nothing and needs no way to put it away; it stays shown as the pointer
/// moves onto it, and stays until the pointer and focus have both left
/// (ADR-0036 Amendment 36). The folder picker's choose button, shown for the
/// row under the pointer or holding focus, is the only thing the console's
/// styles show beside what a pointer or focus is on. The link past the bar is
/// drawn only while it has focus itself, and moves the bar down rather than
/// covering it (ADR-0036 Amendment 40). The page's style sheets are surveyed
/// so that any other is held to the rule before it ships. A tooltip the browser draws
/// for a title is the browser's own and outside the rule. This does not
/// establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class ContentOnHoverDomTests
{
    private static readonly long AnHour = (long)TimeSpan.FromHours(1).TotalMilliseconds;

    private static Func<ServiceCommand, ServiceResult> Service() =>
        command => command switch
        {
            DescribeServiceCommand => Wire.Describe("ready", signedInUser: "owner") with { SignedInRole = "Owner" },
            ListBackupSetsCommand => new BackupSetsResult([Wire.Set()]),
            ListDestinationsCommand => new DestinationsResult(
                [new DestinationDescriptor("dest-1", "vault", "local-path", "/backups", null, null)]),
            BrowseFoldersCommand => new FolderListingResult(
                null,
                null,
                [
                    new FolderDescriptor("data", "/data", false, false),
                    new FolderDescriptor("photos", "/photos", false, false),
                    new FolderDescriptor(".cache", "/.cache", true, false),
                ],
                []),
            _ => new AcknowledgedResult(),
        };

    /// <summary>
    /// The add-a-local-destination dialog with its picker open, focus on
    /// Browse and the pointer away from the picker, so that no row's choose
    /// button is shown.
    /// </summary>
    private static async Task<(IPage Page, ILocator Browse, ILocator Picker)> OpenThePickerAsync(
        DomHarness harness, IBrowserContext context, bool clock = false)
    {
        var page = await context.NewPageAsync();
        if (clock)
        {
            await page.Clock.InstallAsync();
        }

        await page.GotoAsync($"{harness.TokenedUrl}#config");
        var add = page.Locator("[data-action=\"dest-add-local\"]");
        await Expect(add).ToBeVisibleAsync();
        await add.ClickAsync();
        var browse = page.Locator("[data-action=\"picker-browse\"][data-browser=\"dest-browser\"]");
        await browse.ClickAsync();
        var picker = page.Locator("#dest-browser");
        await Expect(picker).ToContainTextAsync(".cache");
        await browse.FocusAsync();
        await page.Mouse.MoveAsync(1, 1);
        await Expect(Choose(picker, "/data")).Not.ToBeVisibleAsync();
        return (page, browse, picker);
    }

    private static ILocator Folder(ILocator picker, string path) =>
        picker.Locator($".picker-row [data-action=\"picker-to\"][data-path=\"{path}\"]");

    private static ILocator Choose(ILocator picker, string path) =>
        picker.Locator($".picker-row [data-action=\"picker-choose\"][data-path=\"{path}\"]");

    private static async Task<(float X, float Y)> CentreAsync(ILocator element)
    {
        var box = await element.BoundingBoxAsync() ?? throw new InvalidOperationException("Not laid out.");
        return (box.X + (box.Width / 2), box.Y + (box.Height / 2));
    }

    /// <summary>Whether the choose button is drawn, read from its style.</summary>
    private static Task<bool> ShownAsync(ILocator choose) =>
        choose.EvaluateAsync<bool>(
            """
            button => {
              const style = getComputedStyle(button);
              return style.visibility === "visible" && style.display !== "none" && parseFloat(style.opacity) > 0;
            }
            """);

    /// <summary>Where every box in the picker is laid out.</summary>
    private static Task<string> LayoutAsync(ILocator picker) =>
        picker.EvaluateAsync<string>(
            """
            host => [...host.querySelectorAll("*")].map(element => {
              const box = element.getBoundingClientRect();
              return `${element.tagName}.${element.className} ${[box.x, box.y, box.width, box.height].map(n => n.toFixed(1)).join(",")}`;
            }).join("\n")
            """);

    /// <summary>
    /// Each box drawn in the picker, beside the choose button and what holds
    /// or is held by it, that the choose button crosses.
    /// </summary>
    private static async Task<string[]> CoveredAsync(ILocator picker, ILocator choose) =>
        await choose.EvaluateAsync<string[]>(
            """
            (button, host) => {
              const mine = button.getBoundingClientRect();
              return [...host.querySelectorAll("*")]
                .filter(element => !element.contains(button) && !button.contains(element))
                .filter(element => getComputedStyle(element).visibility === "visible")
                .filter(element => {
                  const box = element.getBoundingClientRect();
                  const across = Math.min(box.right, mine.right) - Math.max(box.left, mine.left);
                  const down = Math.min(box.bottom, mine.bottom) - Math.max(box.top, mine.top);
                  return across > 0.5 && down > 0.5;
                })
                .map(element => `${element.tagName}.${element.className} "${element.textContent.trim()}"`);
            }
            """,
            await picker.ElementHandleAsync());

    [TestMethod]
    public async Task TheConsolesStyles_ShowSomethingUnderAPointerOrFocus_OnlyInTheFolderPicker_AndAsTheLinkPastTheBar()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var (page, _, _) = await OpenThePickerAsync(harness, context);

        var rules = await ContentOnHover.RevealingRulesAsync(page);

        CollectionAssert.AreEqual(
            new[] { ".skip-link:focus", ".picker-row:hover .btn", ".picker-row:focus-within .btn" },
            rules.ToArray(),
            string.Join("\n", rules));
    }

    [TestMethod]
    public async Task TheChooseButtonAPointerShows_CoversNothing_AndMovesNothing()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var (_, _, picker) = await OpenThePickerAsync(harness, context);
        var choose = Choose(picker, "/data");
        var before = await LayoutAsync(picker);

        await Folder(picker, "/data").HoverAsync();

        Assert.IsTrue(await ShownAsync(choose), "The pointer over a folder shows its choose button.");
        Assert.AreEqual(before, await LayoutAsync(picker), "Showing the choose button moved something in the picker.");
        var covered = await CoveredAsync(picker, choose);
        Assert.IsEmpty(covered, string.Join("\n", covered));
    }

    [TestMethod]
    public async Task TheChooseButtonAPointerShows_StaysShown_AsThePointerMovesOntoIt()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var (page, _, picker) = await OpenThePickerAsync(harness, context);
        var choose = Choose(picker, "/data");
        var (fromX, fromY) = await CentreAsync(Folder(picker, "/data"));
        var (toX, toY) = await CentreAsync(choose);
        const int Steps = 16;

        await page.Mouse.MoveAsync(fromX, fromY);
        for (var step = 0; step <= Steps; step++)
        {
            var x = fromX + ((toX - fromX) * step / Steps);
            var y = fromY + ((toY - fromY) * step / Steps);
            await page.Mouse.MoveAsync(x, y);
            Assert.IsTrue(await ShownAsync(choose), $"The choose button went with the pointer at {x:0},{y:0} on its way to it.");
        }

        await page.Mouse.DownAsync();
        await page.Mouse.UpAsync();
        await Expect(page.Locator("#dest-path")).ToHaveValueAsync("/data");
        await Expect(picker).ToBeHiddenAsync();
    }

    [TestMethod]
    public async Task TheChooseButtonAPointerOrFocusShows_StaysShown_UntilBothHaveLeft()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = Service();
        await using var context = await BrowserSession.NewContextAsync();
        var (page, browse, picker) = await OpenThePickerAsync(harness, context, clock: true);
        var folder = Folder(picker, "/data");
        var choose = Choose(picker, "/data");

        await folder.HoverAsync();
        await page.Clock.FastForwardAsync(AnHour);
        Assert.IsTrue(await ShownAsync(choose), "The choose button went while the pointer stayed.");
        Assert.AreEqual(0, await choose.EvaluateAsync<int>("button => button.getAnimations().length"),
            "Something is animating the choose button while the pointer stays.");

        await folder.FocusAsync();
        await page.Mouse.MoveAsync(1, 1);
        await page.Clock.FastForwardAsync(AnHour);
        Assert.IsTrue(await ShownAsync(choose), "The choose button went while focus stayed in its row.");
        Assert.AreEqual(0, await choose.EvaluateAsync<int>("button => button.getAnimations().length"),
            "Something is animating the choose button while focus stays.");

        await browse.FocusAsync();
        Assert.IsFalse(await ShownAsync(choose), "The choose button stayed after the pointer and focus had both left.");
    }
}
