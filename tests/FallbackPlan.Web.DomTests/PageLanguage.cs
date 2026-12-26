using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// The language a part of the console is read in: the one its nearest
/// element that says a language says (WCAG 3.1.2), which is the page's own
/// where no part around it says one. A part said in the page's language
/// carries no mark of its own, and a part in another names it (ADR-0237
/// Amendment 26).
/// </summary>
internal static class PageLanguage
{
    /// <summary>
    /// The page's language where the first element <paramref name="part"/>
    /// finds takes it, or else the language marked nearest it with the element
    /// that marks it, so a part marked again with the page's own language
    /// reads as marked.
    /// </summary>
    public static async Task<string> OfAsync(ILocator part)
    {
        // A locator finds its element and reads it in two steps, and a part
        // the console draws again between them is read as an element already
        // taken from the page, which no language reaches. Such a read says
        // nothing of the part, so it is taken again from the part now drawn.
        for (var attempt = 1; ; attempt++)
        {
            var said = await part.EvaluateAsync<string?>("""
                el => {
                  if (!el.isConnected) return null;
                  const at = el.closest('[lang]');
                  if (at === null) return '';
                  if (at === document.documentElement) return at.lang;
                  return `${at.getAttribute('lang')} (marked on ${at.tagName.toLowerCase()}${at.id ? '#' + at.id : ''})`;
                }
                """);
            if (said is not null || attempt == RedrawnReads) return said ?? "";
        }
    }

    /// <summary>
    /// How many reads of a part drawn again under them are taken before the
    /// last is given as it is.
    /// </summary>
    private const int RedrawnReads = 50;

    /// <summary>The language the page itself is declared in.</summary>
    public static Task<string> OfPageAsync(IPage page) =>
        page.EvaluateAsync<string>("() => document.documentElement.lang");
}
