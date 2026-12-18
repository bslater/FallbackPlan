using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the domain project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 32).
/// </summary>
/// <remarks>
/// <para>
/// The domain's words reach a person inside other projects' lines: why a
/// restored path is refused, why metadata did not come back, why a setting
/// cannot be used. Those lines are translated, so a literal that holds words
/// here is English inside a line that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="RepositoryWordsTests"/> names the repository project's. The
/// count is exact: one that rises fails, one that falls is stated anew, and a
/// file that holds none leaves the list. A logger message's template is the
/// log's, as a log call's arguments are, and a debug assertion's message is
/// the debugger's.
/// </para>
/// </remarks>
[TestClass]
public sealed class DomainWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["AlternateStreams.cs"] = 13,
        ["Argon2Parameters.cs"] = 4,
        ["BlobWriteProfile.cs"] = 5,
        ["CapturePolicy.cs"] = 9,
        ["CompressionSettings.cs"] = 2,
        ["EngineDiagnostics.cs"] = 10,
        ["FileCompression.cs"] = 3,
        ["MetadataRules.cs"] = 12,
        ["MetadataWriter.cs"] = 12,
        ["MountPoints.cs"] = 3,
        ["PathRules.cs"] = 13,
        ["PosixAclTranslation.cs"] = 6,
        ["RepositoryCreationSettings.cs"] = 2,
        ["SpecialFiles.cs"] = 2,
        ["WindowsDescriptorTranslation.cs"] = 8,
        ["WindowsPrivileges.cs"] = 1,
    };

    [TestMethod]
    public void EveryWordTheDomainProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Domain")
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
                            ? "move the ones added to the domain project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(50, files.Count, "the scan found too few of the domain project's files to say anything");
        Assert.IsGreaterThan(100, literals, "the scan read too few of the domain project's literals to say anything");

        findings.AddRange(
            Owed.Keys
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the domain project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the domain project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
