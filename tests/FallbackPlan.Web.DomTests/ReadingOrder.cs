using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a page's words are read in the order they are drawn, so that
/// someone hearing it, or reading it with the page's styles set aside, meets
/// its parts in the sequence their meaning depends on (WCAG 2.2 success
/// criterion 1.3.2), judged from where the browser lays the page out.
/// </summary>
/// <remarks>
/// Every run of words a person can see, in the order the document holds
/// them, is judged against the run before it, as the tab-order rule judges
/// each press of Tab: at the nearest element holding both, the child of it
/// holding the run left and the child holding the run reached. The second
/// reads forward when the start of where it is drawn lies to the right of
/// the end of the first, or more than half of its first line lies below that
/// end. Otherwise it goes up, goes back to the left, or lands on what it
/// left. A part that wraps is judged from the last line the first is drawn
/// on to the first line of the second, so that words running on into the
/// next line read forward. Words positioned out of the part that holds them
/// are judged where they are drawn, unless that part, or one between, clips
/// what overflows it: words scrolled out of a box that scrolls are judged
/// where the box is.
/// A run hidden from assistive technology, a run drawn above or to the left
/// of the page, which no one sees, and the words of a toast are not judged:
/// a toast stands over whatever is on show and is heard as it arrives, so its
/// place in the reading is when it comes, not where it is drawn.
/// </remarks>
internal static class ReadingOrder
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private const string ReadScript =
        """
        (scope) => {
          const near = 1;
          const root = scope ? document.querySelector(scope) : document.body;
          const unread = "script, style, template, noscript, select, textarea, [aria-hidden=true], #toasts" + (scope ? "" : ", dialog");
          const boxes = (node) => {
            let rects;
            if (node.nodeType === Node.TEXT_NODE) {
              const range = document.createRange();
              range.selectNodeContents(node);
              rects = [...range.getClientRects()];
            } else {
              rects = [...node.getClientRects()];
            }
            return rects.filter((rect) => rect.width > 0 && rect.height > 0);
          };
          const words = (node) => node.textContent.trim().replace(/\s+/g, " ").slice(0, 40);
          const runs = [];
          const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
          for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            if (!node.textContent.trim()) continue;
            const parent = node.parentElement;
            if (!parent || parent.closest(unread)) continue;
            const drawn = boxes(node);
            if (drawn.length === 0 || drawn.every((rect) => rect.bottom + window.scrollY <= 0 || rect.right + window.scrollX <= 0)) continue;
            // A part that draws no box of its own answers that it is not
            // visible, though its words are drawn; the nearest that does is
            // asked instead, and the words' own visibility is inherited.
            let boxed = parent;
            while (boxed && boxed.getClientRects().length === 0) boxed = boxed.parentElement;
            if (!boxed || !boxed.checkVisibility({ opacityProperty: true }) || getComputedStyle(parent).visibility !== "visible") continue;
            runs.push(node);
          }
          // Where a run is drawn, as the part holding it at the parting: that
          // part's own box, unless the run is drawn outside it and nothing
          // between them clips what overflows, as a run positioned out of its
          // part is; then the run's own box. Words scrolled out of a box that
          // scrolls are held by that box.
          const drawnAt = (run, part) => {
            const own = boxes(run);
            if (part === run) return own;
            const held = boxes(part);
            if (held.length === 0) return own;
            for (let element = run.parentElement; element; element = element.parentElement) {
              const style = getComputedStyle(element);
              if (style.overflowX !== "visible" || style.overflowY !== "visible") return held;
              if (element === part) break;
            }
            const left = Math.min(...held.map((rect) => rect.left)), right = Math.max(...held.map((rect) => rect.right));
            const top = Math.min(...held.map((rect) => rect.top)), bottom = Math.max(...held.map((rect) => rect.bottom));
            const inside = own.every((rect) => rect.left >= left - near && rect.right <= right + near && rect.top >= top - near && rect.bottom <= bottom + near);
            return inside ? held : own;
          };
          const found = [];
          for (let i = 1; i < runs.length; i++) {
            const before = runs[i - 1];
            const now = runs[i];
            let common = before.parentNode;
            while (!common.contains(now)) common = common.parentNode;
            const branch = (node) => {
              while (node.parentNode !== common) node = node.parentNode;
              return node;
            };
            const from = drawnAt(before, branch(before));
            const to = drawnAt(now, branch(now));
            const end = from[from.length - 1];
            const start = to[0];
            if (start.left >= end.right - near || start.top + start.height / 2 >= end.bottom - near) continue;
            const way = start.bottom <= end.top + near ? "goes up" : start.right <= end.left + near ? "goes back to the left" : "lands on what it left";
            found.push(`"${words(before)}" → "${words(now)}": ${way}`);
          }
          return JSON.stringify({ runs: runs.length, found });
        }
        """;

    /// <summary>
    /// Reads the runs of words within what <paramref name="scope"/> selects,
    /// or the page outside any dialog when it is null, and returns how many
    /// were judged and each that was read out of the order it is drawn.
    /// </summary>
    public static async Task<Reading> ReadAsync(IPage page, string? scope = null)
    {
        var json = await page.EvaluateAsync<string>(ReadScript, scope);
        return JsonSerializer.Deserialize<Reading>(json, Json) ?? new Reading(0, []);
    }

    /// <summary>How many runs of words a reading judged, and each read out of the order it is drawn.</summary>
    internal sealed record Reading(int Runs, IReadOnlyList<string> Found);
}
