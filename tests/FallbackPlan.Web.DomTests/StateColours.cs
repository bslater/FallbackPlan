using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether what the console draws in the colour of a state also tells that
/// state by something other than its colour: WCAG 2.2's use of colour
/// (1.4.1).
/// </summary>
/// <remarks>
/// The console has four state colours, ok, warn, serious and bad, each with
/// a soft form for a background. A person who cannot tell those colours
/// apart, or who hears the console rather than sees it, has only what else
/// is drawn and said. Every rule of the console's stylesheet that draws in a
/// state colour belongs to a <see cref="Family"/>, and the family says where
/// the state is told and in what words: in the element itself, or in the
/// element that holds it, as a connection's dot is told by the words beside
/// it. Where one rule draws more than one family, as the warnings list
/// draws a draft's defects and its warnings alike, each family says where
/// among what the rule draws it is. Those words are the text a person sees and a screen reader speaks
/// there: text hidden from assistive technology or by a style is not
/// counted, and a symbol given words is counted by its words, so a mark
/// drawn and named is both seen and heard. An element is judged when its own
/// colour, background, a border it draws, its fill or its stroke is a state
/// colour, unless it only inherits the colour of an element that is judged
/// itself. Whether the words chosen tell the state well is left for the
/// manual audit. Only what is shown is judged, so each state a person can
/// reach has to be visited.
/// </remarks>
internal static class StateColours
{
    /// <summary>The state colours, as the stylesheet's custom properties name them.</summary>
    private static readonly string[] Colours = ["ok", "warn", "serious", "bad", "ok-soft", "warn-soft", "serious-soft", "bad-soft"];

    /// <summary>Every family of what the console draws in a state colour.</summary>
    internal static readonly Family[] Families =
    [
        new("a badge", [".badge.ok", ".badge.warn", ".badge.serious", ".badge.bad"], null, null),
        new("the connection's dot", [".conn.ok .dot", ".conn.bad .dot"], ".conn", R(@"\b(un)?reachable\b")),
        new("the banner of a service gone", [".stale-banner"], null, null),
        new("the count of notices", [".nav .count.warn"], "a", R(@"\bNotices\b")),
        new("a step done", [".rst-step.done"], null, R(@"\bdone\b")),
        new("a draft's defect", [".warnings li"], null, R(@"^To fix\b"), "#draft-defects li:not(.advisory)"),
        new("a draft's warning", [".warnings li"], null, R(@"^Worth knowing\b"), "#draft-defects li.advisory"),
        new("a warning", [".warnings li"], null, null),
        new("a button whose act cannot be had back", [".btn.danger"], null, null),
        new("a destination's failure", [".dest-body b.bad", ".dest-body b.warn"], null, null),
        new("an exclusion", [".chip.removable.warn"], null, R(@"\bexclude\b")),
        new("a toast", [".toast.ok", ".toast.warn", ".toast.bad"], null, null),
        new("the set-up's warning", [".setup-danger", ".setup-facts .setup-danger b"], null, null),
        new(
            "the passphrase's strength",
            [".meter.meter-too_short > i", ".meter.meter-weak > i", ".meter.meter-fair > i", ".meter.meter-strong > i"],
            "#setup-strength",
            R(@"\b(too short|weak|fair|strong)\b.*\b(refused|accepted)\b")),
        new("a root read live", [".volume-report [data-live]"], null, null),
        new("records dropped", [".card .dropped"], null, null),
        new(
            "a record's level",
            ["table.data tr.lvl-warning td:nth-child(3)", "table.data tr.lvl-error td:nth-child(3)", "table.data tr.lvl-critical td:nth-child(3)"],
            null,
            null),
    ];

    /// <summary>
    /// Each element on show, behind no open modal dialog, drawn in a state
    /// colour, as the family that judges it (none where none does), how it
    /// is named, whether the words its family asks for are where they
    /// belong, and those words.
    /// </summary>
    private const string Script =
        """
        ([colours, families]) => {
          const probe = document.createElement("i");
          document.body.append(probe);
          const state = new Map();
          for (const name of colours) {
            probe.style.color = `var(--${name})`;
            const value = getComputedStyle(probe).color;
            if (probe.style.color && value !== getComputedStyle(document.body).color) state.set(value, name);
          }
          probe.remove();

          const modal = document.querySelector("dialog[open]:modal");
          const shown = element => {
            const box = element.getBoundingClientRect();
            return box.width > 0 && box.height > 0 && getComputedStyle(element).visibility !== "hidden";
          };
          const painted = element => {
            const style = getComputedStyle(element);
            const found = [];
            if (state.has(style.color)) found.push("color");
            if (state.has(style.backgroundColor)) found.push("background");
            for (const side of ["Top", "Right", "Bottom", "Left"]) {
              if (state.has(style[`border${side}Color`]) && parseFloat(style[`border${side}Width`]) > 0) found.push("border");
            }
            if (state.has(style.fill)) found.push("fill");
            if (state.has(style.stroke)) found.push("stroke");
            return found;
          };
          const words = node => {
            if (node.nodeType === Node.TEXT_NODE) return node.parentElement && shown(node.parentElement) ? node.data : "";
            if (node.nodeType !== Node.ELEMENT_NODE) return "";
            if (node.getAttribute("aria-hidden") === "true") return "";
            const style = getComputedStyle(node);
            if (style.display === "none" || style.visibility === "hidden") return "";
            if (node.getAttribute("role") === "img") return shown(node) ? ` ${node.getAttribute("aria-label") ?? ""} ` : "";
            return [...node.childNodes].map(words).join("");
          };
          const told = scope => words(scope).replace(/\s+/g, " ").trim();
          const name = element =>
            element.tagName.toLowerCase() + (element.id ? `#${element.id}` : "") + [...element.classList].map(c => `.${c}`).join("");

          const found = [];
          for (const element of document.body.querySelectorAll("*")) {
            if (!shown(element) || (modal && !modal.contains(element))) continue;
            const paints = painted(element);
            if (!paints.length) continue;
            const parent = element.parentElement;
            if (parent && paints.every(p => p === "color") && getComputedStyle(parent).color === getComputedStyle(element).color
                && painted(parent).length) continue;
            const family = families.find(f => element.matches(f.rules.join(", ")) && (!f.only || element.matches(f.only)));
            if (!family) { found.push(["", name(element), "", told(element)]); continue; }
            const scope = family.within ? element.closest(family.within) : element;
            const said = scope ? told(scope) : "";
            const holds = !!scope && (family.says ? new RegExp(family.says, "iu").test(said) : /\p{L}/u.test(said));
            found.push([family.name, name(element), holds ? "told" : "untold", said]);
          }
          return found;
        }
        """;

    /// <summary>
    /// Every rule of the page's stylesheets that draws in a state colour, as
    /// the stylesheet's own selectors, one to an entry.
    /// </summary>
    private const string Rules =
        """
        () => {
          const draws = /var\(--(?:ok|warn|serious|bad)(?:-soft)?[\s,)]/;
          const selectors = [];
          const visit = rules => {
            for (const rule of rules) {
              if (rule instanceof CSSStyleRule && draws.test(rule.style.cssText)) {
                selectors.push(...rule.selectorText.split(",").map(s => s.trim()));
              }
              if (rule.cssRules) visit(rule.cssRules);
            }
          };
          for (const sheet of document.styleSheets) visit(sheet.cssRules);
          return selectors;
        }
        """;

    /// <summary>
    /// What each element drawn in a state colour says of its state that is
    /// found wanting, one line to an element; the families judged are added
    /// to <paramref name="seen"/>.
    /// </summary>
    internal static Task<IReadOnlyList<string>> FindAsync(IPage page, string where, ISet<string> seen) =>
        FindAsync(page, where, seen, Families);

    /// <summary>
    /// What each element drawn in a state colour says of its state, judged by
    /// the families given.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> FindAsync(IPage page, string where, ISet<string> seen, IReadOnlyList<Family> families)
    {
        var argument = new object[]
        {
            Colours,
            families.Select(f => new { name = f.Name, rules = f.Rules, within = f.Within, says = f.Says?.ToString(), only = f.Only }).ToArray(),
        };
        var found = new List<string>();
        foreach (var line in await page.EvaluateAsync<string[][]>(Script, argument))
        {
            var (family, element, verdict, words) = (line[0], line[1], line[2], line[3]);
            if (family.Length == 0)
            {
                found.Add($"{where}: {element} is drawn in a state colour no family judges — {JsonSerializer.Serialize(words)}");
                continue;
            }

            _ = seen.Add(family);
            if (verdict == "untold")
            {
                found.Add($"{where}: {element}, {family}, is told by its colour alone — {JsonSerializer.Serialize(words)}");
            }
        }

        return found;
    }

    /// <summary>
    /// Each rule of the page's stylesheets that draws in a state colour and
    /// no family names, and each rule a family names that the stylesheets
    /// no longer hold.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> UnjudgedRulesAsync(IPage page, IReadOnlyList<Family> families)
    {
        var drawn = new HashSet<string>(await page.EvaluateAsync<string[]>(Rules), StringComparer.Ordinal);
        var named = families.SelectMany(f => f.Rules).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. drawn.Except(named).Order(StringComparer.Ordinal).Select(rule => $"{rule} draws in a state colour and no family names it"),
            .. named.Except(drawn).Order(StringComparer.Ordinal).Select(rule => $"{rule} is named by a family but draws no state colour"),
        ];
    }

    /// <summary>Each family named that no place showed.</summary>
    internal static IEnumerable<string> Unseen(ISet<string> seen, IEnumerable<string> judged) =>
        judged.Where(family => !seen.Contains(family)).Select(family => $"{family}: no place showed it");

    private static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    /// <summary>What the console draws in a state colour, and where and in what words the state is told besides.</summary>
    /// <param name="Name">The family, as a finding names it.</param>
    /// <param name="Rules">The stylesheet's selectors that draw it, as the stylesheet writes them.</param>
    /// <param name="Within">The element that holds the words, by a selector its nearest holder matches; the element itself when null.</param>
    /// <param name="Says">The words that tell the state; any words when null.</param>
    /// <param name="Only">
    /// Where among what the rules draw this family is, by a selector each of
    /// its elements matches, where one rule draws several families; anywhere
    /// the rules draw when null.
    /// </param>
    internal sealed record Family(string Name, string[] Rules, string? Within, Regex? Says, string? Only = null);
}
