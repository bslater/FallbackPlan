namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Why a capture rule is refused is one whole clause for each defect, and a
/// set's refusal names the rule with its kind in one whole sentence
/// (NFR-UX-002, ADR-0031 Amendment 33).
/// </summary>
/// <remarks>
/// Each defect was a literal of the domain project's, and a set's refusal
/// took the rule's kind as a word. Each is now a resource of the domain
/// project's own, with the rule and the regular expression engine's own
/// complaint in holes. Which rules are refused is the rules-v1 dialect's
/// (specification 06 §7.1; ADR-0024), held by <see cref="PathRulesTests"/>.
/// </remarks>
[TestClass]
public sealed class PathRuleSentencesTests
{
    [TestMethod]
    public void EachDefectOfAGlob_IsOneClause()
    {
        Assert.AreEqual("the empty rule is invalid", DefectOf(string.Empty));
        Assert.AreEqual("a rule with an empty component (leading /, trailing /, or //) is invalid", DefectOf("a//b"));
        Assert.AreEqual("** is valid only as a complete component", DefectOf("a**b"));
    }

    [TestMethod]
    public void EachDefectOfARegularExpression_IsOneClause()
    {
        Assert.AreEqual("the empty rule is invalid", DefectOf("re:"));
        Assert.AreEqual("a rule with an empty component (leading /, trailing /, or //) is invalid", DefectOf("re:a//b"));
        Assert.AreEqual("a trailing backslash is invalid", DefectOf("re:a\\"));
        Assert.AreEqual(
            "backslash-alphanumeric escapes (shorthand classes, backreferences) are outside the rules-v1 subset",
            DefectOf("re:\\d"));
        Assert.AreEqual("anchors are outside the rules-v1 subset — rules are implicitly anchored", DefectOf("re:^a"));
        Assert.AreEqual("(?...) constructs are outside the rules-v1 subset", DefectOf("re:(?i)a"));
        Assert.AreEqual("an unescaped { must open a counted quantifier", DefectOf("re:a{x"));
        Assert.AreEqual("an unescaped } outside a quantifier is invalid", DefectOf("re:a}"));
        Assert.AreEqual("an unterminated character class is invalid", DefectOf("re:[a"));
        Assert.StartsWith("the pattern does not compile: ", DefectOf("re:a{2,1}"), StringComparison.Ordinal);
    }

    [TestMethod]
    public void ASetsRefusal_NamesEachRuleWithItsKind()
    {
        Assert.IsFalse(PathRuleSet.TryCreate([string.Empty], ["a**b"], caseSensitive: true, out _, out var defects));
        CollectionAssert.AreEqual(
            new[]
            {
                "include rule '': the empty rule is invalid",
                "exclude rule 'a**b': ** is valid only as a complete component",
            },
            defects.ToArray());
    }

    private static string DefectOf(string rule)
    {
        Assert.IsFalse(PathRule.TryCreate(rule, caseSensitive: true, out _, out var defect), rule);
        return defect!;
    }
}
