using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether what the console lays out as a group of choices, or as a label over
/// what it names, says so to assistive technology: WCAG 2.2's info and
/// relationships (1.3.1).
/// </summary>
/// <remarks>
/// A screen reader entering a group of radio buttons says the group's name,
/// and without one "every 12 hours" is heard with nothing to say it is when to
/// back up. A label is said with the control it labels, and one that labels
/// nothing is heard, if at all, as words on their own. The groups are read
/// from the accessibility tree Chromium builds, which computes a group's name
/// as a screen reader would hear it; a label's control is the one the browser
/// itself gives it. Only what is shown is judged, and behind an open modal
/// dialog nothing is, so each state a person can reach has to be visited.
/// </remarks>
internal static class Structure
{
    /// <summary>The roles the browser gives a group a radio button can be said within.</summary>
    private static readonly HashSet<string> Groups = ["radiogroup", "group"];

    /// <summary>
    /// What the page shows that does not say how it is related: each radio
    /// button in no group, or in one with no name, each set of radio buttons
    /// of one name split between groups, and each label that labels no
    /// control.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnsaidAsync(IPage page)
    {
        var unsaid = new List<string>(await GroupsAsync(page));
        unsaid.AddRange(await page.EvaluateAsync<string[]>(
            """
            () => [...(document.querySelector("dialog:modal") ?? document).querySelectorAll("label")]
              .filter(label => label.getClientRects().length > 0
                && !label.closest("[aria-hidden='true'], [inert]")
                && label.control === null)
              .map(label => `label of nothing | "${label.textContent.trim().replace(/\s+/g, " ")}"`
                + (label.htmlFor ? ` for="${label.htmlFor}"` : ""))
            """));
        return unsaid;
    }

    private static async Task<IReadOnlyList<string>> GroupsAsync(IPage page)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            // The tree can list one node more than once; the first stands for it.
            var nodes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                _ = nodes.TryAdd(node.GetProperty("nodeId").GetString()!, node);
            }

            var unsaid = new List<string>();
            var groupsByName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var node in nodes.Values)
            {
                if (Ignored(node) || Value(node, "role") != "radio")
                {
                    continue;
                }

                var (element, name) = await DescribeAsync(session, node);
                var group = GroupOf(nodes, node);
                if (group is null)
                {
                    unsaid.Add($"choice in no group | {element}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(Value(group.Value, "name")))
                {
                    unsaid.Add($"choice in a group with no name | {element}");
                }

                if (name is not null)
                {
                    if (!groupsByName.TryGetValue(name, out var groups))
                    {
                        groupsByName[name] = groups = [];
                    }

                    _ = groups.Add(group.Value.GetProperty("nodeId").GetString()!);
                }
            }

            unsaid.AddRange(groupsByName
                .Where(pair => pair.Value.Count > 1)
                .Select(pair => $"choices split between {pair.Value.Count} groups | name=\"{pair.Key}\""));
            return unsaid;
        }
        finally
        {
            await session.DetachAsync();
        }
    }

    /// <summary>The nearest group the node is said within, ignored nodes passed through.</summary>
    private static JsonElement? GroupOf(Dictionary<string, JsonElement> nodes, JsonElement node)
    {
        var at = node;
        while (at.TryGetProperty("parentId", out var parent) && nodes.TryGetValue(parent.GetString()!, out var up))
        {
            if (!Ignored(up) && Value(up, "role") is { } role && Groups.Contains(role))
            {
                return up;
            }

            at = up;
        }

        return null;
    }

    private static bool Ignored(JsonElement node) =>
        node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean();

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.GetString()
            : null;

    /// <summary>The element a node is, with the attributes that say which, and its name attribute.</summary>
    private static async Task<(string Element, string? Name)> DescribeAsync(ICDPSession session, JsonElement node)
    {
        if (!node.TryGetProperty("backendDOMNodeId", out var backend))
        {
            return ("(no element)", null);
        }

        var described = await session.SendAsync(
            "DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
        var element = described!.Value.GetProperty("node");
        var pairs = element.TryGetProperty("attributes", out var flat)
            ? flat.EnumerateArray().Select(pair => pair.GetString()!).Chunk(2).ToList()
            : [];
        var name = pairs.FirstOrDefault(pair => pair[0] == "name")?[1];
        var attributes = pairs
            .Where(pair => pair[0] is "id" or "name" or "value")
            .Select(pair => $" {pair[0]}=\"{pair[1]}\"");
        return ($"<{element.GetProperty("nodeName").GetString()!.ToLowerInvariant()}{string.Concat(attributes)}>", name);
    }
}
