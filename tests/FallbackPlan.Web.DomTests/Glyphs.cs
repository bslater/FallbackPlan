using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a symbol the console shows is heard by assistive technology:
/// WCAG 2.2's non-text content (1.1.1) for the pictographs, arrows and other
/// symbols the console draws beside its words.
/// </summary>
/// <remarks>
/// A screen reader speaks a symbol by its Unicode name, so a heading drawn
/// with a pictograph is heard as "page facing up Receipts" and a button
/// drawn with a shield as "shield Back up now". A symbol that only decorates
/// is hidden from assistive technology; one that carries meaning is given
/// the words it means. What is heard is read from the accessibility tree
/// Chromium builds: each run of text a screen reader would speak, and each
/// name given by an attribute rather than by content. Text inside a control
/// or an image named by an attribute is not heard, since that name is
/// spoken in its place. A symbol is a character from U+2190 on that Unicode
/// classes as a symbol, an arrow, or the information sign; the bullets,
/// dashes and quotation marks of ordinary punctuation are not. A name a
/// person gave, such as a file's, is shown as given and is not the
/// console's to change, so the tests show the console names without
/// symbols. Only what is shown is judged, so each state a person can reach
/// has to be visited.
/// </remarks>
internal static class Glyphs
{
    /// <summary>
    /// Roles whose name, given by an attribute, is spoken in place of the
    /// text inside them.
    /// </summary>
    private static readonly HashSet<string> NamedInPlace =
    [
        "button", "image", "img", "link", "tab", "menuitem", "menuitemcheckbox", "menuitemradio", "option",
        "checkbox", "radio", "switch", "MenuListOption", "ListBoxOption", "PopUpButton",
    ];

    /// <summary>Where a symbol is, by the heading of the card or dialog it sits in.</summary>
    private const string Where =
        """
        function () {
          const element = this.nodeType === Node.ELEMENT_NODE ? this : this.parentElement;
          if (!element) return "";
          let where = "under no heading";
          for (let holder = element.parentElement; holder; holder = holder.parentElement) {
            const heading = holder.querySelector("h1, h2, h3, h4");
            if (heading) { where = `under "${heading.textContent.replace(/\s+/g, " ").trim()}"`; break; }
          }
          const kind = element.classList.length ? `${element.tagName.toLowerCase()}.${element.classList[0]}` : element.tagName.toLowerCase();
          return `${kind} ${where}`;
        }
        """;

    /// <summary>Each symbol shown that assistive technology would speak.</summary>
    public static async Task<IReadOnlyList<string>> HeardAsync(IPage page)
    {
        var heard = new List<string>();
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            var all = tree!.Value.GetProperty("nodes").EnumerateArray().ToList();
            var nodes = new Dictionary<string, JsonElement>();
            foreach (var node in all)
            {
                // Chromium gives the nodes it makes for itself one shared id;
                // each still names the parent it is reached from.
                _ = nodes.TryAdd(node.GetProperty("nodeId").GetString()!, node);
            }

            foreach (var node in all)
            {
                if (Ignored(node))
                {
                    continue;
                }

                var name = Normalised(Value(node, "name"));
                var symbols = Symbols(name);
                if (symbols.Length == 0)
                {
                    continue;
                }

                var text = Value(node, "role") == "StaticText";
                if (text ? SpokenInPlace(nodes, node) : !NamedByAttribute(node))
                {
                    continue;
                }

                heard.Add($"\"{symbols}\" heard in \"{name}\" | {await PlaceAsync(session, nodes, node)}");
            }
        }
        finally
        {
            await session.DetachAsync();
        }

        return heard;
    }

    /// <summary>The symbols in a name, each once, in the order they first come.</summary>
    private static string Symbols(string name)
    {
        var symbols = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if (IsSymbol(rune) && !symbols.ToString().Contains(rune.ToString(), StringComparison.Ordinal))
            {
                _ = symbols.Append(rune.ToString());
            }
        }

        return symbols.ToString();
    }

    private static bool IsSymbol(Rune rune) =>
        rune.Value == 0x2139
        || rune.Value is >= 0x2190 and <= 0x21FF
        || (rune.Value >= 0x2190 && Rune.GetUnicodeCategory(rune) == UnicodeCategory.OtherSymbol);

    private static bool Ignored(JsonElement node) =>
        node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean();

    private static string Normalised(string? name) =>
        string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()
            : null;

    /// <summary>
    /// Whether the name a node is spoken by came from an attribute or another
    /// element rather than from the text inside it. Chromium lists the
    /// sources a name may come from in the order they are tried, so the
    /// first that gave a value is the one spoken.
    /// </summary>
    private static bool NamedByAttribute(JsonElement node)
    {
        if (!node.TryGetProperty("name", out var name) || !name.TryGetProperty("sources", out var sources))
        {
            return false;
        }

        foreach (var source in sources.EnumerateArray())
        {
            if (source.TryGetProperty("value", out _))
            {
                return source.GetProperty("type").GetString() != "contents";
            }
        }

        return false;
    }

    /// <summary>Whether text sits inside a node whose own name is spoken in its place.</summary>
    private static bool SpokenInPlace(Dictionary<string, JsonElement> nodes, JsonElement node)
    {
        for (var at = node; at.TryGetProperty("parentId", out var parent) && nodes.TryGetValue(parent.GetString()!, out at);)
        {
            if (NamedInPlace.Contains(Value(at, "role") ?? "") && NamedByAttribute(at))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Which element a symbol is heard from, and under which heading: the
    /// node's own element, or the nearest one above it that the page can
    /// name, as text a style draws has none of its own.
    /// </summary>
    private static async Task<string> PlaceAsync(ICDPSession session, Dictionary<string, JsonElement> nodes, JsonElement node)
    {
        for (var at = node; ; )
        {
            if (at.TryGetProperty("backendDOMNodeId", out var backend))
            {
                try
                {
                    var resolved = await session.SendAsync(
                        "DOM.resolveNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
                    var objectId = resolved!.Value.GetProperty("object").GetProperty("objectId").GetString()!;
                    var placed = await session.SendAsync(
                        "Runtime.callFunctionOn",
                        new Dictionary<string, object> { ["objectId"] = objectId, ["returnByValue"] = true, ["functionDeclaration"] = Where });
                    var place = placed!.Value.GetProperty("result").GetProperty("value").GetString();
                    if (!string.IsNullOrEmpty(place))
                    {
                        return place;
                    }
                }
                catch (PlaywrightException)
                {
                    // A style's text has no node the page can hand back.
                }
            }

            if (!at.TryGetProperty("parentId", out var parent) || !nodes.TryGetValue(parent.GetString()!, out at))
            {
                return "(no element)";
            }
        }
    }
}
