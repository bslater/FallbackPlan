using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether the keyboard moves through a page in the order the page reads, so
/// that someone tabbing through it meets its parts in the sequence their
/// meaning and use depend on (WCAG 2.2 success criterion 2.4.3), judged from
/// where the browser lays the page out.
/// </summary>
/// <remarks>
/// The console reads left to right and top to bottom, as its language does.
/// Each press of Tab is judged where the two controls part: at the nearest
/// element holding both, the child of it holding the control left and the
/// child holding the control reached. The move reads forward when the second
/// begins below where the first ends, or to the right of where it ends, a
/// column beside it; it reads backward when it goes up, or back to the left on
/// the same line, or lands within the part it left. Moving into a control
/// held inside the last reads forward.
/// Judging at the parting rather than control to control is what lets a
/// column on the right begin higher than the foot of the column on its left,
/// and what finds a whole group the layout has moved above controls that come
/// before it. A tabindex above zero puts a control ahead of the page's own
/// order wherever it stands, and is reported however the layout falls.
/// </remarks>
internal static class TabOrder
{
    // The path of child positions from the document's root to the control
    // left by the last press, so that a view drawn again between presses,
    // which replaces its controls with ones like them, is still found.
    private const string StepScript =
        """
        (lastPath) => {
          const near = 1;
          const name = (element) => {
            const words = (element.getAttribute("aria-label") || element.textContent || element.value || "").trim().replace(/\s+/g, " ").slice(0, 30);
            return element.tagName.toLowerCase()
              + (element.id ? "#" + element.id : "")
              + (element.dataset.action ? `[${element.dataset.action}]` : "")
              + (words ? ` "${words}"` : "");
          };
          const pathOf = (element) => {
            const path = [];
            for (let node = element; node.parentElement; node = node.parentElement) {
              path.unshift([...node.parentElement.children].indexOf(node));
            }
            return path;
          };
          const at = (path) => path.split(",").map(Number).reduce((node, index) => node?.children[index], document.documentElement);
          const now = document.activeElement;
          if (!now || now === document.body) return ["", ""];
          const path = pathOf(now).join(",");
          const before = lastPath && at(lastPath);
          if (!before || before === now || before.contains(now)) return [path, ""];
          let common = before.parentElement;
          while (!common.contains(now)) common = common.parentElement;
          const branch = (element) => {
            while (element.parentElement !== common) element = element.parentElement;
            return element;
          };
          const boxOf = (element, control) => {
            const box = element.getBoundingClientRect();
            return box.width || box.height ? box : control.getBoundingClientRect();
          };
          const from = boxOf(branch(before), before);
          const to = boxOf(branch(now), now);
          if (to.top >= from.bottom - near || to.left >= from.right - near) return [path, ""];
          const way = to.bottom <= from.top + near ? "goes up" : to.right <= from.left + near ? "goes back to the left" : "lands on what it left";
          return [path, `${name(before)} → ${name(now)}: ${way}`];
        }
        """;

    private const string AheadScript =
        """
        () => [...document.querySelectorAll("[tabindex]")]
          .filter((element) => element.tabIndex > 0)
          .map((element) => `${element.tagName.toLowerCase()}${element.id ? "#" + element.id : ""}: tabindex ${element.tabIndex} puts it ahead of the page's order`)
        """;

    /// <summary>The controls a tabindex above zero puts ahead of the page's order.</summary>
    public static async Task<IReadOnlyList<string>> AheadAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(AheadScript);

    /// <summary>
    /// Presses Tab from the start of the page, or from <paramref name="from"/>,
    /// until focus leaves the page, and returns each press that moved
    /// backward. Tab past the last control of a modal dialog leaves the page
    /// too, as it does past the page's own last control.
    /// </summary>
    public static async Task<IReadOnlyList<string>> BackwardAsync(IPage page, ILocator? from = null, int mostSteps = 400)
    {
        if (from is null)
        {
            await page.EvaluateAsync("() => { document.activeElement?.blur(); window.scrollTo(0, 0); }");
        }
        else
        {
            await from.FocusAsync();
        }

        var found = new List<string>();
        var last = from is null ? "" : (await page.EvaluateAsync<string[]>(StepScript, ""))[0];
        for (var press = 0; press < mostSteps; press++)
        {
            await page.Keyboard.PressAsync("Tab");
            var step = await page.EvaluateAsync<string[]>(StepScript, last);
            if (step[0].Length == 0)
            {
                return found;
            }

            if (step[1].Length > 0)
            {
                found.Add(step[1]);
            }

            last = step[0];
        }

        found.Add($"Tab had not left the page after {mostSteps} presses.");
        return found;
    }

    /// <summary>
    /// Presses Tab <paramref name="presses"/> times from
    /// <paramref name="from"/> and returns each press that moved backward.
    /// </summary>
    public static async Task<IReadOnlyList<string>> BackwardOverAsync(IPage page, ILocator from, int presses)
    {
        await from.FocusAsync();
        var last = (await page.EvaluateAsync<string[]>(StepScript, ""))[0];
        var found = new List<string>();
        for (var press = 0; press < presses; press++)
        {
            await page.Keyboard.PressAsync("Tab");
            var step = await page.EvaluateAsync<string[]>(StepScript, last);
            if (step[1].Length > 0)
            {
                found.Add(step[1]);
            }

            last = step[0];
        }

        return found;
    }
}
