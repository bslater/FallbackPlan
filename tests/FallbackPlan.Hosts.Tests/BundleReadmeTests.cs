using FallbackPlan.Agent;
using FallbackPlan.Api;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a diagnostic bundle says of itself is whole paragraphs of its own,
/// wrapped where they are written (NFR-UX-002, ADR-0031 Amendment 11).
/// </summary>
/// <remarks>
/// The bundle's README was written as lines already broken at a width, so a
/// paragraph was four literals that each held part of a sentence, and the
/// log's line added what it left out as a clause by a condition. Each
/// paragraph is now one resource, broken into lines where the README is
/// written, and the log's line is one of two whole clauses. What the bundle
/// holds and what it keeps out is held where it is built (NFR-PRIV-003,
/// ADR-0081); this class does not establish NFR-PRIV-003.
/// </remarks>
[TestClass]
public sealed class BundleReadmeTests
{
    private static readonly DateTimeOffset Made = new(2026, 12, 18, 5, 0, 0, TimeSpan.Zero);

    private const string NeverIn =
        "Passphrases, passwords, keys, recovery material, session tokens and pairing secrets. The bundle is built "
        + "from the service's status, configuration and log, and reads none of the stores that hold them. The "
        + "installation's salt and public keys are left out too: each one would tie this file to every archive the "
        + "installation wrote.";

    [TestMethod]
    public void TheReadme_ListsWhatIsInIt_WithTheLogsLineOneOfTwoWholeClauses()
    {
        var lines = Lines(DiagnosticBundle.Readme(Made, "1.2.3", includePaths: false, carried: 12, leftOut: 0));

        CollectionAssert.AreEqual(
            new[]
            {
                "FallbackPlan diagnostic bundle",
                $"Made 2026-12-18 05:00:00Z by 1.2.3 (contract {ContractVersion.Current}).",
                "",
                "What is in it",
                "  log.txt             the service's recent log, oldest first: 12 record(s)",
                "  environment.json    versions, runtime and operating system, and how the service is logging",
                "  configuration.json  the backup sets and destinations as configured",
                "  status.json         each set's protection status and each destination's state",
                "  notices.json        notices still waiting for somebody to acknowledge them",
                "  jobs.json           the most recent jobs and how each one ended",
                "  manifest.json       this summary, for a tool",
                "",
            },
            lines.Take(12).ToArray());
        Assert.AreEqual(
            "  log.txt             the service's recent log, oldest first: 12 record(s), and 3 older one(s) left out "
            + "to keep the file small enough to send",
            Lines(DiagnosticBundle.Readme(Made, "1.2.3", includePaths: false, carried: 12, leftOut: 3))[4]);
    }

    [TestMethod]
    public void TheReadme_SaysWhatIsNeverInIt_AndHowTheRestIsShown_InWholeParagraphs()
    {
        var readme = DiagnosticBundle.Readme(Made, "1.2.3", includePaths: false, carried: 1, leftOut: 0);

        Assert.AreEqual(NeverIn, Paragraph(readme, "What is never in it"));
        CollectionAssert.AreEqual(
            new[]
            {
                "  Identifiers that could link your stores to each other are shortened, like repo#1a2b3c4d.",
                "  Names you gave your sets, destinations, paired devices and accounts are included as written.",
            },
            Section(readme, "How the rest is shown"));
    }

    [TestMethod]
    public void TheReadme_SaysWhetherPathsAreIn_InOneWholeParagraph()
    {
        var with = DiagnosticBundle.Readme(Made, "1.2.3", includePaths: true, carried: 1, leftOut: 0);
        var without = DiagnosticBundle.Readme(Made, "1.2.3", includePaths: false, carried: 1, leftOut: 0);

        Assert.AreEqual(
            "This bundle shows the folders you back up, where your destinations are, the names of files in the log, "
            + "and the text of errors and notices, which often names them. Path names can say more about a person "
            + "than the files' contents do: share this file only with someone you would show those names to.",
            Paragraph(with, "Paths: included, because you asked for them"));
        Assert.AreEqual(
            "The folders you back up, where your destinations are and the names of files appear as path#<code>, the "
            + "same code for the same path, so the log still says when one file failed twice. The text of errors "
            + "and notices, which often names files, shows as (withheld). A bundle with paths is something to ask "
            + "for on purpose, for one bundle at a time.",
            Paragraph(without, "Paths: left out"));
        Assert.DoesNotContain("Paths: left out", with, StringComparison.Ordinal);
        Assert.DoesNotContain("Paths: included", without, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AParagraph_IsBrokenAtWholeWords_IndentedAndWithinItsWidth()
    {
        var lines = DiagnosticBundle.Wrapped(NeverIn);

        Assert.IsGreaterThan(1, lines.Count);
        foreach (var line in lines)
        {
            Assert.StartsWith("  ", line, StringComparison.Ordinal);
            Assert.IsFalse(line.StartsWith("   ", StringComparison.Ordinal), line);
            Assert.IsLessThanOrEqualTo(98, line.Length, line);
        }

        Assert.AreEqual(NeverIn, string.Join(" ", lines.Select(line => line.Trim())));
        Assert.AreEqual(
            "  Passphrases, passwords, keys, recovery material, session tokens and pairing secrets. The bundle",
            lines[0],
            "a line holds every whole word that fits");

        var word = new string('x', 120);
        CollectionAssert.AreEqual(new[] { "  a", "  " + word, "  b" }, DiagnosticBundle.Wrapped($"a {word} b").ToArray());
        CollectionAssert.AreEqual(new[] { "  " + word, "  b" }, DiagnosticBundle.Wrapped($"{word} b").ToArray());
    }

    [TestMethod]
    public void TheLog_SaysWhenItHoldsNone_OrLeftRecordsOut()
    {
        Assert.AreEqual(
            "This service was started without a logging composition, so the bundle holds no log.",
            DiagnosticBundle.NoLog);
        Assert.AreEqual(
            "# 3 older record(s) left out to keep the bundle small enough to send.",
            DiagnosticBundle.LeftOutLine(3));
    }

    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r'))];

    /// <summary>The lines under <paramref name="heading"/>, up to the blank line that ends its section.</summary>
    private static string[] Section(string readme, string heading) =>
        [.. Lines(readme).SkipWhile(line => line != heading).Skip(1).TakeWhile(line => line.Length > 0)];

    /// <summary>The section under <paramref name="heading"/> read back as one paragraph.</summary>
    private static string Paragraph(string readme, string heading) =>
        string.Join(" ", Section(readme, heading).Select(line => line.Trim()));
}
