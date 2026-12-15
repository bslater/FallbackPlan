using System.Text.Json;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether focusing a control, or changing what it holds, changes the
/// context a person is in: WCAG 2.2's on focus (3.2.1) and on input (3.2.2).
/// </summary>
/// <remarks>
/// The context is the address, whether a dialog is open and which screen of
/// it shows, the section of a set's settings on show, the gate standing over
/// the console and its heading, and where focus is. A control is focused as
/// a keyboard would reach it and then changed as a keyboard changes it: a
/// box by Space, a choice or a list by an arrow, a field by a character
/// typed or a step of its own arrows. Each change is undone the same way
/// before the next control is tried, and after a change found to move focus
/// too, so that one finding does not leave a state the next would trip on.
/// Focus may go to a control drawn again in the place of the one changed, so
/// long as it is the same control, and to another choice of the same group
/// where an arrow moves among a group's choices. Only what is shown is
/// judged, so each state a person can reach has to be visited. The first
/// change found in a state is answered, as the state it leaves is no longer
/// the one asked about.
/// </remarks>
internal static class ContextChange
{
    private const string Context =
        """
        () => {
          const shown = id => { const element = document.getElementById(id); return element && !element.hidden ? element : null; };
          const dialog = document.getElementById("dialog");
          const gate = ["gate", "setup", "signin"].map(shown).find(Boolean);
          return [
            location.hash,
            dialog.open ? "dialog: " + (dialog.querySelector("h1, h2, h3")?.textContent.trim() ?? "") : "no dialog",
            "section: " + (document.querySelector("#set-editor")?.dataset.section ?? ""),
            gate ? gate.id + ": " + (gate.querySelector("h1, h2")?.textContent.trim() ?? "") : "no gate",
          ].join(" | ");
        }
        """;

    private const string Candidates =
        """
        (kind, within) => {
          const dialog = document.getElementById("dialog");
          const gate = ["gate", "setup", "signin"].map(id => document.getElementById(id)).find(element => element && !element.hidden);
          const scope = within ? document.querySelector(within) : dialog.open ? dialog : gate ?? document.getElementById("app");
          const selector = kind === "focus"
            ? "a[href], button, select, textarea, input, [tabindex]:not([tabindex='-1'])"
            : "select, textarea, input";
          return [...scope.querySelectorAll(selector)].filter(element =>
            element.type !== "hidden" && !element.disabled && !element.closest("[inert]")
            && (kind === "focus" || (!element.readOnly && !["file", "button", "submit", "reset", "image"].includes(element.type)))
            && element.checkVisibility({ visibilityProperty: true }));
        }
        """;

    private const string Identity =
        """
        element => {
          if (!element || element === document.body || element === document.documentElement) return "nothing";
          const kept = [...element.attributes]
            .filter(attribute => attribute.name.startsWith("data-") || attribute.name === "name"
              || (attribute.name === "value" && element.type === "radio"))
            .map(attribute => `[${attribute.name}="${attribute.value}"]`).join("");
          return element.tagName.toLowerCase() + (element.id ? "#" + element.id : "") + kept;
        }
        """;

    /// <summary>
    /// Focuses each control the state shows, then changes each one that holds
    /// a value, and answers the first time the context changed or focus left.
    /// </summary>
    /// <param name="page">The page, in the state to judge.</param>
    /// <param name="within">
    /// A selector for the part of the page to judge; by default the open
    /// dialog, else the gate standing over the console, else the console.
    /// </param>
    public static async Task<IReadOnlyList<string>> FindAsync(IPage page, string? within = null)
    {
        var before = await page.EvaluateAsync<string>(Context);

        var focusable = await page.EvaluateAsync<int>($"([kind, within]) => ({Candidates})(kind, within).length", new object?[] { "focus", within });
        for (var index = 0; index < focusable; index++)
        {
            var name = await page.EvaluateAsync<string?>(
                $"([kind, within, index]) => {{ const element = ({Candidates})(kind, within)[index]; if (!element) return null; element.focus(); return ({Identity})(element); }}",
                new object?[] { "focus", within, index });
            if (name is null)
            {
                break;
            }

            await SettleAsync(page);
            var after = await page.EvaluateAsync<string>(Context);
            var focused = await page.EvaluateAsync<string>($"() => ({Identity})(document.activeElement)");
            if (after != before)
            {
                return [$"focusing {name}: {before} => {after}; focus on {focused}"];
            }

            if (focused != name)
            {
                return [$"focusing {name}: focus on {focused}"];
            }
        }

        var changeable = await page.EvaluateAsync<int>($"([kind, within]) => ({Candidates})(kind, within).length", new object?[] { "input", within });
        for (var index = 0; index < changeable; index++)
        {
            var control = await FocusAsync(page, within, index);
            if (control is null)
            {
                break;
            }

            var (change, undo) = Keys(control);
            await page.Keyboard.PressAsync(change);
            await SettleAsync(page);
            var after = await page.EvaluateAsync<string>(Context);
            var focused = await page.EvaluateAsync<string>($"() => ({Identity})(document.activeElement)");
            var stayed = control.Type == "radio"
                ? focused.StartsWith("input", StringComparison.Ordinal) && focused.Contains($"[name=\"{control.Group}\"]", StringComparison.Ordinal)
                : focused == control.Name;
            if (after != before)
            {
                return [$"changing {control.Name} by {change}: {before} => {after}; focus on {focused}"];
            }

            if (!stayed)
            {
                if (await FocusAsync(page, within, index) is not null)
                {
                    await page.Keyboard.PressAsync(undo);
                    await SettleAsync(page);
                }

                return [$"changing {control.Name} by {change}: focus on {focused}"];
            }

            await page.Keyboard.PressAsync(undo);
            await SettleAsync(page);
        }

        return [];
    }

    private static async Task<Control?> FocusAsync(IPage page, string? within, int index)
    {
        var described = await page.EvaluateAsync<string?>(
            $$"""
            ([kind, within, index]) => {
              const element = ({{Candidates}})(kind, within)[index];
              if (!element) return null;
              element.focus();
              return JSON.stringify({
                name: ({{Identity}})(element),
                tag: element.tagName.toLowerCase(),
                type: element.type ?? "",
                group: element.name ?? "",
                last: element.tagName === "SELECT" ? element.selectedIndex >= element.options.length - 1 : false,
              });
            }
            """,
            new object?[] { "input", within, index });
        return described is null ? null : JsonSerializer.Deserialize<Control>(described, Json);
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static (string Change, string Undo) Keys(Control control) => control switch
    {
        { Type: "checkbox" } => ("Space", "Space"),
        { Type: "radio" } => ("ArrowDown", "ArrowUp"),
        { Tag: "select", Last: false } => ("ArrowDown", "ArrowUp"),
        { Tag: "select" } => ("ArrowUp", "ArrowDown"),
        { Type: "number" or "time" or "date" or "datetime-local" or "month" or "week" } => ("ArrowUp", "ArrowDown"),
        _ => ("7", "Backspace"),
    };

    private static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("() => !document.querySelector('.busy')");
        await page.WaitForTimeoutAsync(150);
    }

    private sealed record Control(string Name, string Tag, string Type, string Group, bool Last);
}
