using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the agent says in words outside its command handler is a resource
/// (NFR-UX-002, ADR-0031).
/// </summary>
/// <remarks>
/// <para>
/// The handler answers a command, and its words are held by
/// <see cref="HandlerWordsTests"/>. The rest of the agent speaks without
/// being asked: a notice the console shows until it is dismissed, a warning
/// sent by email, the reason a destination's row gives for its state. Those
/// are read by a person as surely as an answer is, so the same reading holds
/// them: a literal that holds words is English that no translation reaches.
/// </para>
/// <para>
/// A file still owed is named with the count of worded literals it holds,
/// and the reason it waits. The count is exact: one that rises fails, one
/// that falls is stated anew, and a file that holds none leaves the list. A
/// file set aside is one whose words a person does not read as the product
/// speaking, or that this record leaves aside: a service definition is
/// configuration the platform's service manager reads, written once at
/// install, and the verbs' help is help text, which ADR-0031 does not cover.
/// A logger message's template is the log's, as a log call's arguments are.
/// </para>
/// </remarks>
[TestClass]
public sealed partial class AgentWordsTests
{
    private static readonly Dictionary<string, (int Count, string Reason)> Owed = new(StringComparer.Ordinal)
    {
        ["AgentHost.cs"] = (2, "two verbs know a sign-in refusal by its words, which is all the wire carries of it"),
        ["AuthenticatingService.cs"] = (11, "an account refusal is composed here"),
        ["BackupRunner.cs"] = (7, "a run's result line is composed here"),
        ["ChangeHints.cs"] = (7, "why a walk goes in full is composed here"),
        ["CircularCapture.cs"] = (6, "a capture of the service's own files is described here"),
        ["DamageReachText.cs"] = (8, "its phrases are joined into the handler's sentences"),
        ["DestinationProbe.cs"] = (14, "a probe's outcome is composed here"),
        ["DiagnosticBundle.cs"] = (29, "the bundle's own description of what it holds"),
        ["FileHoldingCounter.cs"] = (9, "its phrases are joined into a sync's reason"),
        ["JobScheduler.cs"] = (1, "a preempted run's reason"),
        ["NewBackupProof.cs"] = (1, "its phrase names a backup inside another's sentence"),
        ["PeerAddress.cs"] = (1, "a peer's address refusal"),
        ["PeerFilledObjectStore.cs"] = (1, "a peer exchange's reason"),
        ["PeerRepairTarget.cs"] = (7, "a peer repair's reasons"),
        ["PeerRetrievalClient.cs"] = (1, "a peer exchange's reason"),
        ["PeerShipStore.cs"] = (1, "a peer exchange's reason"),
        ["PeerUnpairing.cs"] = (5, "an unpairing's lines"),
        ["PendingChangesBoard.cs"] = (3, "why a count goes unmade"),
        ["RecoveryDrillJob.cs"] = (42, "a drill's record"),
        ["RemoteServiceListener.cs"] = (8, "a pairing's notice and lines"),
        ["ReplicaReattribution.cs"] = (17, "a re-pointed replica's lines"),
        ["ReplicaSweepJob.cs"] = (46, "a sweep's record"),
        ["ReplicationInitiator.cs"] = (17, "a peer exchange's reasons"),
        ["ReplicationResponder.cs"] = (4, "a peer exchange's reasons"),
        ["Scheduler.cs"] = (7, "why a job waits or was held"),
        ["SmtpMailer.cs"] = (1, "a mail refusal"),
        ["StoreComposition.cs"] = (9, "why a store cannot be opened"),
        ["StoreWriteBehind.cs"] = (3, "its phrases are joined into a run's result"),
        ["SyncSource.cs"] = (2, "why a destination is brought current from elsewhere"),
    };

    private static readonly Dictionary<string, string> SetAside = new(StringComparer.Ordinal)
    {
        ["AgentUsage.cs"] = "the verbs' help, which ADR-0031 leaves aside",
        ["ServiceUnit.cs"] = "a service definition, read by the platform's service manager",
    };

    [TestMethod]
    public void EveryWordTheAgentWritesOutsideItsHandler_IsAResource()
    {
        var root = RepositoryRoot();
        var files = new List<string>();
        var literals = 0;
        var worded = new List<string>();
        var findings = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Agent" || HandlerPart().IsMatch(source))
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
                if (lines.Count != owed.Count)
                {
                    findings.Add(
                        $"{name} holds {lines.Count} worded literal(s) where {owed.Count} are owed: "
                        + (lines.Count > owed.Count
                            ? "move the ones added to the agent's Resources/Strings.resx"
                            : lines.Count == 0
                                ? "it holds none now, so remove it from the owed list"
                                : $"owe {lines.Count} now that the others have moved"));
                }

                continue;
            }

            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the agent, or nothing in it, proves nothing.
        Assert.IsGreaterThan(50, files.Count, "the scan found too few of the agent's files to say anything");
        Assert.IsGreaterThan(500, literals, "the scan read too few of the agent's literals to say anything");

        findings.AddRange(
            Owed.Keys.Concat(SetAside.Keys)
                .Where(name => !files.Contains(name, StringComparer.Ordinal))
                .Select(name => $"{name} is named but is not one of the agent's files outside its handler"));
        if (worded.Count > 0)
        {
            findings.Add(
                $"the agent writes {worded.Count} literal(s) of words outside its handler; move each to its "
                + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
        }

        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    [TestMethod]
    public void TheReading_FindsNoWordsInALoggerMessageTemplate()
    {
        const string Source = """
            namespace Sample;

            internal static partial class Log
            {
                [LoggerMessage(
                    EventId = 3700, Level = LogLevel.Warning,
                    Message = "Set {SetId} could not be read ({Reason}); the next pass tries again")]
                internal static partial void Unread(ILogger logger, string setId, string reason);

                [LoggerMessage(EventId = 3701, Level = LogLevel.Information, Message = "A pass began")]
                internal static partial void Began(ILogger logger);

                internal static string Said() => "A line a person reads.";
            }
            """;

        var (literals, lines) = MessageSites.ReadWords(Source);

        CollectionAssert.AreEqual(new[] { 13 }, lines.ToArray(), "the worded literals found: " + string.Join(", ", lines));
        Assert.AreEqual(3, literals);
    }

    [GeneratedRegex(@"\bpartial\s+class\s+ServiceCommandHandler\b")]
    private static partial Regex HandlerPart();

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
