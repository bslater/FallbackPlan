using System.Globalization;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// The lines the service says in an answer are kept both ways (NFR-UX-002,
/// ADR-0238 Amendment 9): each as a plain reader prints it, and in the parts a
/// page marks, in the same order. A line its parts are given for keeps them,
/// and joined they are the line; a line said whole is one part, in the
/// language words said now are in.
/// </summary>
[TestClass]
public sealed class SaidLinesTests
{
    private const string Quoted = "⟦Ţĥé ðîšķ ŵàš ƒûļļ.⟧";

    [TestMethod]
    public void LinesSaidWholeAndInParts_AreKeptInOrder_EachLineItsPartsJoined()
    {
        var quoting = new[] { new SaidPart("docs -> vault: failed — ", "en"), new SaidPart(Quoted, "qps-ploc") };
        var granted = new SaidPart[] { new("docs: ", "en"), new("destination 'vault' did not converge: ", "en"), new("Unavailable", null) };
        string[] passed = ["docs: 1 snapshot tombstoned", "docs: nothing to sweep"];

        var said = InCulture("en-GB", () =>
        {
            var lines = new SaidLines();
            lines.Add("docs -> vault: already syncing");
            lines.Add(quoting);
            lines.AddRange(passed);
            lines.AddRange([granted]);
            return lines;
        });

        CollectionAssert.AreEqual(
            new[]
            {
                "docs -> vault: already syncing",
                $"docs -> vault: failed — {Quoted}",
                "docs: 1 snapshot tombstoned",
                "docs: nothing to sweep",
                "docs: destination 'vault' did not converge: Unavailable",
            },
            said.Lines.ToArray());
        Assert.HasCount(5, said.Parts);
        CollectionAssert.AreEqual(new[] { new SaidPart("docs -> vault: already syncing", "en") }, said.Parts[0].ToArray());
        CollectionAssert.AreEqual(quoting, said.Parts[1].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("docs: 1 snapshot tombstoned", "en") }, said.Parts[2].ToArray());
        CollectionAssert.AreEqual(new[] { new SaidPart("docs: nothing to sweep", "en") }, said.Parts[3].ToArray());
        CollectionAssert.AreEqual(granted, said.Parts[4].ToArray());
    }

    [TestMethod]
    public void ALineSaidWhole_IsInTheLanguageItWasSaidIn_NotTheOneItIsReadIn()
    {
        var lines = InCulture("qps-ploc", () =>
        {
            var said = new SaidLines();
            said.Add("⟦ðöçš: ñöţĥîñĝ ţö šŵééþ⟧");
            return said;
        });

        var part = Assert.ContainsSingle(Assert.ContainsSingle(lines.Parts));
        Assert.AreEqual("qps-ploc", part.Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("⟦ðöçš: ñöţĥîñĝ ţö šŵééþ⟧", Assert.ContainsSingle(lines.Lines));
    }

    [TestMethod]
    public void NothingSaid_IsNoLineAndNoPart()
    {
        var lines = new SaidLines();

        Assert.IsEmpty(lines.Lines);
        Assert.IsEmpty(lines.Parts);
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
