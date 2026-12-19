using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the recovery project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 42).
/// </summary>
/// <remarks>
/// <para>
/// The recovery tool's words reach a person directly: the notes it leaves on
/// what it could not recover, its refusals, and what it says of the bundle it
/// read. The domain's words it fills into those lines are resources already,
/// so a literal that holds words here is English beside a reason that is
/// otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="DomainWordsTests"/> names the domain project's. The count is
/// exact: one that rises fails, one that falls is stated anew, and a file
/// that holds none leaves the list. A logger message's template is the log's,
/// as a log call's arguments are. The verbs' help, in a file of its own, is
/// set aside as the agent's is, and so is the README a diagnostic bundle
/// carries: it describes a diagnostic record, as a log's text does.
/// </para>
/// </remarks>
[TestClass]
public sealed class RecoveryWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
    };

    private static readonly Dictionary<string, string> SetAside = new(StringComparer.Ordinal)
    {
        ["RecoveryBundleReadme.cs"] = "the diagnostic bundle's description of its own entries, a diagnostic record's as a log is",
        ["RecoveryUsage.cs"] = "the verbs' help, which ADR-0031 leaves aside",
    };

    [TestMethod]
    public void EveryWordTheRecoveryProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Recovery")
            {
                continue;
            }

            var name = Path.GetFileName(relative);
            files.Add(name);
            if (SetAside.ContainsKey(name))
            {
                continue;
            }

            var (read, lines) = MessageSites.ReadWords(source);
            literals += read;
            if (Owed.TryGetValue(name, out var owed))
            {
                if (lines.Count != owed)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {owed} are owed: "
                        + (lines.Count > owed
                            ? "move the ones added to the recovery project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(5, files.Count, "the scan found too few of the recovery project's files to say anything");
        Assert.IsGreaterThan(50, literals, "the scan read too few of the recovery project's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the recovery project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the recovery project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
