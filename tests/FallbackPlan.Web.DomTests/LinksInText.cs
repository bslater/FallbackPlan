using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a link set among words can be told from them by more than its
/// colour: WCAG 2.2's use of colour (1.4.1) for the links the console shows.
/// </summary>
/// <remarks>
/// A link that differs from the words around it only in colour is lost to a
/// person who cannot tell those colours apart, and to one who sees no colour
/// at all. A link is an anchor with an address, anything given the link
/// role, or a button the console draws as a link. It is among words when
/// letters or digits it does not hold share its line: the inline content of
/// the nearest box around it that is not itself inline, short of anything
/// in that box that is a box of its own. A link that stands alone, as a
/// flex or grid item, a cell to itself or a line to itself, is told by where
/// it stands, and so is one beside only punctuation and other links, as a
/// crumb is. One
/// among words must be marked as it is drawn by something besides colour:
/// an underline on it or on an inline box it sits in, a line along its
/// foot, or a weight or slant its words do not have. A mark that comes only
/// with a pointer over it does not count, since a keyboard or touch brings
/// none. What lies behind an open modal dialog is not judged, and only what
/// is shown is, so each state a person can reach has to be visited.
/// </remarks>
internal static class LinksInText
{
    private const string Script =
        "() => {\n" + PageColour.Functions +
        """
          const modal = document.querySelector("dialog:modal");
          const linkLike = "a[href], [role=link], .link-button";
          const links = [...document.querySelectorAll(linkLike)]
            .filter(link => !(modal && !modal.contains(link)) && shownAt(link));
          const inline = node => getComputedStyle(node).display === "inline";
          const wordy = /[\p{L}\p{N}]/u;
          const container = link => {
            let node = link;
            while (node.parentElement && inline(node)) node = node.parentElement;
            return node === link ? link.parentElement : node;
          };
          const amongWords = link => {
            if (!inline(link) && getComputedStyle(link).display !== "inline-block") return false;
            const box = container(link);
            if (!box || /flex|grid/.test(getComputedStyle(box).display)) return false;
            const walker = document.createTreeWalker(box, NodeFilter.SHOW_TEXT);
            for (let text = walker.nextNode(); text; text = walker.nextNode()) {
              if (text.parentElement.closest(linkLike) || !wordy.test(text.data)) continue;
              let sharesLine = true;
              for (let node = text.parentElement; node && node !== box; node = node.parentElement) {
                if (!inline(node) || !shownAt(node)) { sharesLine = false; break; }
              }
              if (sharesLine) return true;
            }
            return false;
          };
          const marked = link => {
            const box = container(link);
            for (let node = link; node && node !== box; node = node.parentElement) {
              const style = getComputedStyle(node);
              if (style.textDecorationLine.includes("underline") && style.textDecorationStyle !== "none") return true;
            }
            const style = getComputedStyle(link);
            if (parseFloat(style.borderBottomWidth) > 0 && style.borderBottomStyle !== "none") return true;
            const around = getComputedStyle(box);
            if (Math.abs(parseFloat(style.fontWeight) - parseFloat(around.fontWeight)) >= 300) return true;
            return style.fontStyle !== around.fontStyle;
          };
          return links
            .filter(link => amongWords(link) && !marked(link))
            .map(link => `told by colour alone | ${describe(link)} | "${link.textContent.trim().replace(/\s+/g, " ").slice(0, 40)}" in "${container(link).textContent.trim().replace(/\s+/g, " ").slice(0, 60)}"`);
        }
        """;

    /// <summary>
    /// Each link shown among words that nothing but its colour tells from
    /// them, with where it is and the words it stands in.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnmarkedAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);
}
