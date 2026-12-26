using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The pseudo-localised reading sets aside a name a run hands it whole,
/// wherever the name begins and ends (NFR-UX-002, ADR-0031 Amendment 110):
/// one ending in a full stop, as Windows ends its words for a refused
/// connection, is set aside, and a name standing inside a longer word is not.
/// An identity cut short is a value whatever its letters (ADR-0031 Amendment
/// 102): a notice's eight hexadecimal digits and a snapshot's twelve are set
/// aside though they hold no digit, and a word of those letters shorter than
/// any identity is still English.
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

    [TestMethod]
    public void AnIdentityCutShort_OfLettersAlone_IsSetAside()
    {
        var said = new List<(string Verb, string Line)>
        {
            ("notices", "⟦Ñöţîçé⟧ befdddca"),
            ("snapshots", "⟦Šñàþšĥöţ⟧ abcdefabcdef"),
        };

        CollectionAssert.AreEqual(Array.Empty<string>(), PseudoLocalisedReading.EnglishWords(said, "/nowhere", []));
    }

    [TestMethod]
    public void AWordOfAnIdentitysLetters_ShorterThanAnyIdentity_IsEnglish()
    {
        var said = new List<(string Verb, string Line)> { ("notices", "⟦Ñöţîçé⟧ defaced") };

        CollectionAssert.AreEqual(new[] { "notices: defaced" }, PseudoLocalisedReading.EnglishWords(said, "/nowhere", []));
    }
}
