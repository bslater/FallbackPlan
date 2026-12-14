using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether every target a pointer can act on is large enough to hit, or far
/// enough from the others not to be missed for one of them (WCAG 2.2 success
/// criterion 2.5.8), judged from where the browser lays each one out.
/// </summary>
/// <remarks>
/// A target is a control, a link with somewhere to go, or an element that
/// names an action the console runs when it is clicked. One at least 24 by 24
/// CSS pixels passes. One smaller passes by its spacing: a circle 24 pixels
/// across, centred on it, touches no other target and no other small target's
/// circle. A link or button that sits in a line of words passes as the
/// criterion's inline exception has it, since the words' line sets its height;
/// marks between targets, such as the separators of a path, are not words, and
/// a field, or a target a flex or grid container lays out, is not part of the
/// line beside it, whatever words are there. Such a link still has a circle
/// another small target must keep clear of. A target inside another is judged
/// against the rest, not against the one that holds it. A
/// target hidden only by its visibility is judged too, since it takes its
/// place when a pointer reveals it. A disabled control is not a target, and
/// one behind an open modal dialog is not judged, since nothing reaches it
/// until the dialog closes.
/// </remarks>
internal static class TargetSize
{
    /// <summary>The least width and height a target passes by.</summary>
    public const double Least = 24;

    private const string Script =
        "least => {\n" + PageColour.Functions +
        """
          const found = [];
          const targets = "button, input:not([type=hidden]), select, textarea, summary, a[href], [data-action]";
          const label = element => (element.getAttribute("aria-label") || element.textContent || element.value || "").trim().replace(/\s+/g, " ").slice(0, 30);
          const modal = document.querySelector("dialog:modal");
          const placed = element => {
            if (!element.checkVisibility({ contentVisibilityAuto: true })) return false;
            const box = element.getBoundingClientRect();
            return box.width > 0 && box.height > 0;
          };
          const all = [...document.querySelectorAll(targets)]
            .filter(element => !(modal && !modal.contains(element)) && !element.matches(":disabled") && placed(element));
          const block = element => {
            for (let node = element.parentElement; node; node = node.parentElement) {
              const display = getComputedStyle(node).display;
              if (!display.startsWith("inline") && display !== "contents") return node;
            }
            return document.body;
          };
          const inline = (element, box) => {
            if (element.matches("input, select, textarea") || !getComputedStyle(element).display.startsWith("inline")) return false;
            const walker = document.createTreeWalker(block(element), NodeFilter.SHOW_TEXT);
            for (let text = walker.nextNode(); text; text = walker.nextNode()) {
              if (!/\p{L}{2}/u.test(text.data)) continue;
              if (all.some(target => target.contains(text))) continue;
              const range = document.createRange();
              range.selectNodeContents(text);
              for (const line of range.getClientRects()) {
                if (line.bottom > box.top + 1 && line.top < box.bottom - 1) return true;
              }
            }
            return false;
          };
          const centre = box => ({ x: box.left + box.width / 2, y: box.top + box.height / 2 });
          const toBox = (point, box) => Math.hypot(
            Math.max(box.left - point.x, 0, point.x - box.right),
            Math.max(box.top - point.y, 0, point.y - box.bottom));
          const boxes = new Map(all.map(element => [element, element.getBoundingClientRect()]));
          const small = box => box.width < least || box.height < least;
          const radius = least / 2;
          const near = 0.01;
          for (const element of all) {
            const box = boxes.get(element);
            if (!small(box) || inline(element, box)) continue;
            const middle = centre(box);
            let nearest = null;
            let gap = Infinity;
            for (const other of all) {
              if (other === element || other.contains(element) || element.contains(other)) continue;
              const otherBox = boxes.get(other);
              const reach = small(otherBox)
                ? Math.min(toBox(middle, otherBox), Math.hypot(middle.x - centre(otherBox).x, middle.y - centre(otherBox).y) - radius)
                : toBox(middle, otherBox);
              if (reach < gap) { gap = reach; nearest = other; }
            }
            if (gap < radius - near) {
              found.push(`${box.width.toFixed(1)}×${box.height.toFixed(1)}, ${describe(nearest)} within ${Math.max(gap, 0).toFixed(1)} of its centre | ${describe(element)} | "${label(element)}"`);
            }
          }
          return found;
        }
        """;

    /// <summary>
    /// Each target on the page too small to hit that sits too close to
    /// another: its size, what is too close, where it is and what it says.
    /// </summary>
    public static async Task<IReadOnlyList<string>> TooSmallAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script, Least);
}
