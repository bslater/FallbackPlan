namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// What the words reading counts and what it sets aside, read on small
/// sources (NFR-UX-002, ADR-0031 Amendments 73 and 75): the command line's
/// help, a verb's or an option's description, is set aside as ADR-0031 leaves
/// CLI help aside, and words anywhere else are still counted, a word that
/// ends in a possessive or a contraction among them.
/// </summary>
[TestClass]
public sealed class WordsReadingTests
{
    [TestMethod]
    public void AVerbsDescription_IsSetAside_AsTheCommandLinesHelp()
    {
        const string Source = """
            var command = WithSession(new Command("archive", "Publish one file as a snapshot through the full order."));
            var root = new RootCommand("FallbackPlan — encrypted backup and restore for a running service");
            """;

        Assert.IsEmpty(MessageSites.ReadWords(Source).WordedLines);
    }

    [TestMethod]
    public void AnOptionsDescription_IsSetAside_AsTheCommandLinesHelp_ThoughItSpansLines()
    {
        const string Source = """
            var option = new Option<bool>("--cdc") { Description = "Segment with the default parameters instead." };
            var level = new Option<string>("--log-level")
            {
                Description =
                    "How much to log to standard error, as one of the levels. "
                    + $"Reads {Variable} when absent; warnings and above otherwise.",
            };
            """;

        Assert.IsEmpty(MessageSites.ReadWords(Source).WordedLines);
    }

    [TestMethod]
    public void WordsAnywhereElse_AreStillCounted()
    {
        const string Source = """
            var said = "the words a person reads";
            private const string Description = "the backup service words";
            output.WriteLine(new Command("archive", "x").Name + " was not the verb asked for");
            """;

        Assert.HasCount(3, MessageSites.ReadWords(Source).WordedLines);
    }

    [TestMethod]
    public void AWordEndingInAPossessiveOrAContraction_IsStillAWord()
    {
        const string Source = """
            Ask(client, "A restore's plan", run);
            Ask(client, "A run's changes", run);
            var said = "It won't fit";
            var names = "'docs' 'vault'";
            """;

        Assert.AreEqual(
            "1, 2, 3",
            string.Join(", ", MessageSites.ReadWords(Source).WordedLines),
            "the first three lines hold words; two quoted names, each set off by apostrophes, do not");
    }
}
