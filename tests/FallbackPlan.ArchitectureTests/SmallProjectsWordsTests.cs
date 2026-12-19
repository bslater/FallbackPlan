using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the smaller projects say in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 64).
/// </summary>
/// <remarks>
/// <para>
/// The client↔service contract, the diagnostics, the store-to-store copier,
/// the snapshot helper, the repository's cryptography and the two cloud
/// stores each say a few things a person reads: a refusal, a defect, a
/// store's answer, a name the code falls back on. A literal that holds words
/// there is English in a message that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named, by its project and its name, with the count of
/// worded literals it holds, as <see cref="ProtocolWordsTests"/> named the
/// protocol project's. The count is exact: one that rises fails, one that
/// falls is stated anew, and a file that holds none leaves the list. A log's
/// label is the log's, as a log call's arguments are. A file whose words are
/// not a person's to read is set aside with the count it holds and why, so a
/// literal added there is decided rather than passed over.
/// </para>
/// </remarks>
[TestClass]
public sealed class SmallProjectsWordsTests
{
    private static readonly string[] Projects =
    [
        "FallbackPlan.Api", "FallbackPlan.Diagnostics", "FallbackPlan.Replication", "FallbackPlan.SnapshotHelper",
        "FallbackPlan.Repository.Crypto", "FallbackPlan.Storage.S3", "FallbackPlan.Storage.AzureBlob",
    ];

    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["Api/DrillLimits.cs"] = 1,
        ["Api/LocalServiceClient.cs"] = 1,
        ["Api/RestorePlanFile.cs"] = 2,
        ["Api/Results.cs"] = 4,
        ["Api/ServiceInterfaces.cs"] = 1,
        ["Diagnostics/FallbackPlanLoggerProvider.cs"] = 2,
        ["Diagnostics/LoggingOptions.cs"] = 1,
        ["Replication/StoreToStoreCopier.cs"] = 2,
        ["SnapshotHelper/HelperCommands.cs"] = 1,
        ["Storage.AzureBlob/AzureBlobObjectStore.cs"] = 1,
        ["Storage.S3/S3ObjectStore.cs"] = 1,
    };

    private static readonly Dictionary<string, (int Count, string Why)> SetAside = new(StringComparer.Ordinal)
    {
        ["Api/InstallationDefaults.cs"] = (1, "the machine's root on macOS, a path"),
        ["SnapshotHelper/VssBackupComponents.cs"] =
            (2, "the name of the COM call a shadow copy failed in and the call it waited on, Windows interfaces' names"),
    };

    [TestMethod]
    public void EveryWordTheSmallerProjectsWrite_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (!Projects.Contains(project, StringComparer.Ordinal))
            {
                continue;
            }

            var name = $"{project["FallbackPlan.".Length..]}/{Path.GetFileName(relative)}";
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

        // A scan that found none of the projects, or nothing in them, proves nothing.
        Assert.IsGreaterThan(30, files.Count, "the scan found too few of the smaller projects' files to say anything");
        Assert.IsGreaterThan(150, literals, "the scan read too few of the smaller projects' literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the smaller projects' files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the smaller projects write {worded.Count} literal(s) of words; move each to its project's "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
