using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// The page names its words by key and writes none of the shell's itself
/// (NFR-UX-002, ADR-0237 §3 and §6): every key the page's markup or script
/// names is a word of <c>Page.resx</c>, every word there is named by the
/// page, and the link past the bar and the bar itself hold no words and no
/// control's name of their own, only the product's name and glyphs a word
/// names. Each view is named by a word rather than in English (ADR-0237
/// Amendment 1), and each gate writes no words of its own (ADR-0237
/// Amendment 21). The page is declared in its words' language by the script
/// that says them, so no part of the markup marks a language of its own
/// (ADR-0237 Amendment 26).
/// </summary>
[TestClass]
public sealed partial class ConsolePageWordsTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FallbackPlan.slnx")))
        {
            directory = directory.Parent!;
        }

        Assert.IsNotNull(directory, "the repository root (FallbackPlan.slnx) was not found above the test assembly");
        return directory.FullName;
    }

    private static string Web(params string[] parts) =>
        File.ReadAllText(Path.Combine([Root(), "src", "FallbackPlan.Web", .. parts]));

    private static HashSet<string> PageResxKeys() =>
        XDocument.Parse(Web("Resources", "Page.resx")).Root!.Elements("data")
            .Select(data => (string)data.Attribute("name")!).ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> NamedKeys()
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match markup in MarkupKey().Matches(Web("wwwroot", "index.html")))
        {
            named.Add(markup.Groups[1].Value);
        }

        var script = Web("wwwroot", "app.js");
        foreach (Match said in ScriptKey().Matches(script))
        {
            named.Add(said.Groups[1].Value);
        }

        // A word that says a count is named by its key, and has a form for
        // each plural category; English has one and other.
        foreach (Match said in CountedKey().Matches(script))
        {
            named.Add(said.Groups[1].Value + "_one");
            named.Add(said.Groups[1].Value + "_other");
        }

        return named;
    }

    private static string Element(string html, Regex opening, string tag)
    {
        var open = opening.Match(html);
        Assert.IsTrue(open.Success, $"index.html no longer holds {opening}");
        var close = html.IndexOf($"</{tag}>", open.Index, StringComparison.Ordinal);
        Assert.IsGreaterThan(open.Index, close, $"the {tag} opened by {open.Value} is never closed");
        return html[open.Index..(close + tag.Length + 3)];
    }

    [TestMethod]
    public void EveryWordThePageNames_IsInItsResx()
    {
        var missing = NamedKeys().Except(PageResxKeys()).Order(StringComparer.Ordinal).ToList();
        Assert.IsEmpty(missing, "the page names words its Page.resx lacks: " + string.Join(", ", missing));
    }

    [TestMethod]
    public void EveryWordInItsResx_IsNamedByThePage()
    {
        var unsaid = PageResxKeys().Except(NamedKeys()).Order(StringComparer.Ordinal).ToList();
        Assert.IsEmpty(unsaid, "its Page.resx holds words the page never says: " + string.Join(", ", unsaid));
    }

    [TestMethod]
    public void TheLinkPastTheBar_AndTheBar_WriteNoWordsOfTheirOwn()
    {
        var html = Web("wwwroot", "index.html");
        foreach (var part in new[] { Element(html, SkipLink(), "a"), Element(html, Bar(), "header") })
        {
            Assert.DoesNotMatchRegex(OwnName(), part, $"a control names itself in English: {part}");

            var text = Tag().Replace(BrandName().Replace(part, " "), " ");
            text = Entity().Replace(text, " ");
            Assert.DoesNotMatchRegex(Letters(), text, $"the shell writes words of its own: {text.Trim()}");
        }
    }

    [TestMethod]
    [DataRow("view-notices")]
    [DataRow("view-jobs")]
    [DataRow("view-snapshots")]
    [DataRow("view-diagnostics")]
    [DataRow("view-maintenance")]
    [DataRow("view-overview")]
    [DataRow("view-config")]
    public void AView_IsNamedByAWord(string view)
    {
        var html = Web("wwwroot", "index.html");
        var section = Regex.Match(html, $@"<section[^>]*\bid=""{view}""[^>]*>");
        Assert.IsTrue(section.Success, $"index.html no longer holds the section {view}");
        Assert.DoesNotMatchRegex(OwnName(), section.Value, $"the view names itself in English: {section.Value}");
        Assert.Contains(" data-say-aria=", section.Value, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\bdata-say(?:-label|-aria|-html)?=""([^""]+)""")]
    private static partial Regex MarkupKey();

    [GeneratedRegex(@"\b(?:word|wordHtml)\(""([^""]+)""")]
    private static partial Regex ScriptKey();

    [GeneratedRegex(@"\b(?:counted|countedHtml)\([^,]+,\s*""([^""]+)""")]
    private static partial Regex CountedKey();

    [TestMethod]
    [DataRow("gate")]
    [DataRow("setup")]
    [DataRow("signin")]
    public void AGate_WritesNoWordsOfItsOwn(string gate)
    {
        var html = Web("wwwroot", "index.html");
        var part = Element(html, new Regex($@"<div class=""gate"" id=""{gate}""[^>]*>"), "div");

        var text = Entity().Replace(Tag().Replace(part, " "), " ");
        Assert.DoesNotMatchRegex(Letters(), text, $"the gate writes words of its own: {text.Trim()}");
    }

    [TestMethod]
    public void NoPartOfTheMarkup_MarksALanguageOfItsOwn()
    {
        var html = Web("wwwroot", "index.html");
        var marks = PartLanguage().Matches(html).Select(mark => mark.Value).ToList();
        Assert.IsEmpty(marks, "a part of the markup marks a language of its own: " + string.Join(", ", marks));
        Assert.DoesNotContain(" data-words", html, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"<(?!html\b)[a-z][^>]*\blang=")]
    private static partial Regex PartLanguage();

    [GeneratedRegex(@"<a class=""skip-link""[^>]*>")]
    private static partial Regex SkipLink();

    [GeneratedRegex(@"<header class=""topbar""[^>]*>")]
    private static partial Regex Bar();

    [GeneratedRegex(@"\s(?:title|aria-label)=""")]
    private static partial Regex OwnName();

    [GeneratedRegex(@"<h1 class=""brand-name"">FallbackPlan</h1>")]
    private static partial Regex BrandName();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"&\w+;")]
    private static partial Regex Entity();

    [GeneratedRegex("[A-Za-z]{2,}")]
    private static partial Regex Letters();
}
