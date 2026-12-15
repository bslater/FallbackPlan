using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a field the console refuses says so, and says why, to assistive
/// technology: WCAG 2.2's error identification (3.3.1), and name, role,
/// value (4.1.2) for the state of being refused.
/// </summary>
/// <remarks>
/// A field the console has refused is marked <c>aria-invalid</c>, and what it
/// says about the field is the field's description, so a screen reader that
/// lands on it hears both that it was refused and why. The marks are read
/// from the accessibility tree Chromium builds, which computes a description
/// as a screen reader would hear it. Only what is shown is judged, so each
/// state a person can reach has to be visited.
/// </remarks>
internal static class FieldStates
{
    /// <summary>
    /// Each field marked as refused with no description to say why, and each
    /// field described by an element the page does not have.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnsaidAsync(IPage page)
    {
        var unsaid = new List<string>(await page.EvaluateAsync<string[]>(
            """
            () => [...(document.querySelector("dialog:modal") ?? document).querySelectorAll("[aria-describedby]")]
              .filter(field => field.getClientRects().length > 0 && !field.closest("[aria-hidden='true'], [inert]"))
              .flatMap(field => field.getAttribute("aria-describedby").split(/\s+/).filter(Boolean)
                .filter(id => !document.getElementById(id))
                .map(id => `described by nothing | <${field.tagName.toLowerCase()} id="${field.id}"> names "${id}"`))
            """));

        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                if ((node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean()) || !Refused(node))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(Value(node, "description")))
                {
                    unsaid.Add($"refused but not said why | {await DescribeAsync(session, node)}");
                }
            }
        }
        finally
        {
            await session.DetachAsync();
        }

        return unsaid;
    }

    /// <summary>Whether the tree marks the node as refused.</summary>
    private static bool Refused(JsonElement node) =>
        node.TryGetProperty("properties", out var properties)
        && properties.EnumerateArray().Any(property =>
            property.GetProperty("name").GetString() == "invalid"
            && property.GetProperty("value").TryGetProperty("value", out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } said && said != "false");

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.GetString()
            : null;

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
            ? pairs.EnumerateArray().Select(pair => pair.GetString()!).Chunk(2)
                .Where(pair => pair[0] is "id" or "type")
                .Select(pair => $" {pair[0]}=\"{pair[1]}\"")
            : [];
        return $"<{element.GetProperty("nodeName").GetString()!.ToLowerInvariant()}{string.Concat(attributes)}>";
    }
}
