using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// A documentation comment says what the member beneath it is, and only that
/// member: one summary to a comment.
/// </summary>
/// <remarks>
/// <para>
/// The compiler accepts a comment with two summaries and keeps both, and an
/// editor shows the first. A second summary is what is left when a member is
/// moved or removed and its comment is not: the next member down inherits a
/// description of something else, ahead of its own, and a type can lose its
/// own summary to a neighbour's this way. The build has no warning for it,
/// so it is held here, over the source.
/// </para>
/// <para>
/// This reads source, not the compiled documentation file, because the test
/// projects generate none and the orphan is as misleading in a test as
/// anywhere.
/// </para>
/// </remarks>
[TestClass]
public sealed partial class DocumentationCommentTests
{
    [TestMethod]
    public void EveryDocumentationComment_HasOneSummary()
    {
        var comments = 0;
        var offenders = new List<string>();
        var root = RepositoryRoot();

        foreach (var file in SourceFiles(root))
        {
            var lines = File.ReadAllLines(file);
            for (var line = 0; line < lines.Length; line++)
            {
                if (!IsDocumentationLine(lines[line]))
                {
                    continue;
                }

                var first = line;
                var summaries = 0;
                for (; line < lines.Length && IsDocumentationLine(lines[line]); line++)
                {
                    if (SummaryOpening().IsMatch(lines[line]))
                    {
                        summaries++;
                    }
                }

                comments++;
                if (summaries > 1)
                {
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{first + 1} ({summaries} summaries)");
                }
            }
        }

        // A scan that found no comments proves nothing about them.
        Assert.IsGreaterThan(10_000, comments, "the scan read too few documentation comments to say anything");
        Assert.IsEmpty(
            offenders,
            "each comment carries a summary of a member that is not beneath it; move it to its member or "
            + "remove it: " + string.Join(", ", offenders));
    }

    private static bool IsDocumentationLine(string line) => line.TrimStart().StartsWith("///", StringComparison.Ordinal);

    [GeneratedRegex(@"^\s*///\s*<summary>")]
    private static partial Regex SummaryOpening();

    private static IEnumerable<string> SourceFiles(string root)
    {
        foreach (var top in new[] { "src", "tests", "eng" })
        {
            var directory = Path.Combine(root, top);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                // Build output holds generated source nobody here wrote.
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/", StringComparison.Ordinal)
                    || relative.Contains("/bin/", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return file;
            }
        }
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
