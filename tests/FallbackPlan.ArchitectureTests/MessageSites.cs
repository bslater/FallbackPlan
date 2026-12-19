using System.Text.RegularExpressions;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// Where a C# source file writes an exception's message or a service's
/// answer in words of its own, and where it fills a message's hole with
/// words, read from the text.
/// </summary>
/// <remarks>
/// <para>
/// Comments and literals are masked first, so that a bracket, or a
/// <c>new …Exception(</c>, inside either is not read as code. An
/// interpolated literal is read to its end through its holes, which may hold
/// literals of their own.
/// </para>
/// <para>
/// A literal is a message written inline when it stands at the top of an
/// exception constructor's arguments: alone, joined by <c>+</c>, chosen by
/// <c>?:</c> or <c>??</c>, or passed through <c>string.Format</c>,
/// <c>string.Concat</c> or <c>string.Create</c>, which only assemble what is
/// given them. A literal inside any other call is that call's argument — a
/// format specifier, a separator, a name — and is not the message.
/// </para>
/// <para>
/// A service's answer is read the same way: the arguments of a
/// <c>new ServiceError(</c>, or of a <c>new(</c> whose first argument is a
/// <c>ServiceErrorReason</c>, are the text a client shows a person.
/// </para>
/// <para>
/// A hole is filled with words when a literal passed to a generated
/// <c>Strings.Format…</c> method holds two words side by side, each with a
/// vowel: "it is a symbolic link" is words, "yyyy-MM-dd HH:mm" and "; " are
/// not. The words are English wherever the message around them is
/// translated.
/// </para>
/// </remarks>
internal static partial class MessageSites
{
    /// <summary>
    /// What one file holds: how many exceptions it constructs and how many
    /// generated messages it formats, with the sites that break each rule.
    /// </summary>
    public sealed record Reading(
        int Constructions,
        int FormatCalls,
        IReadOnlyList<int> InlineMessageLines,
        IReadOnlyList<int> WordsInHoleLines,
        int Answers,
        IReadOnlyList<int> InlineAnswerLines);

    /// <summary>Reads <paramref name="source"/> for both rules.</summary>
    public static Reading Read(string source)
    {
        var (masked, literals) = Mask(source);

        var constructions = 0;
        var inline = new List<int>();
        foreach (Match construction in ExceptionConstruction().Matches(masked))
        {
            constructions++;
            if (LiteralAtTop(masked, construction.Index + construction.Length - 1))
            {
                inline.Add(LineOf(source, construction.Index));
            }
        }

        var answers = 0;
        var inlineAnswers = new List<int>();
        foreach (Match answer in AnswerConstruction().Matches(masked))
        {
            answers++;
            if (LiteralAtTop(masked, answer.Index + answer.Length - 1))
            {
                inlineAnswers.Add(LineOf(source, answer.Index));
            }
        }

        var formatCalls = 0;
        var words = new List<int>();
        foreach (Match call in FormatCall().Matches(masked))
        {
            formatCalls++;
            var open = call.Index + call.Length - 1;
            var close = Closing(masked, open);
            if (literals.Any(literal => literal.Start > open && literal.Start < close
                    && Words().IsMatch(source.AsSpan(literal.Start, literal.End - literal.Start))))
            {
                words.Add(LineOf(source, call.Index));
            }
        }

        return new Reading(constructions, formatCalls, inline, words, answers, inlineAnswers);
    }

    /// <summary>
    /// The line of each literal in <paramref name="source"/> that holds words
    /// of its own, or holds a literal in a hole that does, other than one
    /// among a log call's arguments; and how many literals were read.
    /// </summary>
    /// <remarks>
    /// A log's text is the operator's record, which ADR-0031 sets aside: a
    /// literal is a log's when an enclosing call is <c>Log.…(</c>,
    /// <c>Log…(</c> on a logger, or <c>new LogLabel(</c>. A debug assertion's
    /// message is set aside with it: no build a person runs holds one. So is
    /// the command line's help, which ADR-0031 leaves aside: a literal is
    /// help when an enclosing call is <c>new Command(</c> or
    /// <c>new RootCommand(</c>, or when it is what an object initializer
    /// assigns to <c>Description</c>.
    /// </remarks>
    public static (int Literals, List<int> WordedLines) ReadWords(string source)
    {
        var (masked, literals) = Mask(source);
        var lines = new List<int>();
        foreach (var (start, end) in literals)
        {
            if (HoldsWords(source, start, end) && !AmongLogArguments(masked, start) && !Help(masked, start))
            {
                lines.Add(LineOf(source, start));
            }
        }

        return (literals.Count, lines);
    }

    /// <summary>
    /// What the inline sites found say against the counts stated: none in a
    /// project not stated, and exactly the count in one that is.
    /// </summary>
    /// <param name="inline">Each project's inline sites, as file and line.</param>
    /// <param name="stated">The count each project still moving is allowed.</param>
    /// <param name="noun">What a site writes, as the findings name it.</param>
    public static List<string> Judge(
        IReadOnlyDictionary<string, List<string>> inline, IReadOnlyDictionary<string, int> stated, string noun)
    {
        var findings = new List<string>();
        foreach (var (project, sites) in inline)
        {
            if (!stated.TryGetValue(project, out var count))
            {
                findings.Add(
                    $"{project} writes {sites.Count} {noun}(s) inline; move each to its "
                    + $"Resources/Strings.resx: {string.Join(", ", sites)}");
            }
            else if (sites.Count != count)
            {
                findings.Add(
                    $"{project} writes {sites.Count} {noun}(s) inline where {count} are stated: "
                    + (sites.Count > count
                        ? "move the ones added to its Resources/Strings.resx"
                        : $"state {sites.Count} now that the others have moved"));
            }
        }

        foreach (var (project, count) in stated)
        {
            if (!inline.ContainsKey(project))
            {
                findings.Add($"{project} writes no {noun} inline where {count} are stated: remove its count");
            }
        }

        return findings;
    }

    [GeneratedRegex(@"\bnew\s+(?:global::)?(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*Exception\s*\(")]
    private static partial Regex ExceptionConstruction();

    [GeneratedRegex(
        @"\bnew\s+(?:global::)?(?:[A-Za-z_]\w*\.)*ServiceError\s*\("
        + @"|\bnew\s*\((?=\s*(?:global::)?(?:[A-Za-z_]\w*\.)*ServiceErrorReason\.)")]
    private static partial Regex AnswerConstruction();

    [GeneratedRegex(@"\bStrings\.Format\w+\s*\(")]
    private static partial Regex FormatCall();

    [GeneratedRegex(@"\b(?:string|String)\.(?:Format|Concat|Create)\s*$")]
    private static partial Regex Assembling();

    /// <summary>
    /// Two adjacent words, each with a lowercase vowel. The first may end in
    /// an apostrophe and letters, as "restore's" and "won't" do, and is still
    /// one word: a possessive or a contraction does not part it from the next.
    /// </summary>
    [GeneratedRegex(@"\b[A-Za-z]*[aeiou][A-Za-z]*(?:'[a-z]+)?\s+[A-Za-z]*[aeiou][A-Za-z]*\b")]
    private static partial Regex Words();

    // A LoggerMessage attribute's template is the log's text, as a log call's
    // arguments are; a debug assertion's message is the debugger's. A
    // fail-fast message goes to the system's event log as the process dies,
    // where a resource lookup could load a satellite assembly on the very
    // thread whose state the process is dying of, so it stays a constant. An
    // instrument's description travels with its name and unit to whatever
    // exporter a host attaches, and is no more the service's culture's than
    // they are.
    [GeneratedRegex(@"(?:\bLog\.\w+|\.Log[A-Z]\w*|\bnew\s+LogLabel|\[\s*LoggerMessage|\bDebug\.Assert|\bEnvironment\.FailFast|\bMeter\.Create\w+<\w+>)\s*$")]
    private static partial Regex LogCallee();

    // A command's construction takes its name and its help; the name is a
    // token, and the help is the command line's, which ADR-0031 leaves aside.
    [GeneratedRegex(@"\bnew\s+(?:Root)?Command\s*$")]
    private static partial Regex HelpCallee();

    // What an object initializer assigns to Description is a verb's, an
    // argument's or an option's help.
    [GeneratedRegex(@"[{,]\s*Description\s*$")]
    private static partial Regex HelpProperty();

    // A lane's job description, its first argument, is read only by the log:
    // the scheduler names the job in JobFaulted and QueuedJobUntracked.
    [GeneratedRegex(@"\bOn(?:Reader|Writer)LaneAsync\s*$")]
    private static partial Regex LaneCallee();

    /// <summary>
    /// Whether a literal stands at the top of the arguments of the call whose
    /// opening bracket is at <paramref name="open"/>, counting a call that
    /// only assembles a string as no bracket at all.
    /// </summary>
    private static bool LiteralAtTop(string masked, int open)
    {
        var within = new Stack<bool>();
        for (var at = open + 1; at < masked.Length; at++)
        {
            switch (masked[at])
            {
                case '"' when within.All(assembling => assembling):
                    return true;
                case '(':
                    within.Push(Assembling().IsMatch(masked.AsSpan(open + 1, at - open - 1)));
                    break;
                case '[' or '{':
                    within.Push(false);
                    break;
                case ')' or ']' or '}':
                    if (within.Count == 0)
                    {
                        return false;
                    }

                    within.Pop();
                    break;
            }
        }

        return false;
    }

    private static int Closing(string masked, int open)
    {
        var depth = 0;
        for (var at = open; at < masked.Length; at++)
        {
            if (masked[at] is '(' or '[' or '{')
            {
                depth++;
            }
            else if (masked[at] is ')' or ']' or '}' && --depth == 0)
            {
                return at;
            }
        }

        return masked.Length;
    }

    private static int LineOf(string source, int index) => source.AsSpan(0, index).Count('\n') + 1;

    /// <summary>
    /// Whether the literal from <paramref name="start"/> to
    /// <paramref name="end"/> holds words in its own text, or in a literal
    /// one of its holes holds.
    /// </summary>
    private static bool HoldsWords(string source, int start, int end)
    {
        var at = start;
        var interpolated = false;
        while (source[at] is '$' or '@')
        {
            interpolated |= source[at++] == '$';
        }

        var own = new System.Text.StringBuilder();
        while (at < end)
        {
            var c = source[at];
            if (interpolated && c is '{' or '}' && At(source, at + 1) == c)
            {
                own.Append(c);
                at += 2;
            }
            else if (interpolated && c == '{')
            {
                var close = HoleEnd(source, at + 1);
                for (var inner = at + 1; inner < close;)
                {
                    if (StartsLiteral(source, inner))
                    {
                        var innerEnd = LiteralEnd(source, inner);
                        if (HoldsWords(source, inner, innerEnd))
                        {
                            return true;
                        }

                        inner = innerEnd;
                    }
                    else
                    {
                        inner = source[inner] == '\'' ? CharacterEnd(source, inner) : inner + 1;
                    }
                }

                own.Append(' ');
                at = close;
            }
            else
            {
                own.Append(c);
                at++;
            }
        }

        return Words().IsMatch(own.ToString());
    }

    /// <summary>
    /// Whether a call that encloses <paramref name="at"/> is a log's, or
    /// <paramref name="at"/> is in the first argument of a lane's.
    /// </summary>
    private static bool AmongLogArguments(string masked, int at)
    {
        var depth = 0;
        var first = true;
        for (var back = at - 1; back >= 0; back--)
        {
            switch (masked[back])
            {
                case ')' or ']' or '}':
                    depth++;
                    break;
                case '[' or '{' when depth == 0:
                    break;
                case '(' or '[' or '{' when depth > 0:
                    depth--;
                    break;
                case '(' when LogCallee().IsMatch(Before(back)):
                    return true;
                case '(' when first && LaneCallee().IsMatch(Before(back)):
                    return true;
                case '(':
                    first = true;
                    break;
                case ',' when depth == 0:
                    first = false;
                    break;
                case ';' when depth == 0:
                    return false;
            }
        }

        return false;

        ReadOnlySpan<char> Before(int open) => masked.AsSpan(Math.Max(0, open - 64), Math.Min(open, 64));
    }

    /// <summary>
    /// Whether the literal at <paramref name="at"/> is the command line's help:
    /// within the arguments of a command's construction, or within what an
    /// object initializer assigns to <c>Description</c>.
    /// </summary>
    private static bool Help(string masked, int at)
    {
        var depth = 0;
        for (var back = at - 1; back >= 0; back--)
        {
            switch (masked[back])
            {
                case ')' or ']' or '}':
                    depth++;
                    break;
                case '(' or '[' or '{' when depth > 0:
                    depth--;
                    break;
                case '(' when HelpCallee().IsMatch(Before(back)):
                    return true;
                case '=' when depth == 0 && At(masked, back + 1) is not ('=' or '>')
                    && (back == 0 || masked[back - 1] is not ('=' or '!' or '<' or '>')):
                    return HelpProperty().IsMatch(Before(back));
                case ';' when depth == 0:
                    return false;
            }
        }

        return false;

        ReadOnlySpan<char> Before(int open) => masked.AsSpan(Math.Max(0, open - 64), Math.Min(open, 64));
    }

    /// <summary>
    /// The source with every comment blanked and every literal blanked but
    /// for a quote where it starts, and where each string literal lies.
    /// </summary>
    private static (string Masked, List<(int Start, int End)> Literals) Mask(string source)
    {
        var masked = source.ToCharArray();
        var literals = new List<(int Start, int End)>();
        for (var at = 0; at < source.Length;)
        {
            int end;
            if (source[at] == '/' && At(source, at + 1) == '/')
            {
                end = source.IndexOf('\n', at);
                end = end < 0 ? source.Length : end;
            }
            else if (source[at] == '/' && At(source, at + 1) == '*')
            {
                end = source.IndexOf("*/", at + 2, StringComparison.Ordinal);
                end = end < 0 ? source.Length : end + 2;
            }
            else if (source[at] == '\'')
            {
                end = CharacterEnd(source, at);
            }
            else if (StartsLiteral(source, at))
            {
                end = LiteralEnd(source, at);
                literals.Add((at, end));
            }
            else
            {
                at++;
                continue;
            }

            for (var blank = at; blank < end; blank++)
            {
                if (masked[blank] != '\n')
                {
                    masked[blank] = ' ';
                }
            }

            if (literals.Count > 0 && literals[^1].Start == at)
            {
                masked[at] = '"';
            }

            at = end;
        }

        return (new string(masked), literals);
    }

    private static char At(string source, int index) => index < source.Length ? source[index] : '\0';

    private static bool StartsLiteral(string source, int at)
    {
        var quote = at;
        while (quote < source.Length && source[quote] is '$' or '@')
        {
            quote++;
        }

        return At(source, quote) == '"';
    }

    private static int CharacterEnd(string source, int at)
    {
        var close = At(source, at + 1) == '\\'
            ? source.IndexOf('\'', at + 3)
            : at + 2;
        return close < 0 ? source.Length : Math.Min(close + 1, source.Length);
    }

    private static int LiteralEnd(string source, int at)
    {
        var interpolated = false;
        var verbatim = false;
        for (; source[at] is '$' or '@'; at++)
        {
            interpolated |= source[at] == '$';
            verbatim |= source[at] == '@';
        }

        if (source.AsSpan(at).StartsWith("\"\"\"", StringComparison.Ordinal))
        {
            var quotes = 0;
            while (At(source, at + quotes) == '"')
            {
                quotes++;
            }

            var close = source.IndexOf(new string('"', quotes), at + quotes, StringComparison.Ordinal);
            return close < 0 ? source.Length : close + quotes;
        }

        for (at++; at < source.Length;)
        {
            var c = source[at];
            if (!verbatim && c == '\\')
            {
                at += 2;
            }
            else if (c == '"' && verbatim && At(source, at + 1) == '"')
            {
                at += 2;
            }
            else if (c == '"')
            {
                return at + 1;
            }
            else if (interpolated && c is '{' or '}' && At(source, at + 1) == c)
            {
                at += 2;
            }
            else if (interpolated && c == '{')
            {
                at = HoleEnd(source, at + 1);
            }
            else
            {
                at++;
            }
        }

        return source.Length;
    }

    /// <summary>
    /// The end of an interpolation hole opened just before
    /// <paramref name="at"/>: its closing brace, or the end of a format
    /// clause begun by a colon at the hole's own depth.
    /// </summary>
    private static int HoleEnd(string source, int at)
    {
        var depth = 0;
        while (at < source.Length)
        {
            var c = source[at];
            if (StartsLiteral(source, at))
            {
                at = LiteralEnd(source, at);
                continue;
            }

            if (c == '\'')
            {
                at = CharacterEnd(source, at);
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == '}')
            {
                if (depth == 0)
                {
                    return at + 1;
                }

                depth--;
            }
            else if (c == ':' && depth == 0)
            {
                var close = source.IndexOf('}', at);
                return close < 0 ? source.Length : close + 1;
            }

            at++;
        }

        return source.Length;
    }
}
