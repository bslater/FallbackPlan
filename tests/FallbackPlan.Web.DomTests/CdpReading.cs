using System.Diagnostics;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// A reading of the page through Chromium's own protocol, taken again whole
/// when the page redraws a node out from under it.
/// </summary>
/// <remarks>
/// A reading takes the accessibility tree, then asks after the nodes it
/// names. The console redraws as its polls are answered, and once the page's
/// memory is collected a node a redraw removed is no longer known by the id
/// the tree gave it. Taken again, the reading starts from the new drawing. A
/// page still redrawing when the budget is spent was read before it settled,
/// and the protocol's own refusal is what the test reports.
/// </remarks>
internal static class CdpReading
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    private static readonly string[] NodeGone = ["No node found", "No node with given id", "Could not find node"];

    /// <summary>
    /// What <paramref name="read"/> makes of the page through a session of its
    /// own, from one drawing of the page.
    /// </summary>
    internal static async Task<T> ReadAsync<T>(IPage page, Func<ICDPSession, Task<T>> read, TimeSpan? budget = null)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var session = await page.Context.NewCDPSessionAsync(page);
            try
            {
                return await read(session);
            }
            catch (PlaywrightException gone) when (
                Stopwatch.GetElapsedTime(started) < (budget ?? Budget)
                && NodeGone.Any(said => gone.Message.Contains(said, StringComparison.Ordinal)))
            {
                // Taken again below, from the drawing that replaced it.
            }
            finally
            {
                await session.DetachAsync();
            }

            await Task.Delay(Pause);
        }
    }
}
