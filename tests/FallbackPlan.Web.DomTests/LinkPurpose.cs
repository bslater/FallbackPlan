using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether each link says where it goes, by its name and the words around
/// it: WCAG 2.2's link purpose in context (2.4.4).
/// </summary>
/// <remarks>
/// A person who moves from link to link with a screen reader, or who lists
/// a page's links, hears each name alone or with the sentence, list item or
/// table cell that holds it. A link named by no words, or by words that say
/// nothing of where it goes, such as "here" or "more", leaves that person to
/// guess; so do two links named alike in the same words around them that go
/// to different places. A link here is an element that is one, or a button
/// the console draws as one, which a person meets as one. Its name is read
/// as the browser names it: the text its <c>aria-labelledby</c> names, its
/// <c>aria-label</c>, or the words it holds that a screen reader speaks,
/// a symbol given words counting by its words. Where it goes is its address,
/// or, for a button drawn as a link, what its data attributes say it does.
/// Whether the words chosen say it well is left for the manual audit. Only
/// what is shown is judged, so each state a person can reach has to be
/// visited.
/// </remarks>
internal static partial class LinkPurpose
{
    /// <summary>Names that say nothing of where a link goes, as a word or two alone.</summary>
    private static readonly HashSet<string> Vague = new(StringComparer.Ordinal)
    {
        "here", "click here", "click", "more", "read more", "learn more", "see more", "more info", "info", "link",
        "this", "this link", "go", "go here", "open", "details", "continue reading",
    };

    /// <summary>
    /// Each link on show, behind no open modal dialog, as its name, the words
    /// of what holds it, where it goes, and how it is named in a finding.
    /// </summary>
    private const string Script =
        """
        () => {
          const modal = document.querySelector("dialog[open]:modal");
          const shown = element => {
            const box = element.getBoundingClientRect();
            return box.width > 0 && box.height > 0 && getComputedStyle(element).visibility !== "hidden";
          };
          const heard = node => {
            if (node.nodeType === Node.TEXT_NODE) return node.data;
            if (node.nodeType !== Node.ELEMENT_NODE) return "";
            if (node.getAttribute("aria-hidden") === "true") return "";
            const style = getComputedStyle(node);
            if (style.display === "none" || style.visibility === "hidden") return "";
            if (node.getAttribute("role") === "img") return ` ${node.getAttribute("aria-label") ?? ""} `;
            return [...node.childNodes].map(heard).join("");
          };
          const tidy = text => text.replace(/\s+/g, " ").trim();
          const nameOf = element => {
            const by = element.getAttribute("aria-labelledby");
            if (by) return tidy(by.split(/\s+/).map(id => document.getElementById(id)).filter(Boolean).map(heard).join(" "));
            const label = element.getAttribute("aria-label");
            if (label && label.trim()) return tidy(label);
            return tidy(heard(element));
          };
          const goesTo = element => {
            const href = element.getAttribute("href");
            if (href !== null) return href;
            const data = Object.keys(element.dataset).sort().map(key => `${key}=${element.dataset[key]}`);
            return data.join(" ");
          };
          const name = element =>
            element.tagName.toLowerCase() + (element.id ? `#${element.id}` : "") + [...element.classList].map(c => `.${c}`).join("");

          const found = [];
          for (const element of document.querySelectorAll("a[href], [role=link], .link-button")) {
            if (!shown(element) || (modal && !modal.contains(element))) continue;
            const holder = element.parentElement?.closest("p, li, td, th, dd, dt, caption, figcaption, nav, h1, h2, h3, h4, h5, h6");
            found.push([nameOf(element), holder ? tidy(heard(holder)) : "", goesTo(element), name(element)]);
          }
          return found;
        }
        """;

    /// <summary>
    /// What each link on show says of where it goes that is found wanting,
    /// one line to a fault; each place a link goes is added to
    /// <paramref name="seen"/>, by its address or by what a button drawn as
    /// a link does.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> FindAsync(IPage page, string where, ISet<string> seen)
    {
        var found = new List<string>();
        var links = (await page.EvaluateAsync<string[][]>(Script))
            .Select(row => (Name: row[0], Context: row[1], GoesTo: row[2], Element: row[3]))
            .ToList();
        foreach (var link in links)
        {
            _ = seen.Add(Kind(link.GoesTo));
            if (!Words().IsMatch(link.Name))
            {
                found.Add($"{where}: {link.Element} is named by no words");
            }
            else if (Vague.Contains(Plain(link.Name)))
            {
                found.Add($"{where}: {link.Element}, {JsonSerializer.Serialize(link.Name)}, says nothing of where it goes");
            }
        }

        foreach (var alike in links.GroupBy(link => (link.Name, link.Context)))
        {
            var places = alike.Select(link => link.GoesTo).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (places.Count > 1)
            {
                found.Add(
                    $"{where}: {JsonSerializer.Serialize(alike.Key.Name)} names links that go to {string.Join(" and ", places)} "
                    + $"in {JsonSerializer.Serialize(alike.Key.Context)}");
            }
        }

        return found;
    }

    /// <summary>
    /// The kind of place a link goes, as the tests say which they saw: its
    /// address, or the action a button drawn as a link takes.
    /// </summary>
    private static string Kind(string goesTo)
    {
        var action = goesTo.Split(' ').FirstOrDefault(part => part.StartsWith("action=", StringComparison.Ordinal));
        return action?["action=".Length..] ?? goesTo;
    }

    private static string Plain(string name) => Space().Replace(NotLetters().Replace(name.ToLowerInvariant(), " "), " ").Trim();

    [GeneratedRegex(@"[\p{L}\p{N}]", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotLetters();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Space();
}
