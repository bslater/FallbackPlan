using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether each control's accessible name holds the words it shows: WCAG
/// 2.2's label in name (2.5.3).
/// </summary>
/// <remarks>
/// A person who speaks to their computer says what they see on a control,
/// and a person who hears the console and sees it too hears the name. Both
/// fail when a name set by an attribute says something other than what the
/// control shows. The name is read from the accessibility tree Chromium
/// builds; the words a control shows are its own text, or for a field, a box
/// or a list, the text of the labels that label it. Only text drawn with a
/// box is counted, so text hidden by a style is not, and nor are a list's
/// choices, which the browser draws itself; text inside another control
/// the label holds, such as a button, is that control's and is not counted
/// either. Case, punctuation and symbols are
/// set aside, as WCAG's understanding of the rule allows, and the words are
/// matched whole, so a name holds "Back up" only where those two words stand
/// together. A field with no label shows no words of its own to be named by
/// and is not judged here. Only what is shown is judged, so each state a
/// person can reach has to be visited.
/// </remarks>
internal static class LabelInName
{
    /// <summary>The roles a person acts on, as the name check reads them.</summary>
    private static readonly HashSet<string> Widgets =
    [
        "button", "checkbox", "combobox", "link", "listbox", "menuitem", "menuitemcheckbox", "menuitemradio",
        "option", "radio", "searchbox", "slider", "spinbutton", "switch", "tab", "textbox", "treeitem",
    ];

    /// <summary>
    /// The roles whose content is a value a person gives or chooses, not
    /// words that name them, so only their labels are read as what they show.
    /// </summary>
    private static readonly HashSet<string> Valued = ["combobox", "listbox", "searchbox", "slider", "spinbutton", "textbox"];

    /// <summary>
    /// What an element shows that names it, and where it is: its labels'
    /// text for a field, a box, a list or anything holding a value, its value
    /// for an input drawn as a button, and its own text otherwise.
    /// </summary>
    private const string Shown =
        """
        function (valued) {
          const element = this;
          const controls = "input, select, textarea, button, option";
          const seen = root => {
            const words = [];
            const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
            for (let text = walker.nextNode(); text; text = walker.nextNode()) {
              const holder = text.parentElement;
              if (!holder) continue;
              const inner = holder.closest(controls);
              if (inner && inner !== element && root.contains(inner)) continue;
              if (getComputedStyle(holder).visibility !== "visible") continue;
              const range = document.createRange();
              range.selectNodeContents(text);
              if (![...range.getClientRects()].some(box => box.width >= 1 && box.height >= 1)) continue;
              words.push(text.data);
            }
            return words.join(" ");
          };
          const tag = element.tagName;
          const type = (element.getAttribute("type") || "").toLowerCase();
          let shown = "";
          if (tag === "INPUT" && ["button", "submit", "reset"].includes(type)) shown = element.value;
          else if (valued || ["INPUT", "SELECT", "TEXTAREA"].includes(tag)) shown = [...(element.labels || [])].map(seen).join(" ");
          else shown = seen(element);
          const attributes = ["type", "id", "class", "data-action"]
            .filter(name => element.hasAttribute(name) && (name !== "type" || tag === "INPUT"))
            .map(name => ` ${name}="${element.getAttribute(name)}"`).join("");
          return { shown, place: `<${tag.toLowerCase()}${attributes}>` };
        }
        """;

    /// <summary>
    /// Each control whose name does not hold the words it shows: the name,
    /// the words and the element.
    /// </summary>
    public static async Task<IReadOnlyList<string>> MisnamedAsync(IPage page)
    {
        var misnamed = new List<string>();
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                var role = Value(node, "role") ?? "";
                if ((node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean())
                    || !Widgets.Contains(role)
                    || !node.TryGetProperty("backendDOMNodeId", out var backend))
                {
                    continue;
                }

                var resolved = await session.SendAsync(
                    "DOM.resolveNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
                var objectId = resolved!.Value.GetProperty("object").GetProperty("objectId").GetString()!;
                var answered = await session.SendAsync(
                    "Runtime.callFunctionOn",
                    new Dictionary<string, object>
                    {
                        ["objectId"] = objectId,
                        ["returnByValue"] = true,
                        ["functionDeclaration"] = Shown,
                        ["arguments"] = new[] { new Dictionary<string, object> { ["value"] = Valued.Contains(role) } },
                    });
                var found = answered!.Value.GetProperty("result").GetProperty("value");
                var shown = Words(found.GetProperty("shown").GetString());
                if (shown.Length == 0)
                {
                    continue;
                }

                var name = Value(node, "name");
                if (!$" {Words(name)} ".Contains($" {shown} ", StringComparison.Ordinal))
                {
                    misnamed.Add($"named \"{name}\" but shows \"{shown}\" | {found.GetProperty("place").GetString()}");
                }
            }
        }
        finally
        {
            await session.DetachAsync();
        }

        return misnamed;
    }

    /// <summary>The words of a text in lower case, with what is not a letter or a digit set aside.</summary>
    private static string Words(string? text) =>
        string.Join(' ', Regex.Split((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(word => word.Length > 0));

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()
            : null;
}
