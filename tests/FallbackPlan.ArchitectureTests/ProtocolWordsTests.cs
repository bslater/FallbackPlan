using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the peer protocol project says in words is a resource (NFR-UX-002,
/// ADR-0031 Amendment 61).
/// </summary>
/// <remarks>
/// <para>
/// The protocol's words reach a person in a receipt report, in a pairing's
/// refusal shown on either device, and in why a receipt filed here cannot
/// be read. Those are translated, so a literal that holds words here is
/// English inside a report or a prompt that is otherwise translated.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds, as
/// <see cref="RetentionWordsTests"/> named the retention project's. The
/// count is exact: one that rises fails, one that falls is stated anew, and a
/// file that holds none leaves the list. A log's label is the log's, as a log
/// call's arguments are.
/// </para>
/// </remarks>
[TestClass]
public sealed class ProtocolWordsTests
{
    private static readonly Dictionary<string, int> Owed = new(StringComparer.Ordinal)
    {
        ["DeletionReceipt.cs"] = 1,
        ["DeletionReceiptStore.cs"] = 1,
        ["PairingCeremony.cs"] = 12,
        ["PairingInvite.cs"] = 2,
        ["PeerAuthenticator.cs"] = 1,
        ["PeerReceiptFiles.cs"] = 4,
        ["ReplicationReceipt.cs"] = 1,
        ["ReplicationReceiptStore.cs"] = 1,
    };

    [TestMethod]
    public void EveryWordTheProtocolProjectWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Protocol")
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
                            ? "move the ones added to the protocol project's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the project, or nothing in it, proves nothing.
        Assert.IsGreaterThan(20, files.Count, "the scan found too few of the protocol project's files to say anything");
        Assert.IsGreaterThan(100, literals, "the scan read too few of the protocol project's literals to say anything");

        findings.AddRange(
            Owed.Keys
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the protocol project's files"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the protocol project writes {worded.Count} literal(s) of words; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
