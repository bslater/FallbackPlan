using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether everything a click does on a page, a keyboard can do too (WCAG 2.2
/// success criterion 2.1.1), judged against the way the console wires its
/// clicks.
/// </summary>
/// <remarks>
/// The console acts on a click through one listener on the document, which
/// runs the action an element names in <c>data-action</c>, or that a row
/// names in <c>data-action-row</c>. So every element that names an action has
/// to be a control a keyboard reaches: a button, a field, a summary or a link
/// with somewhere to go, not disabled and not taken out of the tab order. A
/// row cannot take focus as a row, so it has to hold such a control that does
/// what the row does, with the same data. A control hidden until something
/// changes around it is reached only if focus on the control beside it is that
/// change; one shown only to a pointer that hovers is reported. A control
/// behind an open modal dialog is not judged, since nothing reaches it until
/// the dialog closes.
/// </remarks>
internal static class KeyboardReach
{
    private const string Script =
        "() => {\n" + PageColour.Functions +
        """
          const found = [];
          const controls = "button, input, select, textarea, summary, a[href]";
          const reaches = element => element.matches(controls) && !element.matches(":disabled") && element.tabIndex >= 0;
          const label = element => (element.getAttribute("aria-label") || element.textContent || "").trim().replace(/\s+/g, " ").slice(0, 30);
          const placed = element => element.checkVisibility({ contentVisibilityAuto: true });
          const modal = document.querySelector("dialog:modal");
          const before = document.activeElement;
          for (const element of document.querySelectorAll("[data-action]")) {
            if (modal && !modal.contains(element)) continue;
            if (!placed(element) || element.matches(":disabled")) continue;
            const where = `${describe(element)} | "${label(element)}"`;
            if (!reaches(element)) { found.push(`no keyboard reaches it | ${where}`); continue; }
            if (getComputedStyle(element).visibility !== "hidden") continue;
            let revealed = false;
            for (let node = element.parentElement, depth = 0; node && depth < 4; node = node.parentElement, depth++) {
              const beside = [...node.querySelectorAll(controls)]
                .find(other => other !== element && reaches(other) && placed(other) && getComputedStyle(other).visibility !== "hidden");
              if (!beside) continue;
              beside.focus();
              revealed = getComputedStyle(element).visibility !== "hidden";
              beside.blur();
              break;
            }
            if (!revealed) found.push(`shown only to a pointer | ${where}`);
          }
          for (const row of document.querySelectorAll("[data-action-row]")) {
            if (modal && !modal.contains(row)) continue;
            if (!placed(row)) continue;
            const action = row.dataset.actionRow;
            const data = Object.entries(row.dataset).filter(([key]) => key !== "actionRow");
            const control = [...row.querySelectorAll("[data-action]")]
              .find(inner => inner.dataset.action === action && reaches(inner) && data.every(([key, value]) => inner.dataset[key] === value));
            if (!control) found.push(`acts only on a click | ${describe(row)} | "${label(row)}"`);
          }
          if (before && before !== document.body) before.focus();
          return found;
        }
        """;

    /// <summary>
    /// Each element the page acts on when clicked that a keyboard cannot
    /// reach: why, where it is and what it says.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnreachedAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);

    /// <summary>
    /// Moves focus by Tab, as a keyboard does, until it is on
    /// <paramref name="target"/>, and fails if it never gets there.
    /// </summary>
    public static async Task TabToAsync(IPage page, ILocator target, int mostSteps = 200)
    {
        for (var step = 0; step < mostSteps; step++)
        {
            await page.Keyboard.PressAsync("Tab");
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                return;
            }
        }

        Assert.Fail($"Tab did not reach {target} within {mostSteps} steps.");
    }
}
