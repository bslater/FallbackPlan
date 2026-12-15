using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether wherever a keyboard moves focus, some of what it lands on can be
/// seen, and is not entirely hidden behind something the page lays over it
/// (WCAG 2.2 success criterion 2.4.11), asked of the browser at each step.
/// </summary>
/// <remarks>
/// Focus is followed the way a keyboard moves it, by Tab until it comes round
/// to where it started, and again by Shift and Tab, since each scrolls what it
/// reaches into view from a different side. Wherever it lands, points spread
/// over the part of the element inside the window are each asked what the
/// browser would hit there, once the page has been drawn twice since focus
/// moved, so whatever the page does as it draws is in place, as a person
/// would see it. Focus is hidden if no point hits the element or
/// anything inside it, whatever covers it and however much shows through.
/// An element with no size, or one taken out of view by its own styles, is the
/// focus-visible check's to report, not this one's.
/// </remarks>
internal static class FocusObscured
{
    /// <summary>
    /// How many steps focus may take before it is taken not to come round: far
    /// more than any one state of the console holds.
    /// </summary>
    private const int MostSteps = 400;

    private const string Unfocused =
        """
        () => {
          if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
          window.__obscuredWalk = { visited: new Set(), last: null };
        }
        """;

    private const string Focused =
        "async () => {\n"
        + "await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));\n"
        + PageColour.Functions +
        """
          const walk = window.__obscuredWalk;
          const element = document.activeElement;
          if (!element || element === document.body || element === document.documentElement) return "away";
          if (element === walk.last) return "again";
          walk.last = element;
          if (walk.visited.has(element)) return "round";
          walk.visited.add(element);
          if (!shownAt(element)) return "ok";
          const label = (element.getAttribute("aria-label") || element.textContent || element.value || "").trim().replace(/\s+/g, " ").slice(0, 30);
          const where = `${describe(element)} | "${label}"`;
          const box = element.getBoundingClientRect();
          const left = Math.max(box.left, 0);
          const right = Math.min(box.right, document.documentElement.clientWidth);
          const top = Math.max(box.top, 0);
          const bottom = Math.min(box.bottom, document.documentElement.clientHeight);
          if (right <= left || bottom <= top) return `out of view | focus is on something outside the window | ${where}`;
          let cover = null;
          for (const across of [0.1, 0.3, 0.5, 0.7, 0.9]) {
            for (const down of [0.1, 0.5, 0.9]) {
              const hit = document.elementFromPoint(left + (right - left) * across, top + (bottom - top) * down);
              if (hit && (hit === element || element.contains(hit))) return "ok";
              cover ??= hit;
            }
          }
          return `hidden | behind ${cover ? describe(cover) : "nothing the browser hits"} | ${where}`;
        }
        """;

    /// <summary>
    /// Whether the control that has focus now can be seen: "ok", or why not,
    /// what covers it, and where it is.
    /// </summary>
    public static Task<string> WhereFocusIsAsync(IPage page) =>
        page.EvaluateAsync<string>($"() => {{ window.__obscuredWalk = {{ visited: new Set(), last: null }}; return ({Focused})(); }}");

    /// <summary>
    /// Each place focus lands, moved by Tab and then by Shift and Tab from
    /// nothing focused until it comes round, where none of the element can be
    /// seen: why, what covers it, and where it is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> HiddenAsync(IPage page)
    {
        var found = new List<string>();
        found.AddRange(await WalkAsync(page, "Tab"));
        found.AddRange(await WalkAsync(page, "Shift+Tab"));
        return found;
    }

    private static async Task<IReadOnlyList<string>> WalkAsync(IPage page, string key)
    {
        await page.EvaluateAsync(Unfocused);
        var found = new List<string>();
        var away = 0;
        for (var step = 0; step < MostSteps; step++)
        {
            await page.Keyboard.PressAsync(key);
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
                    found.Add($"{key}: {verdict}");
                    break;
            }

            away = 0;
        }

        found.Add($"{key}: focus did not come round within {MostSteps} steps");
        return found;
    }
}
