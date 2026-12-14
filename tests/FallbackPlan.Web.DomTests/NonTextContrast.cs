using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a page's fields, and whatever has focus, can be told from what is
/// around them (WCAG 2.2 success criteria 1.4.11 and 2.4.7), worked out in
/// the page from the colours the browser computed.
/// </summary>
/// <remarks>
/// A field is found by its edge or by its fill, so it needs one or the other
/// to stand 3:1 from what is around it; a field that is disabled is exempt, as
/// the criterion exempts an inactive component, and so is one behind an open
/// modal dialog, which cannot be reached until the dialog closes and is judged
/// in the state it can be. Focus is followed the way a
/// keyboard moves it, one Tab at a time, until it comes round to where it
/// started. Wherever it lands, the element has to be shown and has to show
/// focus: by the browser's own ring, which the criterion leaves to the browser,
/// or by an outline the page draws only while it is focused, 3:1 from what is
/// around it. A focus shown some other way — by a shadow, a border or a fill —
/// is reported rather than passed, since this check does not judge it.
/// </remarks>
internal static class NonTextContrast
{
    /// <summary>
    /// How many steps focus may take before it is taken not to come round: far
    /// more than any one state of the console holds.
    /// </summary>
    private const int MostSteps = 400;

    private const string Fields =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const modal = document.querySelector("dialog:modal");
          for (const element of document.querySelectorAll(fields)) {
            if (modal && !modal.contains(element)) continue;
            if (!shownAt(element)) continue;
            if (element.closest(":disabled, [aria-disabled=true]")) continue;
            if (settling(element)) continue;
            const around = behind(element.parentElement);
            if (!around) { found.push(`unjudged (background image) | ${describe(element)}`); continue; }
            const style = getComputedStyle(element);
            const fill = parse(style.backgroundColor);
            const inside = fill ? shown(fill, element, around) : around;
            let best = ratio(inside, around);
            let edge = null;
            for (const side of ["Top", "Right", "Bottom", "Left"]) {
              const width = parseFloat(style[`border${side}Width`]);
              const kind = style[`border${side}Style`];
              const colour = parse(style[`border${side}Color`]);
              if (!(width >= 1) || kind === "none" || kind === "hidden" || !colour) continue;
              const seen = shown(colour, element, around);
              const measured = ratio(seen, around);
              if (!edge || measured > edge.measured) edge = { seen, measured };
            }
            if (edge && edge.measured > best) best = edge.measured;
            if (best + 0.005 < 3) {
              found.push(`${best.toFixed(2)} < 3 | ${edge ? "edge " + hex(edge.seen) : "no edge"}, fill ${hex(inside)} on ${hex(around)} | ${describe(element)}`);
            }
          }
          return found;
        }
        """;

    private const string Unfocused =
        """
        () => {
          if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
          const outlines = new Map();
          for (const element of document.querySelectorAll("body *")) {
            const style = getComputedStyle(element);
            outlines.set(element, `${style.outlineStyle} ${style.outlineWidth} ${style.outlineColor}`);
          }
          window.__focusWalk = { outlines, visited: new Set(), last: null };
        }
        """;

    private const string Focused =
        "() => {\n" + PageColour.Functions +
        """
          const walk = window.__focusWalk;
          const element = document.activeElement;
          if (!element || element === document.body || element === document.documentElement) return "away";
          if (element === walk.last) return "again";
          walk.last = element;
          if (walk.visited.has(element)) return "round";
          walk.visited.add(element);
          const label = (element.getAttribute("aria-label") || element.textContent || "").trim().slice(0, 30);
          const where = `${describe(element)} | "${label}"`;
          if (!shownAt(element)) return `unseen | focus is on something not shown | ${where}`;
          const style = getComputedStyle(element);
          if (style.outlineStyle === "auto") return "ok";
          const width = parseFloat(style.outlineWidth);
          if (style.outlineStyle === "none" || style.outlineStyle === "hidden" || !(width >= 1)) {
            return `no outline | focus shows no outline | ${where}`;
          }
          if (walk.outlines.get(element) === `${style.outlineStyle} ${style.outlineWidth} ${style.outlineColor}`) {
            return `unchanged | the outline is the same unfocused | ${where}`;
          }
          const around = behind(element.parentElement);
          if (!around) return `unjudged (background image) | ${where}`;
          let next = around;
          if (parseFloat(style.outlineOffset) < 0) {
            const fill = parse(style.backgroundColor);
            if (fill) next = shown(fill, element, around);
          }
          const seen = shown(parse(style.outlineColor), element, next);
          const measured = ratio(seen, next);
          if (measured + 0.005 < 3) return `${measured.toFixed(2)} < 3 | outline ${hex(seen)} on ${hex(next)} | ${where}`;
          return "ok";
        }
        """;

    /// <summary>
    /// Each visible field that cannot be told from what is around it: the
    /// better of its edge and its fill, the colours as shown, and where it is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> FieldsBelowAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Fields);

    /// <summary>
    /// Each place focus lands, moved by Tab from nothing focused until it
    /// comes round, where it is not shown or does not show: what is wrong and
    /// where it is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> FocusUnseenAsync(IPage page)
    {
        await page.EvaluateAsync(Unfocused);
        var found = new List<string>();
        var away = 0;
        for (var step = 0; step < MostSteps; step++)
        {
            await page.Keyboard.PressAsync("Tab");
            var verdict = await page.EvaluateAsync<string>(Focused);
            switch (verdict)
            {
                case "round":
                    return found;
                case "away":
                    // Focus passes out of the page once a round and comes back;
                    // twice in a row means the page holds nothing it can reach.
                    if (++away == 2)
                    {
                        return found;
                    }

                    continue;
                case "ok":
                case "again":
                    break;
                default:
                    found.Add(verdict);
                    break;
            }

            away = 0;
        }

        found.Add($"focus did not come round within {MostSteps} steps");
        return found;
    }
}
