namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The colour arithmetic the page-side checks share, as script that runs in
/// the page against the colours the browser computed.
/// </summary>
/// <remarks>
/// <c>behind</c> lays the backgrounds beneath an element over one another,
/// translucent ones composited down to the first opaque one, and answers
/// <see langword="null"/> where one of them is an image or a gradient, which
/// cannot be judged from colours. <c>ratio</c> is WCAG 2.2's contrast ratio of
/// two relative luminances.
/// </remarks>
internal static class PageColour
{
    public const string Functions =
        """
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
          const shown = (colour, element, back) => over({ ...colour, a: colour.a * opacity(element) }, back);
          const hex = c => "#" + [c.r, c.g, c.b].map(v => Math.round(v).toString(16).padStart(2, "0")).join("");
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
          const shownAt = element => {
            if (!element.checkVisibility({ visibilityProperty: true, contentVisibilityAuto: true, opacityProperty: true })) return false;
            const box = element.getBoundingClientRect();
            return box.width > 1 && box.height > 1;
          };
        """;
}
