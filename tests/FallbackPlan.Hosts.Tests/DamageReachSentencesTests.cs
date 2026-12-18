using FallbackPlan.Agent;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What damaged objects reach is said in whole sentences, and in one whole
/// clause for verify-destination's line, one for each case the trace chooses
/// between (NFR-UX-002, ADR-0031 Amendment 18): the files the damage reaches,
/// the snapshots' directory structure, both, what could not be traced, or
/// nothing at all.
/// </summary>
/// <remarks>
/// The words once joined a phrase for the files and one for the structure
/// with "and", put "They are" in front for a notice, and added what could not
/// be traced after a semicolon in the line. Each case is now a resource of its
/// own, the counts in holes. Which snapshots and files damage reaches is held
/// by <see cref="DamageScopeTests"/>; this class does not establish FR-VER-005.
/// The counts differ from one another so that a count said in another's hole
/// reads wrong.
/// </remarks>
[TestClass]
public sealed class DamageReachSentencesTests
{
    private const string Untraced =
        "4 of them this installation cannot trace to any snapshot, so every snapshot held there is counted as needing them";

    [TestMethod]
    public void DamageNothingNeeds_IsSaidSo()
    {
        Assert.AreEqual("No snapshot this installation lists needs them.", DamageReachText.Sentences(Reach()));
        Assert.AreEqual("needed by no snapshot this installation lists", DamageReachText.Clause(Reach()));
    }

    [TestMethod]
    public void DamageFilesNeed_SaysHowManySnapshotsAndFiles()
    {
        Assert.AreEqual(
            "They are needed by 3 snapshot(s), for 5 file(s).", DamageReachText.Sentences(Reach(snapshots: 3, files: 5)));
        Assert.AreEqual("needed by 3 snapshot(s), for 5 file(s)", DamageReachText.Clause(Reach(snapshots: 3, files: 5)));
    }

    [TestMethod]
    public void DamageADirectoryStructureNeeds_SaysHowManySnapshotsItHolds()
    {
        Assert.AreEqual(
            "They are needed by 3 snapshot(s), for the directory structure of 2 of them.",
            DamageReachText.Sentences(Reach(snapshots: 3, structures: 2)));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for the directory structure of 2 of them",
            DamageReachText.Clause(Reach(snapshots: 3, structures: 2)));
    }

    [TestMethod]
    public void DamageBothNeed_SaysTheFilesAndTheStructure()
    {
        Assert.AreEqual(
            "They are needed by 3 snapshot(s), for 5 file(s), and for the directory structure of 2 of them.",
            DamageReachText.Sentences(Reach(snapshots: 3, files: 5, structures: 2)));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for 5 file(s), and for the directory structure of 2 of them",
            DamageReachText.Clause(Reach(snapshots: 3, files: 5, structures: 2)));
    }

    [TestMethod]
    public void DamageNotTraced_IsCountedAsNeededByEverySnapshot()
    {
        Assert.AreEqual(Untraced + ".", DamageReachText.Sentences(Reach(untraced: 4)));
        Assert.AreEqual(Untraced, DamageReachText.Clause(Reach(untraced: 4)));
    }

    [TestMethod]
    public void DamagePartlyTraced_SaysWhatWasTracedAndWhatWasNot()
    {
        Assert.AreEqual(
            "They are needed by 3 snapshot(s), for 5 file(s). " + Untraced + ".",
            DamageReachText.Sentences(Reach(snapshots: 3, files: 5, untraced: 4)));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for 5 file(s); " + Untraced,
            DamageReachText.Clause(Reach(snapshots: 3, files: 5, untraced: 4)));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for the directory structure of 2 of them; " + Untraced,
            DamageReachText.Clause(Reach(snapshots: 3, structures: 2, untraced: 4)));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for 5 file(s), and for the directory structure of 2 of them; " + Untraced,
            DamageReachText.Clause(Reach(snapshots: 3, files: 5, structures: 2, untraced: 4)));
    }

    [TestMethod]
    public void FilesTheTraceNamed_AreWithheld_InTheSentencesButNotInTheLine()
    {
        var reach = Reach(snapshots: 3, files: 5, structures: 2, untraced: 4, sample: 2);

        Assert.AreEqual(
            "They are needed by 3 snapshot(s), for 5 file(s), and for the directory structure of 2 of them. "
            + Untraced + ". Which files they are is shown only to someone who unlocks the set with its passphrase.",
            DamageReachText.Sentences(reach));
        Assert.AreEqual(
            "needed by 3 snapshot(s), for 5 file(s), and for the directory structure of 2 of them; " + Untraced,
            DamageReachText.Clause(reach));
    }

    private static DamageReach Reach(int snapshots = 0, int files = 0, int structures = 0, int untraced = 0, int sample = 0) =>
        new(
            new HashSet<string>(Enumerable.Range(0, snapshots).Select(index => $"snapshot-{index}"), StringComparer.Ordinal),
            files,
            [.. Enumerable.Range(0, sample).Select(index => $"docs/{index}.txt")],
            structures,
            untraced);
}
