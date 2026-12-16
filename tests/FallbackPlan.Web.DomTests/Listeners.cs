using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>One event listener on the page: its kind, what it is on, and the handler's place in the script.</summary>
internal sealed record Listener(string Type, string Target, int Identity);

/// <summary>
/// Reads every event listener the console's own script has on the page, on
/// the window, the document and every element under it, from the browser's
/// own debugger rather than from the script that added them.
/// </summary>
/// <remarks>
/// A listener is the console's when its handler is in the console's script.
/// Playwright adds listeners of its own to the window as it presses, and
/// those are not.
/// </remarks>
internal static class Listeners
{
    public static async Task<IReadOnlyList<Listener>> OnPageAsync(IPage page)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var scripts = new ConcurrentDictionary<string, string>();
            session.Event("Debugger.scriptParsed").OnEvent += (_, parsed) =>
            {
                if (parsed is { } script)
                {
                    scripts[script.GetProperty("scriptId").GetString()!] = script.GetProperty("url").GetString() ?? "";
                }
            };
            _ = await session.SendAsync("Debugger.enable");
            for (var wait = 0; wait < 40 && !scripts.Values.Any(Console); wait++)
            {
                await Task.Delay(50);
            }

            _ = await session.SendAsync("DOM.getDocument", new Dictionary<string, object> { ["depth"] = 0 });
            var found = new List<Listener>();
            foreach (var expression in new[] { "window", "document" })
            {
                var evaluated = await session.SendAsync("Runtime.evaluate", new Dictionary<string, object> { ["expression"] = expression });
                var objectId = evaluated!.Value.GetProperty("result").GetProperty("objectId").GetString()!;
                var listeners = await session.SendAsync(
                    "DOMDebugger.getEventListeners",
                    new Dictionary<string, object> { ["objectId"] = objectId, ["depth"] = -1, ["pierce"] = true });
                foreach (var listener in listeners!.Value.GetProperty("listeners").EnumerateArray())
                {
                    if (!Console(scripts.GetValueOrDefault(listener.GetProperty("scriptId").GetString()!, "")))
                    {
                        continue;
                    }

                    var target = listener.TryGetProperty("backendNodeId", out var node)
                        ? await DescribeAsync(session, node.GetInt32())
                        : expression;
                    var identity = (listener.GetProperty("lineNumber").GetInt32() * 100_000) + listener.GetProperty("columnNumber").GetInt32();
                    found.Add(new Listener(listener.GetProperty("type").GetString()!, target, identity));
                }
            }

            return found;
        }
        finally
        {
            await session.DetachAsync();
        }
    }

    private static bool Console(string url) => url.EndsWith("/app.js", StringComparison.Ordinal);

    private static async Task<string> DescribeAsync(ICDPSession session, int backendNodeId)
    {
        var described = await session.SendAsync("DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backendNodeId });
        var node = described!.Value.GetProperty("node");
        var name = node.GetProperty("nodeName").GetString()!.ToLowerInvariant();
        if (node.TryGetProperty("attributes", out var attributes))
        {
            var pairs = attributes.EnumerateArray().Select(value => value.GetString()!).ToList();
            for (var index = 0; index + 1 < pairs.Count; index += 2)
            {
                if (pairs[index] is "id" or "class" or "data-action")
                {
                    name += $"[{pairs[index]}=\"{pairs[index + 1]}\"]";
                }
            }
        }

        return name;
    }
}
