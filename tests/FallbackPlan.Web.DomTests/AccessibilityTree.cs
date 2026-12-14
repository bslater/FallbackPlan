using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the browser itself would tell a screen reader about a page, read from
/// the accessibility tree Chromium builds rather than from the markup.
/// </summary>
/// <remarks>
/// The tree is the right witness because a name is computed: a control can
/// sit inside a label that names something else, and a markup check would
/// count it named. Only nodes the tree keeps are read, so a hidden view or a
/// closed dialog is not judged; each state a person can reach has to be
/// visited to be judged.
/// </remarks>
internal static class AccessibilityTree
{
    /// <summary>
    /// The roles a person acts on. A node that takes focus is judged as well,
    /// whatever its role, since the browser gives some controls roles of its
    /// own — a time field is not a text box — and a dialog takes focus when it
    /// opens.
    /// </summary>
    private static readonly HashSet<string> Widgets =
    [
        "button", "checkbox", "combobox", "link", "listbox", "menuitem", "menuitemcheckbox", "menuitemradio",
        "option", "radio", "searchbox", "slider", "spinbutton", "switch", "tab", "textbox", "treeitem",
    ];

    /// <summary>
    /// Every node the page shows that a person can act on, or that takes
    /// focus, and has no accessible name: its role and the element it is,
    /// with the attributes that say which one.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnnamedAsync(IPage page)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            var unnamed = new List<string>();
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                if (node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean())
                {
                    continue;
                }

                var role = Value(node, "role");
                if (role is null || !(Widgets.Contains(role) || TakesFocus(node)))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(Value(node, "name")))
                {
                    continue;
                }

                unnamed.Add($"{role} {await DescribeAsync(session, node)}");
            }

            return unnamed;
        }
        finally
        {
            await session.DetachAsync();
        }
    }

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.GetString()
            : null;

    private static bool TakesFocus(JsonElement node) =>
        node.TryGetProperty("properties", out var properties)
        && properties.EnumerateArray().Any(property =>
            property.GetProperty("name").GetString() == "focusable"
            && property.GetProperty("value").GetProperty("value").GetBoolean());

    private static async Task<string> DescribeAsync(ICDPSession session, JsonElement node)
    {
        if (!node.TryGetProperty("backendDOMNodeId", out var backend))
        {
            return "(no element)";
        }

        var described = await session.SendAsync(
            "DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
        var element = described!.Value.GetProperty("node");
        var attributes = element.TryGetProperty("attributes", out var pairs)
            ? pairs.EnumerateArray().Select(pair => pair.GetString()).Chunk(2)
                .Where(pair => pair[0] is "id" or "class" or "type" or "name" or "data-action")
                .Select(pair => $" {pair[0]}=\"{pair[1]}\"")
            : [];
        return $"<{element.GetProperty("nodeName").GetString()!.ToLowerInvariant()}{string.Concat(attributes)}>";
    }
}
