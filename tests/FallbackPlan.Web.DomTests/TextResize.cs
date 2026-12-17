using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The console with its text at twice its size and nothing else changed, as
/// a browser set to enlarge only text draws it: WCAG 2.2's resize text (1.4.4).
/// </summary>
/// <remarks>
/// Chromium enlarges only the whole page, which the reflow rule already
/// judges, so the text is enlarged here instead. Every size the console's
/// style sheets give in pixels is doubled, and sizes given relative to those
/// follow. A form control whose size the console never sets keeps the
/// browser's own, which a browser enlarging text would double too, so it is
/// given twice that. Nothing else changes: widths, heights, gaps and line
/// heights given in pixels stay as they are, as they would in such a browser.
/// </remarks>
internal static class TextResize
{
    /// <summary>The size a browser gives a form control whose size the page never sets.</summary>
    private const double ControlDefault = 13.333;

    private const string Apply =
        """
        controlDefault => {
          let doubled = 0;
          const visit = rules => {
            for (const rule of rules) {
              if (rule instanceof CSSStyleRule) {
                const size = /^([\d.]+)px$/.exec(rule.style.getPropertyValue("font-size").trim());
                if (size) {
                  rule.style.setProperty("font-size", `${2 * parseFloat(size[1])}px`, rule.style.getPropertyPriority("font-size"));
                  doubled++;
                }
              }
              if (rule.cssRules) visit(rule.cssRules);
            }
          };
          for (const sheet of document.styleSheets) visit(sheet.cssRules);
          const sheet = new CSSStyleSheet();
          sheet.replaceSync(`:where(button, input, select, textarea) { font-size: ${2 * controlDefault}px; }`);
          document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
          return doubled;
        }
        """;

    /// <summary>
    /// The size of every element that shows words of its own, by a mark set
    /// on it, so the same elements can be measured again. The page counts the
    /// marks it has given, so an element drawn since the last measuring takes
    /// a mark no element has held.
    /// </summary>
    private const string Sizes =
        """
        () => {
          const sizes = {};
          window.sizedMarks ??= 0;
          for (const element of document.querySelectorAll("body *")) {
            if (!element.checkVisibility()) continue;
            const words = [...element.childNodes].some(node => node.nodeType === Node.TEXT_NODE && node.data.trim())
              || element.matches("button, input, select, textarea");
            if (!words) continue;
            element.dataset.sized ??= String(window.sizedMarks++);
            sizes[element.dataset.sized] = {
              size: parseFloat(getComputedStyle(element).fontSize),
              said: `${element.tagName.toLowerCase()} "${(element.textContent || element.value || "").trim().replace(/\s+/g, " ").slice(0, 30)}"`,
            };
          }
          return JSON.stringify(sizes);
        }
        """;

    /// <summary>Doubles the size of the page's text, and only its text; answers how many sizes it doubled.</summary>
    public static Task<int> ApplyAsync(IPage page) => page.EvaluateAsync<int>(Apply, ControlDefault);

    /// <summary>The size of each element showing words, keyed by a mark the page keeps on it.</summary>
    public static async Task<IReadOnlyDictionary<string, (double Size, string Said)>> SizesAsync(IPage page)
    {
        var json = await page.EvaluateAsync<string>(Sizes);
        using var read = System.Text.Json.JsonDocument.Parse(json);
        return read.RootElement.EnumerateObject().ToDictionary(
            entry => entry.Name,
            entry => (entry.Value.GetProperty("size").GetDouble(), entry.Value.GetProperty("said").GetString() ?? ""));
    }
}
