using FallbackPlan.TestSupport;
using static Microsoft.Playwright.Assertions;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The thirty-sixth rule of NFR-UX-001's automated audit, WCAG 2.2's resize
/// text (1.4.4): with its text at twice its size and nothing else changed, as
/// a browser set to enlarge only text draws it, the console loses nothing, at
/// 1 280 pixels wide (ADR-0036 Amendment 41). No text is cut off or spills out
/// of its box, nothing but a table in a box of its own scrolls across, nothing
/// is cut off by a box around it, and a box that scrolls up and down shows
/// three of its own lines, in every view, every dialog the views open and
/// every step of the new-set wizard, and the restore wizard from its
/// passphrase to its result (ADR-0036 Amendment 46). The enlarging is itself
/// checked: every word the console shows is drawn at twice the size it was.
/// This does not establish NFR-UX-002.
/// </summary>
[TestClass]
[BrowserCondition]
public sealed class TextResizeDomTests
{
    [TestMethod]
    public async Task TheEnlarging_DrawsEveryWordTheConsoleShows_AtTwiceItsSize()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync(1280, 800);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);

        var found = new List<string>();
        var measured = 0;
        var doubled = 0;
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            var before = await TextResize.SizesAsync(page);
            if (doubled == 0)
            {
                doubled = await TextResize.ApplyAsync(page);
            }
            else
            {
                await page.ReloadAsync();
                await TextSpacingDomTests.ShowAsync(page, view);
                before = await TextResize.SizesAsync(page);
                await TextResize.ApplyAsync(page);
            }

            var after = await TextResize.SizesAsync(page);
            foreach (var (mark, (size, said)) in before)
            {
                if (!after.TryGetValue(mark, out var now))
                {
                    continue;
                }

                measured++;
                if (Math.Abs(now.Size - (2 * size)) > 0.05)
                {
                    found.Add($"{view}: {said} drawn at {now.Size} px where it was {size} px");
                }
            }
        }

        Assert.IsGreaterThan(20, doubled, "the enlarging doubled too few of the console's sizes");
        Assert.IsGreaterThan(200, measured, "the enlarging measured too few words");
        Assert.IsEmpty(found, string.Join(Environment.NewLine, found));
    }

    [TestMethod]
    public async Task EveryView_LosesNothing_WithItsTextAtTwiceItsSize()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync(1280, 800);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);
        await TextResize.ApplyAsync(page);

        var lost = new List<string>();
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{view}: {found}"));
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task EveryDialogTheViewsOpen_LosesNothing_WithItsTextAtTwiceItsSize()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs);
        await using var context = await BrowserSession.NewContextAsync(1280, 800);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);
        await TextResize.ApplyAsync(page);

        var lost = new List<string>();
        var opened = 0;
        foreach (var view in TextSpacingDomTests.Views)
        {
            await TextSpacingDomTests.ShowAsync(page, view);
            var openers = await page.Locator($"#view-{view} [data-action]").CountAsync();
            for (var index = 0; index < openers; index++)
            {
                if (!await TextSpacingDomTests.OpenFromAsync(page, view, index))
                {
                    continue;
                }

                opened++;
                var opener = await TextSpacingDomTests.NameAsync(page.Locator($"#view-{view} [data-action]").Nth(index));
                lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{view} {opener}: {found}"));
                await TextSpacingDomTests.CloseAsync(page);
            }
        }

        Assert.IsGreaterThan(10, opened, "the views opened too few dialogs to judge");
        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task TheNewSetWizard_LosesNothing_AtEveryStep_WithItsTextAtTwiceItsSize()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = TextSpacingDomTests.Service(TextSpacingDomTests.NowMs, sets: []);
        await using var context = await BrowserSession.NewContextAsync(1280, 800);
        var page = await TextSpacingDomTests.OpenAsync(harness, context, expectSet: false);
        await TextResize.ApplyAsync(page);
        await page.EvaluateAsync("location.hash = '#config'");
        var add = page.Locator("[data-action=\"cfg-add-set\"]");
        await Expect(add).ToBeEnabledAsync();
        await add.ClickAsync();

        var step = page.Locator("#set-editor");
        var lost = new List<string>();
        foreach (var section in new[] { "name", "sources", "destinations", "exclusions", "retention", "other" })
        {
            await Expect(step).ToHaveAttributeAsync("data-section", section);
            switch (section)
            {
                case "name":
                    await page.FillAsync("#set-name", "docs");
                    break;
                case "sources":
                    await Expect(step).ToContainTextAsync("data");
                    await page.CheckAsync("input.mark[data-mark-path=\"/data\"]");
                    break;
                case "destinations":
                    await page.CheckAsync("[data-dest-check=\"vault\"]");
                    break;
                default:
                    break;
            }

            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{section}: {found}"));
            if (section != "other")
            {
                await page.ClickAsync("[data-action=\"wiz-next\"]");
            }
        }

        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }

    [TestMethod]
    public async Task TheRestoreWizard_LosesNothing_AtEveryScreen_WithItsTextAtTwiceItsSize()
    {
        await using var harness = await DomHarness.StartAsync();
        harness.Clients.Client.Respond = RestoreWizardWalk.Answering(TextSpacingDomTests.Service(TextSpacingDomTests.NowMs));
        await using var context = await BrowserSession.NewContextAsync(1280, 800);
        var page = await TextSpacingDomTests.OpenAsync(harness, context);
        await TextResize.ApplyAsync(page);

        var lost = new List<string>();
        var judged = await RestoreWizardWalk.WalkAsync(page, async screen =>
            lost.AddRange((await TextSpacing.LostAsync(page)).Select(found => $"{screen}: {found}")));

        CollectionAssert.AreEqual(RestoreWizardWalk.Screens, judged.ToArray());
        Assert.IsEmpty(lost, string.Join(Environment.NewLine, lost));
    }
}
