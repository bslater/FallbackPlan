using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// The console's words reach the browser in the language it asks for
/// (NFR-UX-002, ADR-0237 §2): the host gives the page every word its
/// <c>Page.resx</c> holds, in the first language of the browser's preference
/// that the build has words for, and in English when it has none of them or
/// the browser names none. A language the browser refuses is never given, and the answer
/// is asked for again each time and varies with the language asked for.
/// A language's tag is read without regard to case, as a browser reads it:
/// the platform spells the pseudo culture <c>qps-Ploc</c>.
/// </summary>
[TestClass]
public sealed partial class ConsoleWordsTests
{
    private static Dictionary<string, string> PageResx()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FallbackPlan.slnx")))
        {
            directory = directory.Parent!;
        }

        Assert.IsNotNull(directory, "the repository root (FallbackPlan.slnx) was not found above the test assembly");
        var resx = XDocument.Load(Path.Combine(
            directory.FullName, "src", "FallbackPlan.Web", "Resources", "Page.resx"));
        return resx.Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name")!, data => (string)data.Element("value")!, StringComparer.Ordinal);
    }

    private static async Task<(string Lang, Dictionary<string, string> Words, HttpResponseMessage Response)> AskAsync(
        string? acceptLanguage)
    {
        await using var harness = await ConsoleHarness.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/words.js", UriKind.Relative));
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        var response = await harness.Http.SendAsync(request);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
        var module = await response.Content.ReadAsStringAsync();
        var lang = LangExport().Match(module);
        var words = WordsExport().Match(module);
        Assert.IsTrue(lang.Success, $"the module exports no language: {module}");
        Assert.IsTrue(words.Success, $"the module exports no words: {module}");
        return (
            JsonSerializer.Deserialize<string>(lang.Groups[1].Value)!,
            JsonSerializer.Deserialize<Dictionary<string, string>>(words.Groups[1].Value)!,
            response);
    }

    private static void AssertPseudo(Dictionary<string, string> words)
    {
        CollectionAssert.AreEquivalent(PageResx().Keys.ToList(), words.Keys.ToList());
        foreach (var (key, word) in words)
        {
            Assert.IsTrue(word.StartsWith('\u27e6') && word.EndsWith('\u27e7'), $"{key} is not bracketed: {word}");
            Assert.DoesNotMatchRegex(AsciiLetter(), word, $"{key} holds English letters: {word}");
        }
    }

    [TestMethod]
    public async Task ABrowserNamingNoLanguage_IsGivenTheEnglishWords()
    {
        var (lang, words, response) = await AskAsync(null);
        using (response)
        {
            Assert.AreEqual("en", lang);
            CollectionAssert.AreEquivalent(PageResx().ToList(), words.ToList());
        }
    }

    [TestMethod]
    public async Task ABrowserAskingForThePseudoCulture_IsGivenEveryWordInIt()
    {
        var (lang, words, response) = await AskAsync("qps-ploc");
        using (response)
        {
            Assert.AreEqual("qps-ploc", lang, ignoreCase: true, CultureInfo.InvariantCulture);
            AssertPseudo(words);
        }
    }

    [TestMethod]
    public async Task ALanguageTheBuildHasNoWordsFor_IsPassedOver_ForTheNextTheBrowserNames()
    {
        var (lang, words, response) = await AskAsync("fr-CA, fr;q=0.9, qps-ploc;q=0.8, en;q=0.5");
        using (response)
        {
            Assert.AreEqual("qps-ploc", lang, ignoreCase: true, CultureInfo.InvariantCulture);
            AssertPseudo(words);
        }
    }

    [TestMethod]
    public async Task ABrowserPreferringEnglish_IsGivenEnglish_ThoughItNamesAnotherAfter()
    {
        var (lang, words, response) = await AskAsync("en-GB, qps-ploc;q=0.5");
        using (response)
        {
            Assert.AreEqual("en", lang);
            CollectionAssert.AreEquivalent(PageResx().ToList(), words.ToList());
        }
    }

    [TestMethod]
    public async Task TheBrowsersPreference_IsReadByItsWeights_NotByTheOrderTheyAreWritten()
    {
        var (lang, _, response) = await AskAsync("en;q=0.4, qps-ploc;q=0.9");
        using (response)
        {
            Assert.AreEqual("qps-ploc", lang, ignoreCase: true, CultureInfo.InvariantCulture);
        }
    }

    [TestMethod]
    public async Task ALanguageTheBrowserRefuses_IsNeverGiven()
    {
        var (lang, _, response) = await AskAsync("qps-ploc;q=0, fr");
        using (response)
        {
            Assert.AreEqual("en", lang);
        }
    }

    [TestMethod]
    public async Task ATagNoCultureAnswersTo_IsPassedOver()
    {
        var (lang, _, response) = await AskAsync("*, x-nonsense-tag-of-no-culture, qps-ploc;q=0.5");
        using (response)
        {
            Assert.AreEqual("qps-ploc", lang, ignoreCase: true, CultureInfo.InvariantCulture);
        }
    }

    [TestMethod]
    public async Task TheWords_AreAskedForAgainEachTime_AndVaryWithTheLanguageAskedFor()
    {
        var (_, _, response) = await AskAsync("qps-ploc");
        using (response)
        {
            Assert.AreEqual("text/javascript", response.Content.Headers.ContentType?.MediaType);
            Assert.AreEqual("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.IsTrue(response.Headers.CacheControl?.NoCache, "the words are kept without being asked for again");
            CollectionAssert.Contains(response.Headers.Vary.ToList(), "Accept-Language");
        }
    }

    [GeneratedRegex(@"^export const lang = (""[^""\r\n]*"");$", RegexOptions.Multiline)]
    private static partial Regex LangExport();

    [GeneratedRegex(@"^export const words = (\{.*\});$", RegexOptions.Multiline)]
    private static partial Regex WordsExport();

    [GeneratedRegex("[A-Za-z]")]
    private static partial Regex AsciiLetter();
}
