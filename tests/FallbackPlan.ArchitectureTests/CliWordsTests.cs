using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the command line says in words of its own is a resource (NFR-UX-002,
/// ADR-0031 Amendments 72 and 82).
/// </summary>
/// <remarks>
/// <para>
/// The command line prints what a verb did, a job's state, a restore's report
/// and plan, and why it refused. Those are translated, so a literal that
/// holds words here is English in output that is otherwise not.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="WebWordsTests"/> named the web console's. The count is exact:
/// one that rises fails, one that falls is stated anew, and a file that holds
/// none leaves the list. A log's label is the log's, as a log call's
/// arguments are. A file whose words are a diagnostic record, read beside the
/// specification, is set aside with the count it holds and why, so a literal
/// added there is decided rather than passed over.
/// </para>
/// </remarks>
[TestClass]
public sealed class CliWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["CliApplication.cs"] = 111,
        ["DirectRestorePartsReport.cs"] = 18,
        ["OperationGateway.cs"] = 7,
        ["RestorePlanReport.cs"] = 28,
        ["RestoreReceiptReport.cs"] = 6,
    };

    private static readonly Dictionary<string, (int Count, string Why)> SetAside = new(StringComparer.Ordinal)
    {
        ["RecordDumps.cs"] = (21, "an engineering verb's dump of a repository's records, a diagnostic record read beside the specification"),
    };

    [TestMethod]
    public void EveryWordTheCommandLineWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Cli")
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
                            ? "move the ones added to the command line's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            if (SetAside.TryGetValue(name, out var aside))
            {
                if (lines.Count != aside.Count)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {aside.Count} are set aside as {aside.Why}: "
                        + (lines.Count > aside.Count
                            ? "move the ones added to the command line's Resources/Strings.resx, or set them aside by count"
                            : $"set aside {lines.Count} now that the others are gone"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(10, files.Count, "the scan found too few of the command line's files to say anything");
        Assert.IsGreaterThan(800, literals, "the scan read too few of the command line's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the command line's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the command line writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
