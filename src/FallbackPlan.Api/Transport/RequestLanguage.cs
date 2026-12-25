using System.Collections.Frozen;
using System.Globalization;
using Bodu;

namespace FallbackPlan.Api.Transport;

/// <summary>
/// The language a request names for its answer (contract 1.117, ADR-0238): a
/// client's caller's UI culture, sent with each request, and the culture a
/// service answers it in.
/// </summary>
public static class RequestLanguage
{
    /// <summary>The pseudo-localised culture whose words every project's build carries (ADR-0031 Amendment 98).</summary>
    private const string PseudoCulture = "qps-ploc";

    // A culture is found in this table and never made from the wire: the
    // runtime makes, and keeps, a culture for any well-formed tag it is asked
    // for, so a client naming a new one with each request would grow the
    // service without bound.
    private static readonly Lazy<FrozenDictionary<string, CultureInfo>> Known = new(() =>
        CultureInfo.GetCultures(CultureTypes.AllCultures)
            .Select(culture => culture.Name)
            .Where(name => name.Length > 0)
            .Append(PseudoCulture)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(name => name, CultureInfo.GetCultureInfo, StringComparer.OrdinalIgnoreCase));

    /// <summary>The language a caller reading <paramref name="culture"/> names: the culture's name, and none for the invariant culture.</summary>
    /// <param name="culture">The caller's UI culture.</param>
    /// <returns>The name to send, or null.</returns>
    public static string? Of(CultureInfo culture)
    {
        ThrowHelper.ThrowIfNull(culture);
        return culture.Name.Length == 0 ? null : culture.Name;
    }

    /// <summary>
    /// The culture a service answers a request naming <paramref name="named"/>
    /// in: a culture the machine knows, or the pseudo-localised culture, by
    /// name whatever its case.
    /// </summary>
    /// <param name="named">The language the request names, or null.</param>
    /// <returns>The culture, or null where the service answers in its own.</returns>
    public static CultureInfo? Accept(string? named) =>
        named is not null && Known.Value.TryGetValue(named, out var culture) ? culture : null;
}
