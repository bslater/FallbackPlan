using System.Globalization;
using System.Resources;
using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// The language words are said in (ADR-0238 Amendment 2): kept beside words
/// a person reads later, so a reader in another language is told which.
/// </summary>
/// <remarks>
/// It is the language of the build's words, not the culture that was asked
/// for: a culture the build has no words for is said in English, as a resource
/// lookup falls back. Every project's build carries words for the same
/// languages (ADR-0031 Amendment 98), so this project's stand for all of them.
/// </remarks>
public static class SaidLanguage
{
    private static readonly ResourceManager Manager =
        new("FallbackPlan.Domain.Resources.Strings", typeof(SaidLanguage).Assembly);

    // The neutral words are English.
    private const string English = "en";

    /// <summary>The language words said now, under the caller's UI culture, are in.</summary>
    /// <returns>The language, by name.</returns>
    public static string Now() => Of(CultureInfo.CurrentUICulture);

    /// <summary>
    /// The language words said under <paramref name="culture"/> are in: the
    /// culture where the build carries its words, the nearest above it that
    /// does, and English where none does.
    /// </summary>
    /// <param name="culture">The UI culture the words are said under.</param>
    /// <returns>The language, by name.</returns>
    public static string Of(CultureInfo culture)
    {
        ThrowHelper.ThrowIfNull(culture);
        for (var said = culture; !said.Equals(CultureInfo.InvariantCulture); said = said.Parent)
        {
            // A manager keeps the set it fell back to under each culture it
            // fell back through. This one is asked for no word, so it never
            // falls back, and a culture has a set here only where the build
            // carries its words.
            if (Manager.GetResourceSet(said, createIfNotExists: true, tryParents: false) is not null)
            {
                return said.Name;
            }
        }

        return English;
    }
}
