using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The contrast a page's visible text has against what is behind it, worked
/// out in the page from the colours the browser computed (WCAG 2.2 success
/// criterion 1.4.3).
/// </summary>
/// <remarks>
/// A text's colour, its opacity and the opacity of everything it sits in are
/// laid over the backgrounds beneath it, translucent ones composited down to
/// the first opaque one. Text at least 24 CSS pixels, or 18.66 and bold, needs
/// 3:1; all other text 4.5:1. A disabled control's text is exempt, as the
/// criterion exempts an inactive component, and so is text still moving into
/// place, which is judged once it has settled. Text over a background image or
/// gradient cannot be judged from colours and is reported as such rather than
/// passed.
/// </remarks>
internal static class TextContrast
{
    private const string Script =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          for (const element of document.querySelectorAll("body *")) {
            const own = [...element.childNodes].filter(n => n.nodeType === Node.TEXT_NODE).map(n => n.textContent).join("").trim();
            if (!own && !element.matches(fields)) continue;
            if (!element.checkVisibility({ visibilityProperty: true, contentVisibilityAuto: true })) continue;
            const box = element.getBoundingClientRect();
            if (box.width <= 1 || box.height <= 1) continue;
            if (element.closest(":disabled, [aria-disabled=true]")) continue;
            if (settling(element)) continue;
            const style = getComputedStyle(element);
            const colour = parse(style.color);
            if (!colour) continue;
            const back = behind(element);
            const size = parseFloat(style.fontSize);
            const large = size >= 24 || (size >= 18.66 && parseInt(style.fontWeight, 10) >= 700);
            const need = large ? 3 : 4.5;
            const sample = (own || element.value || element.placeholder || "").slice(0, 40);
            if (!back) { found.push(`unjudged (background image) | ${describe(element)} | "${sample}"`); continue; }
            const seen = shown(colour, element, back);
            const measured = ratio(seen, back);
            if (measured + 0.005 < need) {
              found.push(`${measured.toFixed(2)} < ${need} | ${hex(seen)} on ${hex(back)} | ${describe(element)} | "${sample}"`);
            }
          }
          return found;
        }
        """;

    /// <summary>
    /// Each visible text the page shows below the contrast it needs: the
    /// ratio, the two colours as shown, where it is and what it says.
    /// </summary>
    public static async Task<IReadOnlyList<string>> BelowAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);
}
