using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether the console loses anything when its text is given the room WCAG
/// 2.2's text spacing (1.4.12) asks a page to bear: lines 1.5 times the font
/// size apart, paragraphs followed by twice it, letters 0.12 times it apart
/// and words 0.16 times it.
/// </summary>
/// <remarks>
/// The spacing is laid over the console's own style the way a reader's style
/// sheet would be, through the document's adopted style sheets, which the
/// console's policy allows. Anything lost is what <see cref="Reflow"/> reports
/// (the page or a box other than a table's scrolling across, something cut off
/// at an edge) and text that no longer fits its own box: spilling out over
/// what is beside or below it, or cut short where the box hides what does not
/// fit. A box's words are those in it directly or through elements running
/// inline, which have no box of their own to measure; a box inside it is
/// judged by its own. A box that scrolls its overflow is left to the reflow
/// check, so long as it shows three of its own lines: one squeezed thinner
/// by what is around it keeps everything in reach but shows too little to
/// read. Anything shown that fits its own box but reaches above or below a
/// box around it that hides what does not fit, rather than scrolling to it,
/// is lost too.
/// </remarks>
internal static class TextSpacing
{
    private const string Apply =
        """
        () => {
          const sheet = new CSSStyleSheet();
          sheet.replaceSync(`
            * { line-height: 1.5 !important; letter-spacing: 0.12em !important; word-spacing: 0.16em !important; }
            p { margin-bottom: 2em !important; }`);
          document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
        }
        """;

    private const string Overflowing =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const near = 1;
          const modal = document.querySelector("dialog:modal");
          const wordsOf = element => [...element.childNodes].flatMap(node =>
            node.nodeType === Node.TEXT_NODE ? (node.data.trim() ? [node] : [])
              : node.nodeType === Node.ELEMENT_NODE && getComputedStyle(node).display === "inline" ? wordsOf(node) : []);
          for (const element of document.querySelectorAll("body *")) {
            if (modal && !modal.contains(element)) continue;
            if (!shownAt(element)) continue;
            const style = getComputedStyle(element);
            if (style.display === "inline") continue;
            const words = wordsOf(element);
            const box = element.getBoundingClientRect();
            const left = box.left + element.clientLeft;
            const top = box.top + element.clientTop;
            let reach = { left, top, right: left + element.clientWidth, bottom: top + element.clientHeight };
            const range = document.createRange();
            for (const node of words) {
              range.selectNodeContents(node);
              for (const line of range.getClientRects()) {
                reach = {
                  left: Math.min(reach.left, line.left), top: Math.min(reach.top, line.top),
                  right: Math.max(reach.right, line.right), bottom: Math.max(reach.bottom, line.bottom),
                };
              }
            }
            const said = `"${element.textContent.trim().replace(/\s+/g, " ").slice(0, 30)}"`;
            for (const [overflow, size, room] of [
              [style.overflowX, reach.right - reach.left, element.clientWidth],
              [style.overflowY, reach.bottom - reach.top, element.clientHeight],
            ]) {
              if (overflow === "auto" || overflow === "scroll" || size <= room + near) continue;
              found.push(`${overflow === "visible" ? "spills out of its box" : "cut short"} | ${Math.round(size)} in ${room} | ${describe(element)} | ${said}`);
              break;
            }
          }
          return found;
        }
        """;

    // Content in a box of its own can fit that box and still be lost: a box
    // around it that hides what does not fit, rather than scrolling to it,
    // cuts it off above or below. The reflow check looks only across.
    private const string Clipped =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const near = 1;
          const modal = document.querySelector("dialog:modal");
          const leaves = [...document.querySelectorAll("body *")].filter(element =>
            !(modal && !modal.contains(element)) && shownAt(element)
            && (element.matches("button, input, select, textarea, a[href], img, svg")
              || [...element.childNodes].some(node => node.nodeType === Node.TEXT_NODE && node.data.trim())));
          for (const element of leaves) {
            for (let node = element.parentElement; node && node !== document.body; node = node.parentElement) {
              const overflow = getComputedStyle(node).overflowY;
              if (overflow === "visible") continue;
              if (overflow === "auto" || overflow === "scroll") break;
              const box = element.getBoundingClientRect();
              const top = node.getBoundingClientRect().top + node.clientTop;
              const bottom = top + node.clientHeight;
              const way = box.bottom > bottom + near ? "below" : box.top < top - near ? "above" : null;
              if (way) found.push(`cut off ${way} | ${Math.round(way === "below" ? box.bottom - bottom : top - box.top)} past the edge of ${describe(node)} | ${describe(element)} | "${(element.getAttribute("aria-label") || element.textContent || "").trim().replace(/\s+/g, " ").slice(0, 30)}"`);
              break;
            }
          }
          return found;
        }
        """;

    // A box that scrolls up and down keeps what it holds in reach however
    // little of it shows. Squeezed by what is around it, it can show a
    // sliver; it is judged by the room it gives its own lines, whether or not
    // that leaves it big enough to count as shown.
    private const string Squeezed =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const near = 1;
          const modal = document.querySelector("dialog:modal");
          for (const element of document.querySelectorAll("body *")) {
            if (modal && !modal.contains(element)) continue;
            if (!element.checkVisibility({ visibilityProperty: true, contentVisibilityAuto: true, opacityProperty: true })) continue;
            if (element.getBoundingClientRect().width <= 1) continue;
            const style = getComputedStyle(element);
            if (style.overflowY !== "auto" && style.overflowY !== "scroll") continue;
            if (element.scrollHeight <= element.clientHeight + near) continue;
            const line = parseFloat(style.lineHeight) || 1.2 * parseFloat(style.fontSize);
            if (element.clientHeight + near >= 3 * line) continue;
            found.push(`shows too little of what it scrolls | ${element.clientHeight} high of ${element.scrollHeight}, three lines being ${Math.round(3 * line)} | ${describe(element)}`);
          }
          return found;
        }
        """;

    /// <summary>Gives the page's text the room the criterion asks it to bear.</summary>
    public static Task ApplyAsync(IPage page) => page.EvaluateAsync(Apply);

    /// <summary>
    /// What the page loses as it stands: each place it does not fit its window,
    /// each piece of text that does not fit its box, and each box that scrolls
    /// with too little of it showing to read.
    /// </summary>
    public static async Task<IReadOnlyList<string>> LostAsync(IPage page) =>
    [
        .. await Reflow.UnfitAsync(page),
        .. await page.EvaluateAsync<string[]>(Overflowing),
        .. await page.EvaluateAsync<string[]>(Clipped),
        .. await page.EvaluateAsync<string[]>(Squeezed),
    ];
}
