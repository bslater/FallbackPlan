using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// A piece of a sentence the service says, with the language it is said in
/// (ADR-0238 Amendment 8): the sentence's own words, or words it quotes that
/// were said before and kept with a language of their own.
/// </summary>
/// <param name="Text">The piece.</param>
/// <param name="Language">The language it is said in, by name; null where none is known.</param>
public sealed record SaidPart(string Text, string? Language)
{
    // A noncharacter, which no word of the build says: where a sentence said
    // with it in the quote's place carries it once, the words around it are
    // the sentence's own.
    private const string Hole = "\uFDD0";

    /// <summary>A sentence said now that quotes nothing, as one piece.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <returns>The sentence, in the language words said now are in.</returns>
    public static IReadOnlyList<SaidPart> Whole(string sentence)
    {
        ThrowHelper.ThrowIfNull(sentence);
        return [new SaidPart(sentence, SaidLanguage.Now())];
    }

    /// <summary>
    /// A sentence said now that quotes words kept in a language of their own,
    /// in its pieces: its words before the quote, the quote, and its words
    /// after, none of them empty.
    /// </summary>
    /// <param name="say">Says the sentence with what it is given in the quote's place.</param>
    /// <param name="quoted">The words quoted.</param>
    /// <param name="quotedLanguage">The language they were kept with; null where none was.</param>
    /// <returns>
    /// The pieces. A sentence that says the quote's place other than once,
    /// as a translation that drops it would, or a name that carries the
    /// noncharacter, is one piece of no language, since none is true of all of it.
    /// </returns>
    public static IReadOnlyList<SaidPart> Quoting(Func<string, string> say, string quoted, string? quotedLanguage)
    {
        ThrowHelper.ThrowIfNull(quoted);
        return Within(say, [new SaidPart(quoted, quotedLanguage)]);
    }

    /// <summary>
    /// A sentence said now that says another, already in its pieces, within
    /// it (ADR-0238 Amendment 9), in its pieces: its words before, the other's
    /// pieces with the languages they were said in, and its words after, none
    /// of them empty.
    /// </summary>
    /// <param name="say">Says the sentence with what it is given in the other's place.</param>
    /// <param name="said">The other sentence's pieces, in order.</param>
    /// <returns>
    /// The pieces. A sentence that says the other's place other than once is
    /// one piece of no language, as <see cref="Quoting"/> is.
    /// </returns>
    public static IReadOnlyList<SaidPart> Within(Func<string, string> say, IReadOnlyList<SaidPart> said)
    {
        ThrowHelper.ThrowIfNull(say);
        ThrowHelper.ThrowIfNull(said);

        var framed = say(Hole);
        var at = framed.IndexOf(Hole, StringComparison.Ordinal);
        if (at < 0 || framed.IndexOf(Hole, at + Hole.Length, StringComparison.Ordinal) >= 0)
        {
            return [new SaidPart(say(Joined(said)), null)];
        }

        var language = SaidLanguage.Now();
        var after = framed[(at + Hole.Length)..];
        var parts = new List<SaidPart>(said.Count + 2);
        if (at > 0)
        {
            parts.Add(new SaidPart(framed[..at], language));
        }

        parts.AddRange(said.Where(part => part.Text.Length > 0));
        if (after.Length > 0)
        {
            parts.Add(new SaidPart(after, language));
        }

        return parts;
    }

    /// <summary>The sentence its pieces say.</summary>
    /// <param name="parts">The pieces, in order.</param>
    /// <returns>The pieces joined.</returns>
    public static string Joined(IReadOnlyList<SaidPart> parts)
    {
        ThrowHelper.ThrowIfNull(parts);
        return string.Concat(parts.Select(part => part.Text));
    }
}
