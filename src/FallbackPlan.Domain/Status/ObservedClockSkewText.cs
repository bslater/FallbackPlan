using System.Globalization;
using FallbackPlan.Domain.Resources;

namespace FallbackPlan.Domain.Status;

/// <summary>
/// How a text listing says a snapshot's observed clock skew (NFR-TIME-002,
/// ADR-0077): one token, rendered by one routine so the CLI and the
/// standalone recovery tool print the same words for the same manifest.
/// </summary>
/// <remarks>
/// <para>
/// It lives here because the recovery tool's dependency closure reaches
/// Domain and never the CLI (architecture 11 §2).
/// </para>
/// <para>
/// Relative to the peer, never "slow" or "fast": two clocks disagreeing do
/// not say which is wrong. Under two seconds is in step, the reading's own
/// uncertainty being half a round trip; from five minutes the direction is
/// shouted, where this machine's stamps stop being fit to compare with
/// another's.
/// </para>
/// </remarks>
public static class ObservedClockSkewText
{
    /// <summary>
    /// The token for one reading, such as <c>clock:in-step</c>,
    /// <c>clock:4m12s-behind</c> or <c>clock:3h-BEHIND</c>.
    /// </summary>
    /// <param name="observedClockSkewMs">
    /// The peer's clock minus the capturing machine's, in milliseconds, or
    /// null where the capture recorded no reading.
    /// </param>
    /// <returns>The token, or null where there is no reading, which a listing shows by printing nothing.</returns>
    public static string? Token(long? observedClockSkewMs)
    {
        if (observedClockSkewMs is not { } skew)
        {
            return null;
        }

        // Unchecked on purpose: the magnitude of long.MinValue is 2^63, which
        // negation wraps back to and the cast then reads correctly.
        var magnitude = unchecked((ulong)(skew < 0 ? -skew : skew));
        if (magnitude < 2_000)
        {
            return Strings.ObservedClockSkewText_InStep;
        }

        var span = Span(magnitude / 1_000);
        return (skew > 0, magnitude >= 300_000) switch
        {
            (true, false) => Strings.FormatObservedClockSkewText_Behind(span),
            (false, false) => Strings.FormatObservedClockSkewText_Ahead(span),
            (true, true) => Strings.FormatObservedClockSkewText_FarBehind(span),
            (false, true) => Strings.FormatObservedClockSkewText_FarAhead(span),
        };

        // The two largest units, as a person would say it: 4m12s, 2h5m, 1d2h.
        static string Span(ulong seconds)
        {
            var (days, hours, minutes, rest) = (seconds / 86_400, seconds / 3_600 % 24, seconds / 60 % 60, seconds % 60);
            return days > 0 ? (hours > 0 ? Strings.FormatObservedClockSkewText_DaysHours(N(days), N(hours)) : Strings.FormatObservedClockSkewText_Days(N(days)))
                : hours > 0 ? (minutes > 0 ? Strings.FormatObservedClockSkewText_HoursMinutes(N(hours), N(minutes)) : Strings.FormatObservedClockSkewText_Hours(N(hours)))
                : minutes > 0 ? (rest > 0 ? Strings.FormatObservedClockSkewText_MinutesSeconds(N(minutes), N(rest)) : Strings.FormatObservedClockSkewText_Minutes(N(minutes)))
                : Strings.FormatObservedClockSkewText_Seconds(N(rest));
        }

        // A count in a token is written alike in every culture.
        static string N(ulong count) => count.ToString(CultureInfo.InvariantCulture);
    }
}
