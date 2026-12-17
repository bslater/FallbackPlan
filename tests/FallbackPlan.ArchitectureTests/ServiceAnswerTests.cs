using System.Runtime.CompilerServices;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// A service's answer is a resource (NFR-UX-002, ADR-0031).
/// </summary>
/// <remarks>
/// <para>
/// A command the service refuses comes back as a <c>ServiceError</c> whose
/// text the CLI prints and the console shows, word for word. That text is a
/// message a person reads as surely as an exception's, and ADR-0031's
/// decision covers it, but the rule over exceptions never read it: a
/// <c>ServiceError</c> is a result, not something thrown. This is the same
/// rule over the answers: a literal at the top of a <c>ServiceError</c>'s
/// arguments is an answer no translation reaches.
/// </para>
/// <para>
/// What a helper builds around a phrase its caller passes is out of this
/// reading's sight, as it is of the exceptions' (ADR-0031 Amendment 1).
/// </para>
/// </remarks>
[TestClass]
public sealed class ServiceAnswerTests
{
    /// <summary>
    /// The projects allowed to write service answers inline while they are
    /// moved, each with the exact number it writes. Empty: every project is
    /// held to none.
    /// </summary>
    private static readonly Dictionary<string, int> StillToMove = new(StringComparer.Ordinal);

    [TestMethod]
    public void EveryServiceAnswer_IsAResource_BesideTheCountsStillToMove()
    {
        var root = RepositoryRoot();
        var answers = 0;
        var inline = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (project, relative, source) in ExceptionMessageTests.SourceFiles(root))
        {
            var reading = MessageSites.Read(source);
            answers += reading.Answers;
            foreach (var line in reading.InlineAnswerLines)
            {
                if (!inline.TryGetValue(project, out var sites))
                {
                    inline[project] = sites = [];
                }

                sites.Add($"{relative}:{line}");
            }
        }

        // A scan that found no answers proves nothing about them.
        Assert.IsGreaterThan(200, answers, "the scan read too few service answers to say anything");

        var findings = MessageSites.Judge(inline, StillToMove, "service answer");
        Assert.IsEmpty(findings, string.Join(Environment.NewLine, findings));
    }

    [TestMethod]
    public void TheCounts_NameWhatTheyHold_AsAnswers()
    {
        var findings = MessageSites.Judge(
            new Dictionary<string, List<string>>(StringComparer.Ordinal) { ["Unstated"] = ["a.cs:3"] },
            new Dictionary<string, int>(StringComparer.Ordinal) { ["Emptied"] = 2 },
            "service answer");

        var all = string.Join(Environment.NewLine, findings);
        Assert.HasCount(2, findings, all);
        Assert.Contains("Unstated writes 1 service answer(s) inline; move each to its Resources/Strings.resx: a.cs:3", all, StringComparison.Ordinal);
        Assert.Contains("Emptied writes no service answer inline where 2 are stated: remove its count", all, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheReading_FindsEveryShapeOfAnInlineAnswer_AndNoneOutsideOne()
    {
        const string Source = """"
            namespace Sample;

            internal static class Planted
            {
                public static ServiceResult Inline(string name, bool flag, Exception failure)
                {
                    return new ServiceError(ServiceErrorReason.Refused, "A plain answer.");
                    return new ServiceError(ServiceErrorReason.NotFound, $"No set named '{name}'.");
                    return new FallbackPlan.Api.ServiceError(
                        ServiceErrorReason.InvalidArgument,
                        "An answer on a line of its own.");
                    return new ServiceError(ServiceErrorReason.Refused, "Joined " + name + " by a plus.");
                    return new ServiceError(ServiceErrorReason.Refused, flag ? "One answer." : Strings.Other);
                    return new(ServiceErrorReason.Refused, $"A target-typed answer for {name}.");
                    return new(
                        global::FallbackPlan.Api.ServiceErrorReason.Refused,
                        "A target-typed answer, qualified.");
                }

                public static ServiceResult Resourced(string name, Exception failure, ServiceErrorReason reason)
                {
                    return new ServiceError(ServiceErrorReason.Refused, Strings.Answer);
                    return new ServiceError(ServiceErrorReason.NotFound, Strings.FormatAnswer(name));
                    return new ServiceError(ServiceErrorReason.Failed, failure.Message);
                    return new ServiceError(reason, name);
                    // return new ServiceError(ServiceErrorReason.Refused, "In a comment.");
                    var text = "new ServiceError(ServiceErrorReason.Refused, \"In a string.\")";
                    return new(reason, Strings.Answer);
                    var pair = new KeyValuePair<string, string>("a", "b");
                    var other = new(Kind.Refused, "Not an answer.");
                    return new ServiceErrorList("Not an answer either.");
                }
            }
            """";

        var reading = MessageSites.Read(Source);

        CollectionAssert.AreEqual(
            new[] { 7, 8, 9, 12, 13, 14, 15 },
            reading.InlineAnswerLines.ToArray(),
            "the inline answers found: " + string.Join(", ", reading.InlineAnswerLines));
        Assert.AreEqual(11, reading.Answers);
        Assert.IsEmpty(reading.InlineMessageLines);
    }

    private static string RepositoryRoot([CallerFilePath] string sourceFile = "") =>
        DependencyRuleTests.RepositoryRoot(sourceFile);
}
