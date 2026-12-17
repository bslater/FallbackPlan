using FallbackPlan.TestSupport;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The audit's readings through Chromium's own protocol read the
/// accessibility tree, then ask after each node it names. The console redraws
/// as its polls are answered, and once the page's memory is collected, a node
/// a redraw removed between the two is no longer known by the id the tree gave
/// it. A reading caught by one is taken again whole, so what it returns is one
/// drawing of the page, and the audit's verdict never turns on when a poll was
/// answered. Each reading is shown here on a page that redraws eighty controls
/// without pause for half a second, its memory collected throughout, as it is
/// read.
/// </summary>
/// <remarks>
/// Running the suite's classes side by side (ADR-0032 Amendment 5) slows each
/// reading enough that a walk of every place met such a redraw in its first
/// run, on a folder's listing still drawing its neighbours.
/// </remarks>
[TestClass]
[BrowserCondition]
public sealed class CdpReadingTests
{
    private const int Drawn = 80;

    private static readonly string Redrawing =
        $$"""
        <main id="drawn"></main>
        <script>
          const draw = () => {
            document.getElementById("drawn").innerHTML = Array.from({ length: {{Drawn}} },
              (_, index) => `<button type="button" data-action="act-${index}">Act ${index}</button>`).join("");
          };
          draw();
          window.redrawFor = milliseconds => {
            const end = performance.now() + milliseconds;
            const again = () => { draw(); if (performance.now() < end) setTimeout(again, 0); };
            again();
          };
        </script>
        """;

    [TestMethod]
    public async Task WhatEachControlDoesAndIsNamed_IsReadFromOneDrawing_ThoughThePageRedrawsAsItIsRead()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await RedrawingAsync(context);
        var named = await ConsistentIdentification.NamedAsync(page);

        Assert.HasCount(Drawn, named);
        CollectionAssert.AreEquivalent(
            Enumerable.Range(0, Drawn).Select(index => ($"act-{index}", $"Act {index}")).ToArray(), named.ToArray());
    }

    [TestMethod]
    public async Task WhetherEachControlsNameHoldsItsWords_IsReadFromOneDrawing_ThoughThePageRedrawsAsItIsRead()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await RedrawingAsync(context);

        Assert.IsEmpty(await LabelInName.MisnamedAsync(page));
    }

    [TestMethod]
    public async Task AReadingOfAPageThatNeverStopsRedrawing_GivesUp_AndSaysSo()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await RedrawingAsync(context, milliseconds: 60_000);
        var reading = CdpReading.ReadAsync(page, async session =>
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                if (node.TryGetProperty("backendDOMNodeId", out var backend))
                {
                    _ = await session.SendAsync(
                        "DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
                }
            }

            return 0;
        }, TimeSpan.FromSeconds(2));

        var refused = await Assert.ThrowsExactlyAsync<PlaywrightException>(() => reading);
        Assert.Contains("No node found", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AReadingRefusedForAnyOtherReason_IsNotTakenAgain()
    {
        await using var context = await BrowserSession.NewContextAsync();
        var page = await RedrawingAsync(context);
        var attempts = 0;
        var reading = CdpReading.ReadAsync(page, async session =>
        {
            attempts++;
            return await session.SendAsync("Accessibility.noSuchMethod");
        });

        var refused = await Assert.ThrowsExactlyAsync<PlaywrightException>(() => reading);
        Assert.Contains("noSuchMethod", refused.Message, StringComparison.Ordinal);
        Assert.AreEqual(1, attempts);
    }

    private static async Task<IPage> RedrawingAsync(IBrowserContext context, int milliseconds = 500)
    {
        var page = await context.NewPageAsync();
        await page.SetContentAsync(Redrawing);
        await page.EvaluateAsync($"() => window.redrawFor({milliseconds})");
        _ = CollectingAsync(page, TimeSpan.FromMilliseconds(milliseconds));
        return page;
    }

    // A control a redraw removed stays answerable by its id until the page's
    // memory is collected, which on the console happens when it pleases; here
    // it happens throughout the redraw, so the reading meets a removed control
    // every time rather than once in a run.
    private static async Task CollectingAsync(IPage page, TimeSpan duration)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        var end = DateTime.UtcNow + duration;
        try
        {
            while (DateTime.UtcNow < end)
            {
                _ = await session.SendAsync("HeapProfiler.collectGarbage");
            }
        }
        catch (PlaywrightException)
        {
            // The page closed with its test.
        }
    }
}
