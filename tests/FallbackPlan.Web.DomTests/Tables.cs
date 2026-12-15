using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether each table the console shows says what its columns and rows hold
/// to assistive technology: WCAG 2.2's info and relationships (1.3.1) for
/// tables.
/// </summary>
/// <remarks>
/// A screen reader moving through a table announces each cell with the
/// headers over it and beside it, so a table with no header cells reads as
/// a run of unrelated words, and a header cell with no name announces its
/// column or row as nothing. Whether a table has headers is read from the
/// page; whether a header has a name is read from the accessibility tree
/// Chromium builds, which computes a name as a screen reader would hear it.
/// A table marked as laid out rather than tabulated is not judged. Only what
/// is shown is judged, so each state a person can reach has to be visited.
/// </remarks>
internal static class Tables
{
    /// <summary>Where a table is, by the heading of the card or dialog it sits in.</summary>
    private const string Where =
        """
        table => {
          for (let holder = table.parentElement; holder; holder = holder.parentElement) {
            const heading = holder.querySelector("h1, h2, h3, h4");
            if (heading) return `under "${heading.textContent.trim()}"`;
          }
          return "under no heading";
        }
        """;

    /// <summary>
    /// Each table shown with no header cells, and each header cell shown with
    /// no name.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnsaidAsync(IPage page)
    {
        var unsaid = new List<string>(await page.EvaluateAsync<string[]>(
            $$"""
            () => {
              const where = {{Where}};
              const scope = document.querySelector("dialog:modal") ?? document;
              return [...scope.querySelectorAll("table")]
                .filter(table => table.getClientRects().length > 0 && !table.closest("[aria-hidden='true'], [inert]"))
                .filter(table => !["presentation", "none"].includes(table.getAttribute("role")))
                .filter(table => !table.querySelector("th, [role='columnheader'], [role='rowheader']"))
                .map(table => `table with no headers | ${where(table)}`);
            }
            """));

        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                if (node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean())
                {
                    continue;
                }

                if (Value(node, "role") is not ("columnheader" or "rowheader") || !string.IsNullOrWhiteSpace(Value(node, "name")))
                {
                    continue;
                }

                var kind = Value(node, "role") == "columnheader" ? "column" : "row";
                unsaid.Add($"{kind} header with no name | {await PlaceAsync(session, node)}");
            }
        }
        finally
        {
            await session.DetachAsync();
        }

        return unsaid;
    }

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.GetString()
            : null;

    /// <summary>Which column or row of which table a header cell heads.</summary>
    private static async Task<string> PlaceAsync(ICDPSession session, JsonElement node)
    {
        if (!node.TryGetProperty("backendDOMNodeId", out var backend))
        {
            return "(no element)";
        }

        var resolved = await session.SendAsync(
            "DOM.resolveNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
        var objectId = resolved!.Value.GetProperty("object").GetProperty("objectId").GetString()!;
        var placed = await session.SendAsync(
            "Runtime.callFunctionOn",
            new Dictionary<string, object>
            {
                ["objectId"] = objectId,
                ["returnByValue"] = true,
                ["functionDeclaration"] =
                    $$"""
                    function () {
                      const where = {{Where}};
                      const row = this.closest("tr");
                      const at = row ? [...row.cells].indexOf(this) + 1 : 0;
                      const rows = this.closest("table") ? [...this.closest("table").rows] : [];
                      return `${this.tagName.toLowerCase()} ${at} of row ${rows.indexOf(row) + 1}, ${where(this.closest("table"))}`;
                    }
                    """,
            });
        return placed!.Value.GetProperty("result").GetProperty("value").GetString()!;
    }
}
