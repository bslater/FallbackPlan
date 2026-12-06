using System.Globalization;
using Bodu;

namespace FallbackPlan.Application;

/// <summary>
/// An amount of space a person sets aside in the configuration file, such as
/// the write-behind room (ADR-0196 Amendment 9). The grammar is a whole number
/// and a binary unit: <c>0 B</c>, <c>512 KiB</c>, <c>256 MiB</c>, <c>2 GiB</c>
/// or <c>1 TiB</c>.
/// </summary>
/// <remarks>
/// Strict, with the defect named, for the reason <see cref="ByteRate"/> is:
/// a decimal unit read as a binary one is up to ten percent off at TiB, so
/// one is refused with the binary unit named rather than guessed. Zero is a
/// size: a room of nothing is how a person asks for none.
/// </remarks>
public sealed class ByteSize
{
    private ByteSize(long bytes) => Bytes = bytes;

    /// <summary>The configured text, trimmed, for display and round-tripping.</summary>
    public required string Text { get; init; }

    /// <summary>The size in bytes.</summary>
    public long Bytes { get; }

    /// <summary>Parses a size; strict, with the defect named.</summary>
    /// <param name="text">The size text, e.g. <c>2 GiB</c>.</param>
    /// <param name="size">The parsed size, on success.</param>
    /// <param name="defect">What was wrong with the text, on failure.</param>
    /// <returns>Whether the text is a size.</returns>
    public static bool TryParse(string text, out ByteSize? size, out string? defect)
    {
        ThrowHelper.ThrowIfNull(text);
        size = null;
        defect = null;

        var trimmed = text.Trim();
        var digits = 0;
        while (digits < trimmed.Length && char.IsAsciiDigit(trimmed[digits]))
        {
            digits++;
        }

        if (digits == 0)
        {
            defect = Grammar(text);
            return false;
        }

        var unit = trimmed[digits..].Trim();
        var multiplier = unit switch
        {
            "B" => 1L,
            "KiB" => 1L << 10,
            "MiB" => 1L << 20,
            "GiB" => 1L << 30,
            "TiB" => 1L << 40,
            _ => 0L,
        };
        if (multiplier == 0)
        {
            defect = unit is "kB" or "KB" or "MB" or "GB" or "TB"
                ? $"'{text}': write a binary unit — KiB, MiB, GiB or TiB. A decimal one is refused rather than guessed, "
                    + "because the two readings of the same text differ by up to ten percent."
                : Grammar(text);
            return false;
        }

        if (!long.TryParse(trimmed[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count > long.MaxValue / multiplier)
        {
            defect = $"'{text}': too large a size to represent.";
            return false;
        }

        size = new ByteSize(count * multiplier) { Text = trimmed };
        return true;
    }

    private static string Grammar(string text) =>
        $"'{text}': a size is a whole number and a unit — B, KiB, MiB, GiB or TiB, as in '2 GiB'.";
}
