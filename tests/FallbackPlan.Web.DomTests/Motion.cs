using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// What moves on the page of itself: WCAG 2.2's pause, stop, hide (2.2.2).
/// </summary>
/// <remarks>
/// Moving content that starts of itself, lasts more than five seconds and
/// sits beside other content must be one a person can stop. The console
/// draws its views again on every poll, every few seconds, and an animation
/// on what is drawn again starts again with it, so one shorter than five
/// seconds still moves for as long as the view is drawn. So a view drawn
/// without a press carries no keyframe animation at all, and no transition
/// of more than five seconds. A transition shorter than that is a change
/// settling, not content moving.
/// </remarks>
internal static class Motion
{
    private const string Script =
        """
        () => {
          const describe = element => {
            if (!element) return "(no element)";
            const classes = element.className && typeof element.className === "string"
              ? "." + element.className.trim().split(/\s+/).join(".") : "";
            const holder = element.parentElement;
            const within = holder && typeof holder.className === "string" && holder.className
              ? " in ." + holder.className.trim().split(/\s+/).join(".") : "";
            return element.tagName.toLowerCase() + classes + within;
          };
          return document.getAnimations()
            .filter(animation => {
              if (typeof CSSAnimation !== "undefined" && animation instanceof CSSAnimation) return true;
              return animation.effect.getComputedTiming().endTime > 5000;
            })
            .map(animation => `${animation.constructor.name} ${animation.animationName ?? animation.transitionProperty ?? ""} on ${describe(animation.effect.target)}`);
        }
        """;

    /// <summary>
    /// Each animation on the page that is a keyframe animation, or a
    /// transition that runs for more than five seconds, with what it moves.
    /// </summary>
    public static async Task<IReadOnlyList<string>> MovingAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(Script);
}
