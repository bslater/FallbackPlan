using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Domain;

namespace FallbackPlan.TestSupport;

/// <summary>
/// Reads what a run of the product said in the pseudo-localised culture
/// (NFR-UX-002, ADR-0031 Amendments 98 and 102): every message is accented and
/// bracketed there, its holes kept, so a word the code wrote itself shows as
/// plain English, and a message cut short shows as a bracket left open.
/// </summary>
/// <remarks>
/// <para>
/// What the run supplied is not English the code wrote: the paths under its
/// scratch root, the identities, whole or cut short, the numbers and the
/// names it gave its files, its sets and its destinations, and the
/// configuration's spellings a line prints as written for a person to read
/// back.
/// Nor is a piece of metadata named in the receipt's vocabulary, as a restore
/// receipt's JSON names it for a script to read, nor a verb's name where a
/// line quotes it, which is the command line's grammar. A log line is the
/// log's.
/// </para>
/// <para>
/// Each word is said as "verb: word", by the verb whose line held it, so a run
/// can owe each word exactly.
/// </para>
/// </remarks>
public static partial class PseudoLocalisedReading
{
    /// <summary>The pseudo culture the build's satellites are written for.</summary>
    public static CultureInfo Culture => CultureInfo.GetCultureInfo("qps-ploc");

    private static readonly Regex ReceiptVocabulary = new(
        string.Join("|", MetadataRules.Vocabulary.Select(entry => $@"\b{Regex.Escape(entry.Name)}\b")),
        RegexOptions.CultureInvariant);

    /// <summary>Each line that opens a bracket it does not close, or closes one it did not open, with its verb.</summary>
    /// <param name="said">Each line the run wrote, with the verb that wrote it.</param>
    /// <returns>The lines cut short.</returns>
    public static IReadOnlyList<string> CutShort(IEnumerable<(string Verb, string Line)> said) =>
        [.. said.Where(entry => !LogLine().IsMatch(entry.Line) && !Balanced(entry.Line)).Select(entry => $"{entry.Verb}: {entry.Line}")];

    /// <summary>The words the code wrote itself, each as "verb: word", in order.</summary>
    /// <param name="said">Each line the run wrote, with the verb that wrote it.</param>
    /// <param name="scratchRoot">The folder every path the run supplied lies under.</param>
    /// <param name="names">
    /// The names the run gave its files, its sets and its destinations, and
    /// any spelling of the configuration's that a line prints as written. Each
    /// is set aside whole wherever it stands apart from a longer word, its
    /// ends a letter or a mark alike.
    /// </param>
    /// <returns>The words, sorted and each once.</returns>
    public static string[] EnglishWords(
        IReadOnlyCollection<(string Verb, string Line)> said, string scratchRoot, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(said);
        var scratch = new Regex(Regex.Escape(scratchRoot) + @"[^\s'\u27e6\u27e7,;]*", RegexOptions.CultureInvariant);
        var supplied = new Regex(
            string.Join("|", names.Select(name => $@"(?<!\w){Regex.Escape(name)}(?!\w)").DefaultIfEmpty("(?!)")),
            RegexOptions.CultureInvariant);
        var verbNames = new Regex(
            "'(?:" + string.Join("|", said.Select(entry => Regex.Escape(entry.Verb.Split(' ')[0])).Distinct()) + ")'",
            RegexOptions.CultureInvariant);
        var english = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (verb, line) in said.Where(entry => !LogLine().IsMatch(entry.Line)))
        {
            var bare = scratch.Replace(line, " ");
            bare = supplied.Replace(bare, " ");
            bare = Value().Replace(bare, " ");
            bare = ReceiptVocabulary.Replace(bare, " ");
            bare = verbNames.Replace(bare, " ");
            foreach (Match word in Word().Matches(bare))
            {
                english.Add($"{verb}: {word.Value}");
            }
        }

        return [.. english];
    }

    /// <summary>Whether each bracket the line opens it closes, in order.</summary>
    private static bool Balanced(string line)
    {
        var depth = 0;
        foreach (var glyph in line)
        {
            depth += glyph == '\u27e6' ? 1 : glyph == '\u27e7' ? -1 : 0;
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    [GeneratedRegex(@"^\d+\s+\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}Z\s+(trace|debug|information|warning|error|critical)\s")]
    private static partial Regex LogLine();

    // An identity cut short to eight or more hexadecimal digits can hold no
    // digit at all; no English word is spelled from a to f alone at that length.
    [GeneratedRegex(@"\b(?=[0-9a-f]*\d)[0-9a-f]+\b|\b[0-9a-f]{8,}\b|\b[a-z2-7]{26}\b|\d+")]
    private static partial Regex Value();

    [GeneratedRegex("[A-Za-z]{2,}")]
    private static partial Regex Word();
}
