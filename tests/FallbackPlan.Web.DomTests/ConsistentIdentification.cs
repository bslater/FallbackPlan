using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether the console names a thing it does the same way wherever it offers
/// it: WCAG 2.2's consistent identification (3.2.4).
/// </summary>
/// <remarks>
/// What a control does is the action the console gives it, so two controls of
/// one action do one thing and are to be named alike. Where an action is named
/// for what it does in one place and not another, its names are listed here
/// with the reason; where it is named for the one item it acts on, the form its
/// name keeps is. Moving on and back a step is named one way in both wizards
/// and the set-up, though each has an action of its own for it. Names are read
/// from the accessibility tree Chromium builds, so a control hidden from
/// assistive technology is not judged, and only what is shown is read, so each
/// state a person can reach has to be visited.
/// </remarks>
internal static class ConsistentIdentification
{
    /// <summary>The roles a person acts on, as the name check reads them.</summary>
    private static readonly HashSet<string> Widgets =
    [
        "button", "checkbox", "combobox", "link", "listbox", "menuitem", "menuitemcheckbox", "menuitemradio",
        "option", "radio", "searchbox", "slider", "spinbutton", "switch", "tab", "textbox", "treeitem",
    ];

    /// <summary>
    /// The names an action may take, for each action named by what it does
    /// where it is offered, and for the steps every wizard shares.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Names = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // A dialog that asks before it acts is left by Cancel, and one that
        // says what was done, by Close.
        ["close-dialog"] = ["Cancel", "Close"],

        // The new-set wizard has nothing to keep, so it is cancelled; a set's
        // settings are closed until something in them is changed, and then
        // the change is discarded.
        ["set-cancel-all"] = ["Cancel", "Close", "Discard changes"],

        // A new destination is declared; one that exists has its changes saved.
        ["dest-save"] = ["Declare destination", "Save changes"],

        // Among a new set's sources a rule filters what is kept, among its
        // exclusions it excludes, and in a set's settings a list beside it says
        // which it does.
        ["rule-add-raw"] = ["Add filter", "Add exclusion", "Add rule"],

        // A row's restore stands beside the name of what the row holds; the
        // foot of a backup's listing says whether it restores the backup or
        // the folder on show.
        ["restore"] = ["Restore…", "Restore this snapshot…", "Restore this folder…"],

        // Both wizards and the set-up move on by Next and back by Back. The
        // restore wizard's source screen says what moving on there does.
        ["wiz-next"] = ["Next ›"],
        ["rst-continue"] = ["Next ›", "Open source"],
        ["wiz-back"] = ["‹ Back"],
        ["rst-back"] = ["‹ Back"],
        ["setup-back"] = ["‹ Back"],
    };

    /// <summary>The form an action's name keeps where the action is named for the one item it acts on.</summary>
    private static readonly Dictionary<string, Regex> Forms = new(StringComparer.Ordinal)
    {
        ["sel-open"] = new(@"^Expand \S", RegexOptions.CultureInvariant),
        ["rst-open"] = new(@"^(Expand|Collapse) \S", RegexOptions.CultureInvariant),
        ["picker-to"] = new(@"^ ?\S", RegexOptions.CultureInvariant),
        ["browse-to"] = new(@"^\S", RegexOptions.CultureInvariant),
        ["wiz-goto"] = new(@"^\d+\. \S", RegexOptions.CultureInvariant),
        ["job-details"] = new(@"^Details of the run started \S", RegexOptions.CultureInvariant),
    };

    /// <summary>Every control on show that carries an action, as its action and its accessible name.</summary>
    internal static async Task<IReadOnlyList<(string Action, string Name)>> NamedAsync(IPage page)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        try
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            var named = new List<(string, string)>();
            foreach (var node in tree!.Value.GetProperty("nodes").EnumerateArray())
            {
                if ((node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean())
                    || Value(node, "role") is not { } role || !Widgets.Contains(role)
                    || !node.TryGetProperty("backendDOMNodeId", out var backend))
                {
                    continue;
                }

                var described = await session.SendAsync(
                    "DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backend.GetInt32() });
                var element = described!.Value.GetProperty("node");
                if (!element.TryGetProperty("attributes", out var pairs))
                {
                    continue;
                }

                var action = pairs.EnumerateArray().Select(pair => pair.GetString()).Chunk(2)
                    .FirstOrDefault(pair => pair[0] == "data-action")?[1];
                if (action is not null)
                {
                    named.Add((action, Value(node, "name") ?? ""));
                }
            }

            return named;
        }
        finally
        {
            await session.DetachAsync();
        }
    }

    /// <summary>
    /// What is named against the rule, among controls seen where each was
    /// shown: an action named more than one way, a name not among its action's
    /// listed names, and a name that does not keep its action's form. Each
    /// name is reported once, at the first place it was seen.
    /// </summary>
    internal static IReadOnlyList<string> Inconsistent(IEnumerable<(string Where, string Action, string Name)> seen)
    {
        var found = new List<string>();
        foreach (var action in seen.GroupBy(sighting => sighting.Action, StringComparer.Ordinal))
        {
            var named = action.GroupBy(sighting => sighting.Name, StringComparer.Ordinal).ToList();
            if (Names.TryGetValue(action.Key, out var names))
            {
                var listed = string.Join(" or ", names.Select(name => $"\"{name}\""));
                found.AddRange(named.Where(name => !names.Contains(name.Key, StringComparer.Ordinal))
                    .Select(name => $"{name.First().Where}: {action.Key} is named \"{name.Key}\", where it is named {listed}"));
            }
            else if (Forms.TryGetValue(action.Key, out var form))
            {
                found.AddRange(named.Where(name => !form.IsMatch(name.Key))
                    .Select(name => $"{name.First().Where}: {action.Key} is named \"{name.Key}\", not as {form}"));
            }
            else if (named.Count > 1)
            {
                found.Add($"{action.Key} is named "
                    + string.Join(", ", named.Select(name => $"\"{name.Key}\" at {name.First().Where}")));
            }
        }

        return found;
    }

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.GetString()
            : null;
}
