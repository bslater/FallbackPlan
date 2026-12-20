using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The pseudo-localised reading sets aside a name a run hands it whole,
/// wherever the name begins and ends (NFR-UX-002, ADR-0031 Amendment 110):
/// one ending in a full stop, as Windows ends its words for a refused
/// connection, is set aside, and a name standing inside a longer word is not.
/// </summary>
[TestClass]
public sealed class PseudoLocalisedReadingTests
{
    [TestMethod]
    public void ANameEndingInAFullStop_IsSetAsideWhole()
    {
        var said = new List<(string Verb, string Line)> { ("notices", "⟦Ŵàŕñîñĝ⟧: No connection could be made.") };

        CollectionAssert.AreEqual(
            Array.Empty<string>(),
            PseudoLocalisedReading.EnglishWords(said, "/nowhere", ["No connection could be made."]));
    }

    [TestMethod]
    public void ANameInsideALongerWord_IsNotSetAside()
    {
        var said = new List<(string Verb, string Line)> { ("ls", "⟦Ŵàŕñîñĝ⟧ docsy") };

        CollectionAssert.AreEqual(
            new[] { "ls: docsy" },
            PseudoLocalisedReading.EnglishWords(said, "/nowhere", ["docs"]));
    }
}
