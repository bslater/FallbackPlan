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
        """
        () => {
          const parse = value => {
            const match = /rgba?\(([^)]+)\)/.exec(value);
            if (!match) return null;
            const parts = match[1].split(/[\s,/]+/).filter(Boolean).map(Number);
            return { r: parts[0], g: parts[1], b: parts[2], a: parts.length > 3 ? parts[3] : 1 };
          };
          const over = (top, bottom) => {
            const a = top.a + bottom.a * (1 - top.a);
            if (a === 0) return { r: 0, g: 0, b: 0, a: 0 };
            const mix = key => (top[key] * top.a + bottom[key] * bottom.a * (1 - top.a)) / a;
            return { r: mix("r"), g: mix("g"), b: mix("b"), a };
          };
          const luminance = c => {
            const channel = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * channel(c.r) + 0.7152 * channel(c.g) + 0.0722 * channel(c.b);
          };
          const ratio = (x, y) => {
            const [hi, lo] = [luminance(x), luminance(y)].sort((p, q) => q - p);
            return (hi + 0.05) / (lo + 0.05);
          };
          const behind = element => {
            const layers = [];
            for (let node = element; node; node = node.parentElement) {
              const style = getComputedStyle(node);
              if (style.backgroundImage !== "none") return null;
              const colour = parse(style.backgroundColor);
              if (colour && colour.a > 0) {
                layers.push(colour);
                if (colour.a >= 1) break;
              }
            }
            let base = parse(getComputedStyle(document.documentElement).backgroundColor);
            if (!base || base.a < 1) base = { r: 255, g: 255, b: 255, a: 1 };
            for (let i = layers.length - 1; i >= 0; i--) base = over(layers[i], base);
            return base;
          };
          const opacity = element => {
            let product = 1;
            for (let node = element; node; node = node.parentElement) product *= parseFloat(getComputedStyle(node).opacity);
            return product;
          };
          const describe = element => {
            const at = node => node.tagName.toLowerCase()
              + (node.id ? "#" + node.id : "")
              + [...node.classList].map(name => "." + name).join("");
            const path = [];
            for (let node = element; node && node !== document.body && path.length < 4; node = node.parentElement) path.unshift(at(node));
            return path.join(" > ");
          };
          const fields = "input:not([type=checkbox]):not([type=radio]):not([type=hidden]):not([type=file]):not([type=range]):not([type=color]), select, textarea";
          const moving = new Set(document.getAnimations()
            .filter(animation => animation.playState === "running" && animation.effect && animation.effect.target)
            .map(animation => animation.effect.target));
          const settling = element => {
            for (let node = element; node; node = node.parentElement) if (moving.has(node)) return true;
            return false;
          };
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
            const shown = over({ ...colour, a: colour.a * opacity(element) }, back);
            const measured = ratio(shown, back);
            if (measured + 0.005 < need) {
              const hex = c => "#" + [c.r, c.g, c.b].map(v => Math.round(v).toString(16).padStart(2, "0")).join("");
              found.push(`${measured.toFixed(2)} < ${need} | ${hex(shown)} on ${hex(back)} | ${describe(element)} | "${sample}"`);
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
