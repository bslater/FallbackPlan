using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the application project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 20).
/// </summary>
/// <remarks>
/// <para>
/// The application project's words reach a person through the service and the
/// command line: why a schedule, a byte rate or a destination's settings
/// cannot be read, and the status a set is said to be in. The handler fills
/// them into holes in its own translated lines, so a literal that holds words
/// here is English inside a line that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="AgentWordsTests"/> names the agent's. The count is exact: one
/// that rises fails, one that falls is stated anew, and a file that holds none
/// leaves the list. A logger message's template is the log's, as a log call's
/// arguments are.
/// </para>
/// <para>
/// A file's syntax is named apart, with its count and what it is: a keyword
/// of a grammar a person types, such as a schedule's "daily at", is read by a
/// parser and is the same in every language, so it is no resource.
/// </para>
/// </remarks>
[TestClass]
public sealed class ApplicationWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["BackgroundWindow.cs"] = 3,
        ["ByteRate.cs"] = 7,
        ["ByteSize.cs"] = 4,
        ["ClientConfiguration.cs"] = 5,
        ["CpuShare.cs"] = 4,
        ["DestinationCapacity.cs"] = 2,
        ["DestinationConfiguration.cs"] = 25,
        ["DestinationSyncStore.cs"] = 3,
        ["EmailConfiguration.cs"] = 12,
        ["PeerEndpoint.cs"] = 4,
        ["StateDirectoryLock.cs"] = 5,
        ["StatusModel.cs"] = 25,
    };

    private static readonly Dictionary<string, (int Count, string What)> Syntax = new(StringComparer.Ordinal)
    {
        ["Schedule.cs"] = (1, "the schedule grammar's keyword 'daily at'"),
    };

    [TestMethod]
    public void EveryWordTheApplicationProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Application")
            {
                continue;
            }

            var name = Path.GetFileName(relative);
            files.Add(name);
            var (read, lines) = MessageSites.ReadWords(source);
            literals += read;
            if (Syntax.TryGetValue(name, out var syntax))
            {
                if (lines.Count != syntax.Count)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {syntax.Count} are its syntax, "
                        + $"{syntax.What}: move any words it says to the application project's Resources/Strings.resx");
                }

                continue;
            }

            if (Owed.TryGetValue(name, out var owed))
            {
                if (lines.Count != owed)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {owed} are owed: "
                        + (lines.Count > owed
                            ? "move the ones added to the application project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(25, files.Count, "the scan found too few of the application project's files to say anything");
        Assert.IsGreaterThan(300, literals, "the scan read too few of the application project's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(Syntax.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the application project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the application project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
