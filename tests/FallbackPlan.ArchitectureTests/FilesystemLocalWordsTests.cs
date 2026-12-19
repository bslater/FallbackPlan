using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the local file system project says in words is a resource
/// (NFR-UX-002, ADR-0031 Amendments 46 and 47).
/// </summary>
/// <remarks>
/// <para>
/// The scanner's words reach a person with the path they are about: why an
/// entry could not be captured is kept in the snapshot's list of what is
/// missing and read back wherever that list is shown. A literal that holds
/// words here is English in a list that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="RecoveryWordsTests"/> names the recovery project's. The count
/// is exact: one that rises fails, one that falls is stated anew, and a file
/// that holds none leaves the list. A logger message's template is the log's,
/// as a log call's arguments are.
/// </para>
/// <para>
/// A change journal's words reach no one. <c>IChangeJournal</c> answers with
/// the folders that changed or with nothing, and the agent says why a set
/// walks in full in words of its own; only the journals' own tests read why
/// one could not answer, to tell one reason from another. The files that say
/// it are set aside, as a debug assertion's message is, and so is a value the
/// platform's disk tool writes, which the code only compares. Each is named
/// with the count it holds, so a literal added there is decided rather than
/// passed over.
/// </para>
/// </remarks>
[TestClass]
public sealed class FilesystemLocalWordsTests
{
    private const string JournalDoubt =
        "why a change journal cannot answer, which IChangeJournal drops and only the journal's tests read";

    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
    };

    private static readonly Dictionary<string, (int Count, string Why)> SetAside = new(StringComparer.Ordinal)
    {
        ["FsEventsRecords.cs"] = (4, JournalDoubt),
        ["JournalAnswer.cs"] = (3, JournalDoubt),
        ["LinuxChangeJournal.cs"] = (16, JournalDoubt + ", and the name of the thread that reads one, a debugger's"),
        ["MacChangeJournal.cs"] = (14, JournalDoubt),
        ["PhysicalDisk.cs"] = (1, "a value the platform's disk tool writes, which the code compares and never writes"),
        ["WindowsChangeJournal.cs"] = (11, JournalDoubt),
    };

    [TestMethod]
    public void EveryWordTheLocalFileSystemProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Filesystem.Local")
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
                            ? "move the ones added to the local file system project's Resources/Strings.resx"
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
                            ? "move the ones added to the local file system project's Resources/Strings.resx, or set them aside by count"
                            : $"set aside {lines.Count} now that the others are gone"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(10, files.Count, "the scan found too few of the local file system project's files to say anything");
        Assert.IsGreaterThan(50, literals, "the scan read too few of the local file system project's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the local file system project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the local file system project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
