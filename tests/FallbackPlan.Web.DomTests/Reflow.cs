using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a page fits the width of its window, so that someone reading it
/// at four times the size, or on a narrow screen, scrolls only one way (WCAG
/// 2.2 success criterion 1.4.10), judged from where the browser lays it out.
/// </summary>
/// <remarks>
/// The page itself must not scroll across. Nothing shown may reach past the
/// window's edge, or past the edge of a box that cuts it off, unless the box
/// lets it be scrolled to. A box that scrolls across, whether what it scrolls
/// is its own words or what is inside it, is allowed only where it holds a
/// table, whose rows and columns are the two-dimensional layout the criterion
/// excepts; any other box that scrolls across is reported. Something fixed to
/// the window, as the toasts are, is cut off only by the window: the boxes it
/// sits in do not hold it. What lies
/// behind an open modal dialog is not judged item by item, since nothing
/// reaches it until the dialog closes; the page's own width still is, being
/// what the dialog closes onto.
/// </remarks>
internal static class Reflow
{
    private const string Script =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const width = document.documentElement.clientWidth;
          const near = 1;
          const modal = document.querySelector("dialog:modal");
          const root = document.scrollingElement;
          if (root.scrollWidth > width + near) found.push(`the page scrolls across | ${root.scrollWidth} wide in a window ${width} wide`);
          const scrollsAcross = node => {
            const overflow = getComputedStyle(node).overflowX;
            return (overflow === "auto" || overflow === "scroll") && node.scrollWidth > node.clientWidth + near;
          };
          const clips = node => getComputedStyle(node).overflowX !== "visible";
          const leaves = [...document.querySelectorAll("body *")].filter(element =>
            !(modal && !modal.contains(element)) && shownAt(element)
            && (element.matches("button, input, select, textarea, a[href], img, svg")
              || [...element.childNodes].some(node => node.nodeType === Node.TEXT_NODE && node.data.trim())));
          const reported = new Set();
          const reportScroller = node => {
            if (node.querySelector("table") || reported.has(node)) return;
            reported.add(node);
            found.push(`scrolls across | ${node.scrollWidth} wide in ${node.clientWidth} | ${describe(node)}`);
          };
          for (const element of leaves) {
            if (scrollsAcross(element)) reportScroller(element);
            const box = element.getBoundingClientRect();
            let edge = width;
            let holder = null;
            for (let from = element, node = element.parentElement; node && node !== document.body; from = node, node = node.parentElement) {
              if (getComputedStyle(from).position === "fixed") break;
              if (!clips(node)) continue;
              holder = node;
              break;
            }
            if (holder && scrollsAcross(holder)) {
              reportScroller(holder);
              continue;
            }
            if (holder) edge = Math.min(edge, holder.getBoundingClientRect().right);
            if (box.right > edge + near) {
              found.push(`cut off | reaches ${Math.round(box.right)} past ${Math.round(edge)} | ${describe(element)} | "${(element.getAttribute("aria-label") || element.textContent || "").trim().replace(/\s+/g, " ").slice(0, 30)}"`);
            }
          }
          return found;
        }
        """;

    /// <summary>
    /// Each way the page does not fit its window's width: the page scrolling
    /// across, a box other than a table's that scrolls across, or something
    /// cut off at an edge, with where it is.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnfitAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);
}
