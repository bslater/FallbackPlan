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
/// check.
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

    /// <summary>Gives the page's text the room the criterion asks it to bear.</summary>
    public static Task ApplyAsync(IPage page) => page.EvaluateAsync(Apply);

    /// <summary>
    /// What the page loses as it stands: each place it does not fit its window
    /// and each piece of text that does not fit its box.
    /// </summary>
    public static async Task<IReadOnlyList<string>> LostAsync(IPage page) =>
        [.. await Reflow.UnfitAsync(page), .. await page.EvaluateAsync<string[]>(Overflowing)];
}
