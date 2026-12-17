using FallbackPlan.TestSupport;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The enlarging rule measures every element that shows words before the
/// text is enlarged and again after, by a mark the page keeps on each. The
/// console redraws as its polls are answered, so an element can be drawn
/// between the two measurings. It is given a mark of its own, never one an
/// element measured before already holds, so a mark measured twice measures
/// one element twice.
/// </summary>
/// <remarks>
/// Running the suite's classes side by side (ADR-0032 Amendment 5) found
/// this: the notices view drew eleven rows between the two measurings, they
/// took the first eleven marks, and the rule compared the bar's links with
/// the rows' words.
/// </remarks>
[TestClass]
[BrowserCondition]
public sealed class TextResizeTests
{
    [TestMethod]
    public async Task AnElementDrawnBetweenTwoMeasurings_TakesNoMarkTheFirstGave()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.SetContentAsync("<main>" + string.Concat(Enumerable.Range(0, 5).Select(index => $"<p>Drawn first {index}</p>")) + "</main>");
        var before = await TextResize.SizesAsync(page);
        await page.EvaluateAsync(
            "() => document.querySelector('main').insertAdjacentHTML('beforeend', [0, 1, 2].map(index => `<p>Drawn between ${index}</p>`).join(''))");
        var after = await TextResize.SizesAsync(page);

        Assert.HasCount(5, before);
        Assert.HasCount(8, after);
        foreach (var (mark, (_, said)) in before)
        {
            Assert.AreEqual(said, after[mark].Said, $"mark {mark}");
        }
    }
}
