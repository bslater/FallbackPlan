using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether where a person is in the console is said as well as shown: WCAG
/// 2.2's name, role, value (4.1.2) for the state of being current, and info
/// and relationships (1.3.1) for what the look alone conveys.
/// </summary>
/// <remarks>
/// The console shows a person's place in a list by a mark its stylesheet
/// draws: the section on show in the nav, and the step a wizard is at. A
/// screen reader hears that place only from <c>aria-current</c>, so each item
/// drawn as current has to carry it, with the kind of place it is, and no
/// other item may. Only what is shown is judged, and behind an open modal
/// dialog nothing is.
/// </remarks>
internal static class CurrentPlace
{
    /// <summary>
    /// Each list the console shows a place in: where its items are, which of
    /// them it judges, the class that draws the place, and the kind of place
    /// that class stands for.
    /// </summary>
    private static readonly string[][] Lists =
    [
        ["#nav", "a", "active", "page"],
        [".rst-steps", ".rst-step", "now", "step"],
    ];

    /// <summary>
    /// Each item drawn as a person's place that does not say so, says it as
    /// another kind of place, or says it while not drawn so.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnsaidAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(
            """
            lists => {
              const found = [];
              const scope = document.querySelector("dialog:modal") ?? document;
              for (const [list, item, mark, kind] of lists) {
                for (const holder of scope.querySelectorAll(list)) {
                  if (holder.getClientRects().length === 0 || holder.closest("[aria-hidden='true'], [inert]")) continue;
                  for (const entry of holder.querySelectorAll(item)) {
                    const shown = entry.classList.contains(mark);
                    const value = entry.getAttribute("aria-current");
                    const said = value !== null && value !== "false";
                    const words = `${list} "${entry.textContent.trim().replace(/\s+/g, " ")}"`;
                    if (shown && !said) found.push(`shown as the place but not said | ${words}`);
                    else if (shown && value !== kind) found.push(`said as ${value} where ${kind} is meant | ${words}`);
                    else if (!shown && said) found.push(`said as the place but not shown | ${words}`);
                  }
                }
              }
              return found;
            }
            """,
            Lists);
}
