using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the repository's format, index, packing and catalogue projects say
/// in words is a resource (NFR-UX-002, ADR-0031 Amendments 48 and 54).
/// </summary>
/// <remarks>
/// <para>
/// These projects' words reach a person inside the repository's: why bytes
/// will not decode, and what a check found damaged. Those lines are
/// translated, so a literal that holds words here is English inside a line
/// that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="FilesystemLocalWordsTests"/> names the local file system's. The
/// count is exact: one that rises fails, one that falls is stated anew, and a
/// file that holds none leaves the list. A logger message's template is the
/// log's, as a log call's arguments are.
/// </para>
/// <para>
/// The catalogue's schema is SQL, which the database reads and no person is
/// shown, so its file is set aside. It is named with the count it holds, as
/// <see cref="FilesystemLocalWordsTests"/> names a change journal's, so a
/// literal added there is decided rather than passed over.
/// </para>
/// </remarks>
[TestClass]
public sealed class RepositoryPartsWordsTests
{
    private static readonly HashSet<string> Projects = new(StringComparer.Ordinal)
    {
        "FallbackPlan.Repository.Catalogue",
        "FallbackPlan.Repository.Format",
        "FallbackPlan.Repository.Index",
        "FallbackPlan.Repository.Packing",
    };

    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
    };

    private static readonly Dictionary<string, (int Count, string Why)> SetAside = new(StringComparer.Ordinal)
    {
        ["CatalogueSchema.cs"] = (1, "the catalogue's schema, SQL the database reads"),
    };

    [TestMethod]
    public void EveryWordTheRepositorysPartsWrite_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (!Projects.Contains(project))
            {
                continue;
            }

            seen.Add(project);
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
                            ? "move the ones added to its project's Resources/Strings.resx"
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
                            ? "move the ones added to its project's Resources/Strings.resx, or set them aside by count"
                            : $"set aside {lines.Count} now that the others are gone"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of a project, or nothing in them, proves nothing.
        Assert.HasCount(Projects.Count, seen, "the scan did not find each of the repository's parts");
        Assert.IsGreaterThan(50, files.Count, "the scan found too few of the repository's parts' files to say anything");
        Assert.IsGreaterThan(500, literals, "the scan read too few of the repository's parts' literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the repository's parts' files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the repository's parts write {worded.Count} literal(s) of words; move each to its project's "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
