using System.Globalization;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The language words said now are in (NFR-UX-002, ADR-0238 Amendment 2): the
/// caller's UI culture where the build carries its words, the nearest culture
/// above it that does, and English where none does, as a resource lookup falls
/// back. A word kept to be read later is marked with it, so it names the
/// language the words are in, not the one that was asked for.
/// </summary>
[TestClass]
public sealed class SaidLanguageTests
{
    [TestMethod]
    public void ACultureTheBuildCarriesWordsFor_IsTheLanguageSaidIn()
    {
        Assert.AreEqual("qps-ploc", SaidLanguage.Of(CultureInfo.GetCultureInfo("qps-ploc")), ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void ACultureWithoutWords_IsSaidInEnglish()
    {
        foreach (var name in new[] { "de-DE", "fr", "ja-JP", "en", "en-AU", "" })
        {
            Assert.AreEqual("en", SaidLanguage.Of(CultureInfo.GetCultureInfo(name)), $"'{name}'");
        }
    }

    [TestMethod]
    public void Now_IsTheLanguageOfTheCallersUICulture()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
            Assert.AreEqual("qps-ploc", SaidLanguage.Now(), ignoreCase: true, CultureInfo.InvariantCulture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            Assert.AreEqual("en", SaidLanguage.Now());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
