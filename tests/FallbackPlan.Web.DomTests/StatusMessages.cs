using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether what the console says in answer to a person reaches them without
/// their looking for it (WCAG 2.2 success criterion 4.1.3): a message written
/// into the page, where focus does not go, has to sit in a live region, which
/// a screen reader announces as its content changes.
/// </summary>
/// <remarks>
/// A live region is announced only when content changes inside one the
/// browser already knew. One written into the page together with its message
/// is, to a screen reader, part of the page appearing rather than a change,
/// and is commonly not announced at all. So the live regions on the page are
/// taken note of before the action, and the message must land inside one of
/// those. A region whose politeness is off, or that is hidden from assistive
/// technology, does not count.
/// </remarks>
internal static class StatusMessages
{
    private const string Live =
        """
        const live = element => {
          const role = element.getAttribute("role");
          const politeness = element.getAttribute("aria-live");
          return (politeness !== null && politeness !== "off") || role === "status" || role === "alert" || role === "log";
        };
        """;

    /// <summary>
    /// Takes note of every live region on the page as it stands, and from
    /// here counts each change made inside a live region.
    /// </summary>
    public static Task WatchAsync(IPage page) => page.EvaluateAsync(
        "() => {\n" + Live +
        """
          window.__liveBefore = new WeakSet([...document.querySelectorAll("*")].filter(live));
          window.__liveWrites?.disconnect();
          window.__liveWritten = new Map();
          window.__liveWrites = new MutationObserver(changes => {
            for (const change of changes) {
              let node = change.target.nodeType === Node.ELEMENT_NODE ? change.target : change.target.parentElement;
              for (; node; node = node.parentElement) {
                if (!live(node)) continue;
                window.__liveWritten.set(node, (window.__liveWritten.get(node) ?? 0) + 1);
                break;
              }
            }
          });
          window.__liveWrites.observe(document.body, { childList: true, characterData: true, subtree: true });
        }
        """);

    /// <summary>
    /// How many changes were made since the last <see cref="WatchAsync"/>
    /// inside the live region that carries the given message, or 0 where none
    /// carries it. A screen reader announces each, so a region written again
    /// with what it already said says it again.
    /// </summary>
    public static async Task<int> WritesAsync(ILocator message) =>
        await message.EvaluateAsync<int>(
            "message => {\n" + Live +
            """
              for (let node = message; node && node !== document.body; node = node.parentElement) {
                if (live(node)) return window.__liveWritten?.get(node) ?? 0;
              }
              return 0;
            }
            """);

    /// <summary>
    /// Why the given message would not be announced, or null when it lands in
    /// a live region the page had before the last <see cref="WatchAsync"/>.
    /// </summary>
    public static async Task<string?> UnannouncedAsync(ILocator message) =>
        await message.EvaluateAsync<string?>(
            "message => {\n" + Live +
            """
              const said = `"${message.textContent.trim().replace(/\s+/g, " ").slice(0, 40)}"`;
              for (let node = message; node; node = node.parentElement) {
                if (node.getAttribute("aria-hidden") === "true") return `hidden from assistive technology | ${said}`;
              }
              for (let node = message; node && node !== document.body; node = node.parentElement) {
                if (node.getAttribute("aria-live") === "off") return `in a live region turned off | ${said}`;
                if (!live(node)) continue;
                if (!window.__liveBefore || !window.__liveBefore.has(node)) return `in a live region written with it | ${said}`;
                return null;
              }
              return `in no live region | ${said}`;
            }
            """);
}
