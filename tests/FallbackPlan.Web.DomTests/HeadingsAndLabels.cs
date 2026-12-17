using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether each heading says what it heads and each field's label says what
/// it is for, as WCAG 2.2's headings and labels (2.4.6) asks, read from the
/// accessibility tree Chromium builds.
/// </summary>
/// <remarks>
/// A person who moves from heading to heading, or from field to field, hears
/// each name with little around it: the group, dialog or region that holds
/// it, and for a heading the heading above it. A heading named by no words,
/// or by words that say nothing alone, such as "Details", leaves that person
/// to guess; so does a heading with nothing beneath it, and two headings at
/// one level beneath the same heading named alike. Two fields named alike
/// with nothing around them to tell them apart, whatever kind each is, leave
/// a person to guess which is which. Only what is shown, and not behind an
/// open modal dialog, is in the tree, so each state a person can reach has
/// to be visited. Whether the words chosen say it well is left for the
/// manual audit.
/// </remarks>
internal static partial class HeadingsAndLabels
{
    /// <summary>Names that say nothing of what a heading heads or a field is for, as a word or two alone.</summary>
    private static readonly HashSet<string> Vague = new(StringComparer.Ordinal)
    {
        "details", "info", "information", "more", "misc", "miscellaneous", "other", "general", "untitled", "heading",
        "title", "section", "options", "value", "field", "input", "text", "entry", "enter", "type here",
    };

    /// <summary>The roles of the fields a person fills in or chooses with.</summary>
    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal)
    {
        "textbox", "combobox", "checkbox", "radio", "spinbutton", "searchbox", "slider", "switch", "listbox",
    };

    /// <summary>
    /// The roles that hold fields and headings and, by their names, tell
    /// apart what they hold.
    /// </summary>
    private static readonly HashSet<string> Holders = new(StringComparer.Ordinal)
    {
        "group", "radiogroup", "dialog", "alertdialog", "region", "form", "table", "row",
    };

    /// <summary>What, beneath a heading, is something it heads besides words.</summary>
    private static readonly HashSet<string> Headed = new(StringComparer.Ordinal)
    {
        "button", "link", "image", "img", "table", "list", "tree", "heading",
    };

    /// <summary>
    /// What the headings and fields on show are found wanting in, one line to
    /// a fault; <paramref name="judged"/> counts what was read.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> FindAsync(IPage page, string where, Judged judged)
    {
        var nodes = await CdpReading.ReadAsync(page, async session =>
        {
            var tree = await session.SendAsync("Accessibility.getFullAXTree");
            return tree!.Value.GetProperty("nodes").EnumerateArray().Select(node => node.Clone()).ToList();
        });

        var byId = nodes.ToDictionary(node => node.GetProperty("nodeId").GetString()!, StringComparer.Ordinal);
        var root = nodes.First(node => !node.TryGetProperty("parentId", out _));
        var order = new List<Entry>();
        Visit(root, -1, byId, order);

        var found = new List<string>();
        var headings = new List<(int Level, string Name)>();
        var headingsAlike = new Dictionary<string, int>(StringComparer.Ordinal);
        var fieldsAlike = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < order.Count; index++)
        {
            var entry = order[index];
            if (entry.Ignored)
            {
                continue;
            }

            if (entry.Role == "heading")
            {
                judged.Headings++;
                var level = entry.Level;
                while (headings.Count > 0 && headings[^1].Level >= level)
                {
                    headings.RemoveAt(headings.Count - 1);
                }

                var above = headings.Count > 0 ? headings[^1].Name : "";
                headings.Add((level, entry.Name));
                if (!Words().IsMatch(entry.Name))
                {
                    found.Add($"{where}: a heading at level {level} is named by no words");
                    continue;
                }

                if (Vague.Contains(Plain(entry.Name)))
                {
                    found.Add($"{where}: the heading {JsonSerializer.Serialize(entry.Name)} says nothing of what it heads");
                }

                if (!HeadsSomething(order, index))
                {
                    found.Add($"{where}: the heading {JsonSerializer.Serialize(entry.Name)} heads nothing");
                }

                var key = $"{level}\u0001{above}\u0001{entry.Name}\u0001{Context(order, index)}";
                headingsAlike[key] = headingsAlike.GetValueOrDefault(key) + 1;
            }
            else if (Fields.Contains(entry.Role))
            {
                judged.Fields++;
                if (!Words().IsMatch(entry.Name))
                {
                    continue;
                }

                if (Vague.Contains(Plain(entry.Name)))
                {
                    found.Add($"{where}: the {entry.Role} {JsonSerializer.Serialize(entry.Name)} says nothing of what it is for");
                }

                var key = $"{entry.Name}\u0001{Context(order, index)}";
                fieldsAlike[key] = fieldsAlike.GetValueOrDefault(key) + 1;
            }
        }

        foreach (var (key, count) in headingsAlike.Where(pair => pair.Value > 1).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var parts = key.Split('\u0001');
            found.Add(
                $"{where}: {count} headings at level {parts[0]} beneath {JsonSerializer.Serialize(parts[1])} are named "
                + $"{JsonSerializer.Serialize(parts[2])} in {parts[3]}");
        }

        foreach (var (key, count) in fieldsAlike.Where(pair => pair.Value > 1).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var parts = key.Split('\u0001');
            found.Add($"{where}: {count} fields are named {JsonSerializer.Serialize(parts[0])} with nothing to tell them apart in {parts[1]}");
        }

        return found;
    }

    private static void Visit(JsonElement node, int parent, Dictionary<string, JsonElement> byId, List<Entry> order)
    {
        var index = order.Count;
        var ignored = node.TryGetProperty("ignored", out var flag) && flag.GetBoolean();
        var level = node.TryGetProperty("properties", out var properties)
            ? properties.EnumerateArray()
                .Where(property => property.GetProperty("name").GetString() == "level")
                .Select(property => property.GetProperty("value").GetProperty("value").GetInt32())
                .FirstOrDefault()
            : 0;
        order.Add(new Entry(Value(node, "role") ?? "", Tidy(Value(node, "name") ?? ""), level, ignored, parent));
        if (node.TryGetProperty("childIds", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                if (byId.TryGetValue(child.GetString()!, out var next))
                {
                    Visit(next, index, byId, order);
                }
            }
        }

        order[index] = order[index] with { End = order.Count };
    }

    /// <summary>
    /// Whether something is shown between a heading and the next heading at
    /// its level or above, within what holds it.
    /// </summary>
    private static bool HeadsSomething(List<Entry> order, int index)
    {
        var heading = order[index];
        var scope = order.Count;
        for (var at = heading.Parent; at >= 0; at = order[at].Parent)
        {
            if (!order[at].Ignored && (Holders.Contains(order[at].Role) || order[at].Role == "main"))
            {
                scope = order[at].End;
                break;
            }
        }

        for (var next = heading.End; next < scope; next++)
        {
            var entry = order[next];
            if (entry.Ignored)
            {
                continue;
            }

            if (entry.Role == "heading" && entry.Level <= heading.Level)
            {
                return false;
            }

            if ((entry.Role == "StaticText" && Words().IsMatch(entry.Name)) || Fields.Contains(entry.Role) || Headed.Contains(entry.Role))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The named holders around an entry, innermost first, as a finding says where it is.</summary>
    private static string Context(List<Entry> order, int index)
    {
        var holders = new List<string>();
        for (var at = order[index].Parent; at >= 0; at = order[at].Parent)
        {
            if (!order[at].Ignored && Holders.Contains(order[at].Role))
            {
                holders.Add($"{order[at].Role} {JsonSerializer.Serialize(order[at].Name)}");
            }
        }

        return holders.Count == 0 ? "the page" : string.Join(" in ", holders);
    }

    private static string? Value(JsonElement node, string property) =>
        node.TryGetProperty(property, out var holder) && holder.TryGetProperty("value", out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()
            : null;

    private static string Tidy(string text) => Space().Replace(text, " ").Trim();

    private static string Plain(string name) => Space().Replace(NotLetters().Replace(name.ToLowerInvariant(), " "), " ").Trim();

    [GeneratedRegex(@"[\p{L}\p{N}]", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotLetters();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Space();

    /// <summary>How many headings and fields were read, so a walk that read too few is known.</summary>
    internal sealed class Judged
    {
        public int Headings { get; set; }

        public int Fields { get; set; }
    }

    private sealed record Entry(string Role, string Name, int Level, bool Ignored, int Parent)
    {
        public int End { get; init; }
    }
}
