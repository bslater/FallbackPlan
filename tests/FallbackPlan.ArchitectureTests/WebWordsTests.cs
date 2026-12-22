using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the web console's host says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 69).
/// </summary>
/// <remarks>
/// <para>
/// The console's host answers a browser in words: a refusal of a sign-in or a
/// request, a restore the gate will not let through, a plan held to a kept
/// one. Those reach a person in the console, which is translated, so a
/// literal that holds words here is English in a page that is otherwise not.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="ProtocolWordsTests"/> named the protocol project's. The count is
/// exact: one that rises fails, one that falls is stated anew, and a file that
/// holds none leaves the list. A log's label is the log's, as a log call's
/// arguments are. A file whose words are not a person's to read in the
/// console is set aside with the count it holds and why, so a literal added
/// there is decided rather than passed over.
/// </para>
/// </remarks>
[TestClass]
public sealed class WebWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
    };

    private static readonly Dictionary<string, (int Count, string Why)> SetAside = new(StringComparer.Ordinal)
    {
        ["ConsoleWords.cs"] = (2, "the module the page's words are given in, which a browser reads and no person"),
        ["WebConsoleHost.cs"] = (1, "the console's help, which ADR-0031 leaves aside"),
    };

    [TestMethod]
    public void EveryWordTheWebConsolesHostWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Web")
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
                            ? "move the ones added to the web project's Resources/Strings.resx"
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
                            ? "move the ones added to the web project's Resources/Strings.resx, or set them aside by count"
                            : $"set aside {lines.Count} now that the others are gone"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(6, files.Count, "the scan found too few of the web project's files to say anything");
        Assert.IsGreaterThan(200, literals, "the scan read too few of the web project's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the web project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the web project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
