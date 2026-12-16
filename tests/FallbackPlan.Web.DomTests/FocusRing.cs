using System.Globalization;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether the focus ring of each control the keyboard reaches in a part
/// that scrolls is drawn whole, or cut away by that part or by any part
/// between it and the control that clips what it holds.
/// </summary>
/// <remarks>
/// A focus ring is drawn outside its control's box, so a part that clips
/// cuts away whatever of the ring passes its edge. A control Tab scrolls
/// into view stops at the edge of the part that scrolls, and its ring there
/// is the one at risk.
/// </remarks>
internal static class FocusRing
{
    /// <summary>
    /// For the focused control, when it is within what the selector names: a
    /// name for it, a bar, and the room its focus ring has inside every
    /// ancestor that clips it, up to and taking in what the selector names,
    /// in pixels. Negative is how much of the ring is cut away. Null when
    /// focus is anywhere else. A ring the browser draws itself
    /// (<c>auto</c>) is taken as two pixels wide.
    /// </summary>
    private const string SpareScript =
        """
        scope => {
          const control = document.activeElement;
          const body = document.querySelector(scope);
          if (!control || !body || !body.contains(control)) return null;
          const style = getComputedStyle(control);
          const width = style.outlineStyle === "none" ? 0
            : style.outlineStyle === "auto" ? Math.max(2, parseFloat(style.outlineWidth) || 0)
            : parseFloat(style.outlineWidth) || 0;
          const reach = width === 0 ? 0 : width + (parseFloat(style.outlineOffset) || 0);
          const box = control.getBoundingClientRect();
          let spare = Number.MAX_VALUE;
          for (let clip = control.parentElement; clip; clip = clip.parentElement) {
            const clipStyle = getComputedStyle(clip);
            if (clipStyle.overflowX !== "visible" || clipStyle.overflowY !== "visible") {
              const outer = clip.getBoundingClientRect();
              const left = outer.left + clip.clientLeft;
              const top = outer.top + clip.clientTop;
              spare = Math.min(
                spare,
                box.left - reach - left,
                left + clip.clientWidth - (box.right + reach),
                box.top - reach - top,
                top + clip.clientHeight - (box.bottom + reach));
            }
            if (clip === body) break;
          }
          const name = control.id || control.dataset.action || control.dataset.destCheck
            || control.dataset.markPath || control.dataset.rstMark || control.name
            || control.outerHTML.slice(0, 60);
          return `${name}|${spare}`;
        }
        """;

    /// <summary>
    /// Presses Tab until a control within what <paramref name="scope"/>
    /// names comes round again, adding each control reached there to
    /// <paramref name="reached"/> and each whose ring is cut away to
    /// <paramref name="clipped"/>, both after <paramref name="key"/>.
    /// </summary>
    /// <remarks>
    /// Tab is what draws a keyboard's focus ring on every kind of control,
    /// and a modal dialog's Tab order cycles, so the walk ends where it
    /// began.
    /// </remarks>
    internal static async Task WalkAsync(
        IPage page, string scope, string key, List<string> reached, List<string> clipped, int mostPresses = 60)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var press = 0; press < mostPresses; press++)
        {
            await page.Keyboard.PressAsync("Tab");
            var ring = await page.EvaluateAsync<string?>(SpareScript, scope);
            if (ring is null)
            {
                continue;
            }

            var bar = ring.LastIndexOf('|');
            var control = ring[..bar];
            var spare = double.Parse(ring[(bar + 1)..], CultureInfo.InvariantCulture);
            if (!seen.Add(control))
            {
                return;
            }

            reached.Add($"{key}: {control}");
            if (spare < -0.5)
            {
                clipped.Add($"{key}: {control} loses {-spare:0.#} px of its ring");
            }
        }

        clipped.Add($"{key}: Tab had not come round again after {mostPresses} presses");
    }
}
