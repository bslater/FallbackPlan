using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What the console's own styles show or hide under a pointer or focus:
/// WCAG 2.2's content on hover or focus (1.4.13).
/// </summary>
/// <remarks>
/// A tooltip a browser draws for a title is the browser's, and outside the
/// rule. What the console's styles draw is the console's: a rule that only
/// recolours what is under the pointer shows nothing new, but one that sets
/// whether or where something is drawn, its size, what it holds or an
/// animation does.
/// Every such rule the page's style sheets hold is listed, by selector, so
/// that each one is a reveal a test holds to the rule.
/// </remarks>
internal static class ContentOnHover
{
    private const string Script =
        """
        () => {
          const showOrHide = new Set([
            "display", "visibility", "opacity", "content",
            "position", "top", "right", "bottom", "left", "z-index",
            "transform", "translate", "scale", "rotate", "clip", "clip-path",
            "width", "height", "min-width", "min-height", "max-width", "max-height",
            "overflow-x", "overflow-y", "animation-name",
          ]);
          const under = /:(hover|focus|focus-within|focus-visible)(?![\w-])/;
          const found = [];
          const visit = rules => {
            for (const rule of rules) {
              if (rule instanceof CSSStyleRule
                  && [...rule.style].some(property => showOrHide.has(property))) {
                for (const selector of rule.selectorText.split(",")) {
                  if (under.test(selector)) found.push(selector.trim().replace(/\s+/g, " "));
                }
              }
              if (rule.cssRules) visit(rule.cssRules);
            }
          };
          for (const sheet of document.styleSheets) visit(sheet.cssRules);
          return found;
        }
        """;

    /// <summary>
    /// The selector of each rule in the page's style sheets that shows,
    /// hides, moves or sizes something under a pointer or focus.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RevealingRulesAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);
}
