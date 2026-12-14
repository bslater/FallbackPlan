using FallbackPlan.Agent;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// Holds this flow's captures to one day, for a test whose premise is that a
/// daily retention takes its backups, seconds apart, for one day's.
/// </summary>
/// <remarks>
/// A capture is stamped by the live clock (<c>BackupRunner.CaptureClock</c>),
/// not by the time a pass is asked to run at, and retention groups snapshots
/// by their UTC day. A test that runs across midnight UTC therefore takes its
/// backups for two days' and keeps both, and its premise that something was
/// deleted fails. Begun within an hour of midnight, captures are stamped an
/// hour early. The clock belongs to the flow that set it, so this is called
/// before the runtime starts.
/// </remarks>
internal static class CaptureDay
{
    private static readonly TimeSpan Margin = TimeSpan.FromHours(1);

    /// <summary>Stamps this flow's captures so that those within the next hour fall on one UTC day.</summary>
    /// <param name="clock">The live clock; a test of this helper gives another.</param>
    public static void HoldToOneDay(Func<DateTimeOffset>? clock = null)
    {
        var now = clock ?? (static () => DateTimeOffset.UtcNow);
        var started = now().UtcDateTime;
        var shift = started.Date.AddDays(1) - started < Margin ? -Margin : TimeSpan.Zero;
        BackupRunner.CaptureClock = () => (ulong)(now() + shift).ToUnixTimeMilliseconds();
    }
}
