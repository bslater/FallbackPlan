using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the repository project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 30).
/// </summary>
/// <remarks>
/// <para>
/// The repository's words reach a person inside other projects' lines: what
/// a run behind kept, why a file could not be captured, what a check or a
/// repair found, and why a read did not complete. Those lines are translated,
/// so a literal that holds words here is English inside a line that is
/// otherwise translated, and a failure's detail is kept in the snapshot's
/// record of what it could not capture as it was said.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="RestoreWordsTests"/> names the restore project's. The count is
/// exact: one that rises fails, one that falls is stated anew, and a file
/// that holds none leaves the list. A logger message's template is the log's,
/// as a log call's arguments are.
/// </para>
/// </remarks>
[TestClass]
public sealed class RepositoryWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["BackedUpTally.cs"] = 2,
        ["CatalogueProjector.cs"] = 5,
        ["DedupTrustGate.cs"] = 2,
        ["ReplicaRepair.cs"] = 8,
        ["RepositoryReader.cs"] = 14,
        ["RestoreEngine.cs"] = 3,
        ["VerifyEngine.cs"] = 8,
    };

    [TestMethod]
    public void EveryWordTheRepositoryProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Repository")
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
                            ? "move the ones added to the repository project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(30, files.Count, "the scan found too few of the repository project's files to say anything");
        Assert.IsGreaterThan(100, literals, "the scan read too few of the repository project's literals to say anything");

        findings.AddRange(
            Owed.Keys
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the repository project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the repository project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
