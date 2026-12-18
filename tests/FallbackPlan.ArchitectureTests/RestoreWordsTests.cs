using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the restore project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 19).
/// </summary>
/// <remarks>
/// <para>
/// A restore's words reach a person through the service's answers, the
/// command line and the receipts it keeps: why a run would not fit, what was
/// in its way, which attributes did not come back. The handler fills them into
/// holes in its own translated lines, so a literal that holds words here is
/// English inside a line that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="AgentWordsTests"/> names the agent's. The count is exact: one
/// that rises fails, one that falls is stated anew, and a file that holds none
/// leaves the list. A logger message's template is the log's, as a log call's
/// arguments are.
/// </para>
/// </remarks>
[TestClass]
public sealed class RestoreWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["RestoreAccountNames.cs"] = 4,
        ["RestoreBlobSet.cs"] = 1,
        ["RestoreExecutor.cs"] = 34,
        ["RestoreInTheWay.cs"] = 7,
        ["RestoreMetadata.cs"] = 74,
        ["RestorePathLengths.cs"] = 6,
        ["RestorePlan.cs"] = 14,
        ["RestorePlanFigures.cs"] = 1,
    };

    [TestMethod]
    public void EveryWordTheRestoreProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Restore")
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
                            ? "move the ones added to the restore project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(10, files.Count, "the scan found too few of the restore project's files to say anything");
        Assert.IsGreaterThan(150, literals, "the scan read too few of the restore project's literals to say anything");

        findings.AddRange(
            Owed.Keys
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the restore project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the restore project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
