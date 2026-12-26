using System.Globalization;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// A sentence the service says now, quoting words said before, is said in its
/// parts (NFR-UX-002, ADR-0238 Amendment 8): its own words in the language
/// words said now are in, and the quoted words in the language they were kept
/// with. Joined, the parts are the sentence. A sentence that cannot be parted
/// from what it quotes is one part, of no language, since no one language is
/// true of it.
/// </summary>
[TestClass]
public sealed class SaidPartTests
{
    private const string Quoted = "⟦Ţĥé þééŕ ŕéƒûšéð.⟧";

    [TestMethod]
    public void ASentenceQuotingWords_IsItsOwnWordsAroundThem_EachInItsLanguage()
    {
        var parts = InCulture("en-GB", () => SaidPart.Quoting(said => $"'vault' is failing: {said}.", Quoted, "qps-ploc"));

        CollectionAssert.AreEqual(
            new[] { new SaidPart("'vault' is failing: ", "en"), new SaidPart(Quoted, "qps-ploc"), new SaidPart(".", "en") },
            parts.ToArray());
        Assert.AreEqual($"'vault' is failing: {Quoted}.", SaidPart.Joined(parts));

        var pseudo = InCulture("qps-ploc", () => SaidPart.Quoting(said => $"⟦'vault' ïš ƒàîļîñĝ: {said}.⟧", "The peer refused.", "en"));
        Assert.AreEqual("qps-ploc", pseudo[0].Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual(new SaidPart("The peer refused.", "en"), pseudo[1]);
        Assert.AreEqual("qps-ploc", pseudo[2].Language, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void WordsQuotedAtEitherEnd_LeaveNoEmptyPart_AndWordsKeptWithNoLanguageNameNone()
    {
        var first = InCulture("en", () => SaidPart.Quoting(said => $"{said} — so it is failing.", Quoted, "qps-ploc"));
        CollectionAssert.AreEqual(
            new[] { new SaidPart(Quoted, "qps-ploc"), new SaidPart(" — so it is failing.", "en") }, first.ToArray());

        var last = InCulture("en", () => SaidPart.Quoting(said => $"It is failing: {said}", "The peer refused.", null));
        CollectionAssert.AreEqual(
            new[] { new SaidPart("It is failing: ", "en"), new SaidPart("The peer refused.", null) }, last.ToArray());

        var alone = InCulture("en", () => SaidPart.Quoting(said => said, Quoted, "qps-ploc"));
        CollectionAssert.AreEqual(new[] { new SaidPart(Quoted, "qps-ploc") }, alone.ToArray());

        var nothing = InCulture("en", () => SaidPart.Quoting(said => $"It is failing: {said}.", string.Empty, "qps-ploc"));
        CollectionAssert.AreEqual(
            new[] { new SaidPart("It is failing: ", "en"), new SaidPart(".", "en") }, nothing.ToArray());
    }

    [TestMethod]
    public void ASentenceThatCannotBePartedFromItsQuote_IsOnePartOfNoLanguage()
    {
        // One that drops the quoted words, and one that says them twice.
        var dropped = InCulture("en", () => SaidPart.Quoting(_ => "It is failing.", Quoted, "qps-ploc"));
        var twice = InCulture("en", () => SaidPart.Quoting(said => $"{said}: {said}", Quoted, "qps-ploc"));

        CollectionAssert.AreEqual(new[] { new SaidPart("It is failing.", null) }, dropped.ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart($"{Quoted}: {Quoted}", null) }, twice.ToArray());
    }

    [TestMethod]
    public void ASentenceQuotingNothing_IsOnePart_InTheLanguageWordsSaidNowAreIn()
    {
        var english = InCulture("en-AU", () => SaidPart.Whole("No destination holds this set's data yet."));
        var pseudo = InCulture("qps-ploc", () => SaidPart.Whole("⟦Ñö ðéšţîñàţîöñ⟧"));

        CollectionAssert.AreEqual(new[] { new SaidPart("No destination holds this set's data yet.", "en") }, english.ToArray());
        Assert.AreEqual("qps-ploc", Assert.ContainsSingle(pseudo).Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("⟦Ñö ðéšţîñàţîöñ⟧", SaidPart.Joined(pseudo));
    }

    private static T InCulture<T>(string name, Func<T> said)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            return said();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
