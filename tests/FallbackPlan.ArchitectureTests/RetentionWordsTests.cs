using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the retention project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 55).
/// </summary>
/// <remarks>
/// <para>
/// Retention's words reach a person in a dry run's report and a collection's:
/// why a backup is kept, what a pass found damaged, and what it put off for
/// the next. Those reports are translated, so a literal that holds words here
/// is English inside a report that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="RepositoryPartsWordsTests"/> names the repository's parts'. The
/// count is exact: one that rises fails, one that falls is stated anew, and a
/// file that holds none leaves the list. A logger message's template is the
/// log's, as a log call's arguments are.
/// </para>
/// </remarks>
[TestClass]
public sealed class RetentionWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["CollectionPlanner.cs"] = 11,
        ["CompactionPolicy.cs"] = 11,
        ["RetentionRunner.cs"] = 11,
        ["StagingMark.cs"] = 1,
        ["StagingSweep.cs"] = 8,
    };

    [TestMethod]
    public void EveryWordTheRetentionProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Retention")
            {
                continue;
            }

            var name = Path.GetFileName(relative);
            files.Add(name);
            var (read, lines) = MessageSites.ReadWords(source);
            literals += read;
            if (Owed.TryGetValue(name, out var owed))
            {
                if (lines.Count != owed)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {owed} are owed: "
                        + (lines.Count > owed
                            ? "move the ones added to the retention project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(5, files.Count, "the scan found too few of the retention project's files to say anything");
        Assert.IsGreaterThan(50, literals, "the scan read too few of the retention project's literals to say anything");

        findings.AddRange(
            Owed.Keys
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the retention project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the retention project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
