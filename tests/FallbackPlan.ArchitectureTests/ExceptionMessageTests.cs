using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// An exception's message is a resource, and a message's holes are filled by
/// values (NFR-UX-002, ADR-0031).
/// </summary>
/// <remarks>
/// <para>
/// ADR-0031 moved every message a person may read into a resx so that the
/// product can be translated by adding files, and said why a rule was needed:
/// the requirement existed the whole time and 328 messages were written inline
/// anyway. The generator's check holds an accessor to its resx; nothing held a
/// message to the resx, and messages were written inline again. This is the
/// rule, read over the source: an exception constructed with a literal at the
/// top of its arguments is a message no translation reaches, and a literal of
/// words filled into a translated message's hole is English inside whatever
/// language surrounds it.
/// </para>
/// <para>
/// Where messages are still to move, the count each project writes inline is
/// stated and held exactly: a new inline message fails, and so does moving
/// one without lowering the count, so the count only ever falls. What this
/// does not reach is a pseudo-localised run of the product, the other half of
/// NFR-UX-002's acceptance.
/// </para>
/// </remarks>
[TestClass]
public sealed class ExceptionMessageTests
{
    /// <summary>
    /// The projects whose exception messages are still written inline, and
    /// how many each writes.
    /// </summary>
    private static readonly Dictionary<string, int> StillToMove = new(StringComparer.Ordinal)
    {
        ["FallbackPlan.Agent"] = 126,
        ["FallbackPlan.Cli"] = 76,
        ["FallbackPlan.Protocol"] = 112,
    };

    [TestMethod]
    public void EveryExceptionMessage_IsAResource_BesideTheCountsStillToMove()
    {
        var root = RepositoryRoot();
        var constructions = 0;
        var inline = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (project, relative, source) in SourceFiles(root))
        {
            var reading = MessageSites.Read(source);
            constructions += reading.Constructions;
            foreach (var line in reading.InlineMessageLines)
            {
                if (!inline.TryGetValue(project, out var sites))
                {
                    inline[project] = sites = [];
                }

                sites.Add($"{relative}:{line}");
            }
        }

        // A scan that found no constructions proves nothing about them.
        Assert.IsGreaterThan(1_000, constructions, "the scan read too few exception constructions to say anything");

        var findings = Judge(inline, StillToMove);
        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    [TestMethod]
    public void TheCounts_RefuseAMessageAdded_AndAMoveNotCounted()
    {
        var stated = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Held"] = 2,
            ["Grown"] = 1,
            ["Fallen"] = 3,
            ["Emptied"] = 1,
        };
        var inline = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["Held"] = ["a.cs:1", "a.cs:2"],
            ["Grown"] = ["b.cs:1", "b.cs:2"],
            ["Fallen"] = ["c.cs:1"],
            ["Unstated"] = ["d.cs:7"],
        };

        var findings = Judge(inline, stated);

        var all = string.Join(Environment.NewLine, findings);
        Assert.HasCount(4, findings, all);
        Assert.Contains("Grown writes 2 exception message(s) inline where 1 are stated: move the ones added", all, StringComparison.Ordinal);
        Assert.Contains("Fallen writes 1 exception message(s) inline where 3 are stated: state 1", all, StringComparison.Ordinal);
        Assert.Contains("Unstated writes 1 exception message(s) inline; move each to its Resources/Strings.resx: d.cs:7", all, StringComparison.Ordinal);
        Assert.Contains("Emptied writes no exception message inline where 1 are stated: remove its count", all, StringComparison.Ordinal);
    }

    /// <summary>
    /// What the inline messages found say against the counts stated: none in
    /// a project not stated, and exactly the count in one that is.
    /// </summary>
    private static List<string> Judge(
        IReadOnlyDictionary<string, List<string>> inline, Dictionary<string, int> stated)
    {
        var findings = new List<string>();
        foreach (var (project, sites) in inline)
        {
            if (!stated.TryGetValue(project, out var count))
            {
                findings.Add(
                    $"{project} writes {sites.Count} exception message(s) inline; move each to its "
                    + $"Resources/Strings.resx: {string.Join(", ", sites)}");
            }
            else if (sites.Count != count)
            {
                findings.Add(
                    $"{project} writes {sites.Count} exception message(s) inline where {count} are stated: "
                    + (sites.Count > count
                        ? "move the ones added to its Resources/Strings.resx"
                        : $"state {sites.Count} now that the others have moved"));
            }
        }

        foreach (var (project, count) in stated)
        {
            if (!inline.ContainsKey(project))
            {
                findings.Add($"{project} writes no exception message inline where {count} are stated: remove its count");
            }
        }

        return findings;
    }

    [TestMethod]
    public void EveryHoleInAMessage_IsFilledByAValue_NotByWords()
    {
        var root = RepositoryRoot();
        var calls = 0;
        var findings = new List<string>();
        foreach (var (_, relative, source) in SourceFiles(root))
        {
            var reading = MessageSites.Read(source);
            calls += reading.FormatCalls;
            findings.AddRange(reading.WordsInHoleLines.Select(line => $"{relative}:{line}"));
        }

        Assert.IsGreaterThan(500, calls, "the scan read too few formatted messages to say anything");
        Assert.IsEmpty(
            findings,
            "each fills a message's hole with English words; give each wording a message of its own: "
            + string.Join(", ", findings));
    }

    [TestMethod]
    public void TheReading_FindsEveryShapeOfAnInlineMessage_AndNoneOutsideOne()
    {
        const string Source = """"
            namespace Sample;

            internal static class Planted
            {
                public static void Inline(string name, bool flag, int x, Exception inner)
                {
                    throw new IOException("A plain message.");
                    throw new IOException($"An interpolated {name} message.");
                    throw new IOException(@"A verbatim ""quoted"" message.");
                    throw new IOException($@"A verbatim interpolated {name} message.");
                    throw new IOException("""A raw message.""");
                    throw new ArgumentOutOfRangeException(
                        nameof(x),
                        x,
                        "A message after other arguments.");
                    throw new IOException("Joined " + name + " by a plus.");
                    throw new IOException(name + " joined after a value.");
                    throw new IOException(flag ? "One message." : Strings.Other);
                    throw new IOException(name ?? "A fallback message.");
                    throw new IOException(string.Create(CultureInfo.InvariantCulture, $"Assembled {x} here."));
                    throw new global::Sample.Deep.CustomException(x, message: "Named.");
                    throw new PeerProtocolException(Reason.Malformed, $"A hole holding {(flag ? "a" : "no")} literal.");
                }

                public static void Resourced(string name, bool flag, string[] parts, Exception inner)
                {
                    throw new IOException(Strings.Message);
                    throw new IOException(Strings.FormatMessage(name, "Contents"));
                    // throw new IOException("In a comment.");
                    /* throw new IOException("In a block comment."); */
                    var text = "throw new IOException(\"In a string.\")";
                    var quote = '"';
                    var brace = '(';
                    throw new IOException(Strings.FormatMessage(name), inner);
                    throw new IOException(string.Join("; ", parts));
                    throw new IOException(Describe(new[] { "a", "b" }));
                    Console.WriteLine($"Not an {name} exception.");
                }

                public static void Holes(string path, bool flag, DateTime when, int status, string[] parts)
                {
                    _ = Strings.FormatMessage(path, "it is a symbolic link");
                    _ = Strings.FormatMessage(path, flag ? "every root needs one" : "none");
                    _ = Strings.FormatMessage(when.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture));
                    _ = Strings.FormatMessage(string.Join("; ", parts), "(none)");
                    _ = Strings.FormatMessage($"0x{status:X8}");
                }

                public static void Lexing()
                {
                    var shown = $"{"}"} new IOException(\"exposed\") ";
                    var verbatim = @"a ""b\"" c new IOException(""x"")";
                    var raw = """a " new IOException("b") " c""";
                    var braces = $"{{ new IOException(\"hidden\") }}";
                    throw new IOException(Strings.Message);
                }
            }
            """";

        var reading = MessageSites.Read(Source);

        CollectionAssert.AreEqual(
            new[] { 7, 8, 9, 10, 11, 12, 16, 17, 18, 19, 20, 21, 22 },
            reading.InlineMessageLines.ToArray(),
            "the inline messages found: " + string.Join(", ", reading.InlineMessageLines));
        Assert.AreEqual(19, reading.Constructions);
        CollectionAssert.AreEqual(
            new[] { 42, 43 },
            reading.WordsInHoleLines.ToArray(),
            "the holes filled with words: " + string.Join(", ", reading.WordsInHoleLines));
        Assert.AreEqual(7, reading.FormatCalls);
    }

    private static IEnumerable<(string Project, string Relative, string Source)> SourceFiles(string root)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            // Build output and generated accessors hold source nobody here wrote.
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal)
                || relative.Contains("/bin/", StringComparison.Ordinal)
                || relative.EndsWith(".g.cs", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (relative.Split('/')[1], relative, File.ReadAllText(file));
        }
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
