using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the service's command handler says in words is a resource
/// (NFR-UX-002, ADR-0031).
/// </summary>
/// <remarks>
/// <para>
/// A refusal is not all a person reads of the service. A command that
/// succeeds answers in lines — what changed, what was queued, what a
/// destination keeps — and a refusal's holes are filled with phrases the
/// handler composes: why a placement is refused, what the restore would not
/// fit. The rules over exceptions and answers read only what stands at the
/// top of a construction's arguments, and a line added to a list, or a phrase
/// a helper returns, is neither. This rule reads every literal the handler
/// writes: one that holds words is English that no translation reaches.
/// </para>
/// <para>
/// A literal among a log call's arguments is the log's, which ADR-0031 sets
/// aside, and so is a lane job's description: the scheduler reads it only to
/// name the job in the log.
/// </para>
/// </remarks>
[TestClass]
public sealed partial class HandlerWordsTests
{
    [TestMethod]
    public void EveryWordTheHandlerWrites_IsAResource()
    {
        var root = RepositoryRoot();
        var files = 0;
        var literals = 0;
        var worded = new List<string>();
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            if (project != "FallbackPlan.Agent" || !HandlerPart().IsMatch(source))
            {
                continue;
            }

            files++;
            var (read, lines) = MessageSites.ReadWords(source);
            literals += read;
            worded.AddRange(lines.Select(line => $"{relative}:{line}"));
        }

        // A scan that found none of the handler, or nothing in it, proves nothing.
        Assert.IsGreaterThan(10, files, "the scan found too few of the handler's files to say anything");
        Assert.IsGreaterThan(100, literals, "the scan read too few of the handler's literals to say anything");

        Assert.IsEmpty(
            worded,
            $"the handler writes {worded.Count} literal(s) of words; move each to the agent's "
            + "Resources/Strings.resx as a whole sentence: " + string.Join(", ", worded));
    }

    [TestMethod]
    public void TheReading_FindsWordsInEveryShapeOfLiteral_AndNoneInALogALaneLabelOrAComment()
    {
        const string Source = """"
            namespace Sample;

            internal sealed partial class Planted
            {
                public IEnumerable<string> Lines(string name, bool flag, ILogger logger)
                {
                    yield return "A plain line.";
                    yield return $"Set '{name}' was removed.";
                    yield return @"A verbatim line.";
                    yield return """A raw line.""";
                    yield return $"{name}: {(flag ? "kept for later" : "")}";
                    yield return "Joined to " + name
                        + " by a plus.";
                    yield return flag ? "chosen one way" : "or another way";
                    yield return string.Join(", ", new[] { name, "a name" });
                    var label = (name, "state directory");
                    yield return Strings.FormatLine(name, ", ");
                    yield return $"{name} -> {name}";
                    yield return "yyyy-MM-dd HH:mm";
                    yield return "(default)";
                    // yield return "In a comment.";
                    /* "In a block comment." */
                    Log.Changed(logger, new LogLabel("a log label"), name);
                    logger.LogWarning("A log message for {Name}", name);
                    Log.Failed(logger, new LogLabel(flag ? "its own label" : name));
                    yield return $"{(flag ? name : $"{name}")}";
                    _ = OnReaderLaneAsync($"rescan {name ?? "(default set)"}", token => Run("the work's own words", token), logger);
                    _ = OnWriterLaneAsync(flag ? "retention apply" : "plan snapshot deletion", token => Run(token), logger);
                }
            }
            """";

        var (literals, lines) = MessageSites.ReadWords(Source);

        CollectionAssert.AreEqual(
            new[] { 7, 8, 9, 10, 11, 12, 13, 14, 14, 15, 16, 27 },
            lines.ToArray(),
            "the worded literals found: " + string.Join(", ", lines));
        Assert.AreEqual(24, literals);
    }

    [GeneratedRegex(@"\bpartial\s+class\s+ServiceCommandHandler\b")]
    private static partial Regex HandlerPart();

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
