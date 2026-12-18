using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Filesystem;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a run's result says, and why a set's next backup walks in full, is
/// said in whole sentences (NFR-UX-002, ADR-0031 Amendment 16).
/// </summary>
/// <remarks>
/// A run's counts take one of four sentences, by whether folders went unwalked
/// and whether online-only files were left, rather than clauses appended in
/// the code. What it read live, what it is behind on and which destinations a
/// skipped run tried are reasons from elsewhere, each a hole after the run's
/// own words. A backup's runs are held where they run, in
/// <see cref="ChangeJournalRunTests"/>, <see cref="LeaveOnlineOnlyTests"/>,
/// <see cref="ScheduledSkipTests"/> and <see cref="ServiceTests"/>; this class does not establish FR-SNP-011
/// or FR-DEST-015.
/// </remarks>
[TestClass]
public sealed class RunResultSentencesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "run-result-root");

    private static readonly byte[] Prior = [.. Enumerable.Repeat((byte)0xab, 32)];

    private static readonly BackupSetConfiguration Set = new()
    {
        Id = new string('a', 32),
        Name = "docs",
        Roots = [new BackupRootConfiguration { Path = Root }],
    };

    [TestMethod]
    public void AMissingRoot_IsNamed_AndSeveralAreNamedTogether()
    {
        Assert.AreEqual("root '/r/docs' does not exist", BackupRunner.MissingRoots(["/r/docs"]));
        Assert.AreEqual(
            "roots do not exist: '/r/docs', '/r/photos'", BackupRunner.MissingRoots(["/r/docs", "/r/photos"]));
    }

    [TestMethod]
    public void ARunsCounts_TakeOneSentenceOfFour()
    {
        Assert.AreEqual("12 file(s), 9 unchanged", BackupRunner.Summary(12, 9, 0, 0, []));
        Assert.AreEqual(
            "12 file(s), 9 unchanged, 3 folder(s) not walked", BackupRunner.Summary(12, 9, 3, 0, []));
        Assert.AreEqual(
            "12 file(s), 9 unchanged; 4 online-only file(s) left to their cloud provider",
            BackupRunner.Summary(12, 9, 0, 4, []));
        Assert.AreEqual(
            "12 file(s), 9 unchanged, 3 folder(s) not walked; 4 online-only file(s) left to their cloud provider",
            BackupRunner.Summary(12, 9, 3, 4, []));
    }

    [TestMethod]
    public void WhatARunReadLive_FollowsItsCounts_OneReasonAtATime()
    {
        Assert.AreEqual(
            "12 file(s), 9 unchanged; read live: the volume takes no snapshot",
            BackupRunner.Summary(12, 9, 0, 0, ["the volume takes no snapshot"]));
        Assert.AreEqual(
            "12 file(s), 9 unchanged, 3 folder(s) not walked; read live: first; read live: second",
            BackupRunner.Summary(12, 9, 3, 0, ["first", "second"]));
    }

    [TestMethod]
    public void ACancelledRun_SaysItWasAsked()
    {
        Assert.AreEqual("cancelled by request", BackupRunner.Cancelled);
    }

    [TestMethod]
    public void APartialRun_CountsItsFailures_AndWhatItReadLive()
    {
        Assert.AreEqual("partial: 2 failure(s)", BackupRunner.Partial(2, []));
        Assert.AreEqual("partial: 2 failure(s); read live: why", BackupRunner.Partial(2, ["why"]));
    }

    [TestMethod]
    public void ARunBehind_SaysWhatItKept_AfterItsOwnWords()
    {
        Assert.AreEqual(
            "12 file(s), 9 unchanged; behind: 2 online-only file(s) not downloaded keep the version backed up before",
            BackupRunner.Behind(
                "12 file(s), 9 unchanged",
                "2 online-only file(s) not downloaded keep the version backed up before"));
    }

    [TestMethod]
    public void ASkippedRun_SaysWhatItTried_WhenItTriedAny()
    {
        Assert.AreEqual(
            "skipped: no destination was reachable. The set's next scheduled time tries again.",
            BackupRunner.Skipped([]));
        Assert.AreEqual(
            "skipped: no destination was reachable — vault: not attached; cloud: refused. "
            + "The set's next scheduled time tries again.",
            BackupRunner.Skipped(["vault: not attached", "cloud: refused"]));
    }

    [TestMethod]
    public void ASetWithNoBackup_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual(
            "the set has no backup yet",
            ChangeHints.WhatChanged(new NamingJournal("sub"), Kept(), Set, prior: null, Now).WalksInFullBecause);
    }

    [TestMethod]
    public void ASetWhoseLastBackupKeptNoPlace_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual("its last backup kept no place in the change journal", Because(kept: null));
    }

    [TestMethod]
    public void PlacesKeptByAnotherBackup_WalkInFull_AndSaySo()
    {
        Assert.AreEqual(
            "the places kept in the change journal are another backup's",
            Because(Kept() with { SnapshotId = new string('c', 64) }));
    }

    [TestMethod]
    public void ASetThatNoLongerLeavesOnlineOnlyFiles_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual(
            "it left online-only files to their provider, and no longer does",
            Because(Kept() with { LeftOnlineOnly = true }));
    }

    [TestMethod]
    public void ASetWhoseFullWalkIsDue_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual(
            "its full walk is due", Because(Kept() with { LastFullWalk = Ms(Now.AddDays(-8)) }));
    }

    [TestMethod]
    public void ASetWhoseFoldersChanged_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual(
            "its folders changed since its last backup",
            Because(Kept() with { Places = [(Path.Combine(Path.GetTempPath(), "elsewhere"), Place)] }));
    }

    [TestMethod]
    public void AJournalInDoubt_WalksInFull_AndSaysSo()
    {
        Assert.AreEqual(
            "the change journal cannot say what changed", Because(Kept(), journal: new DoubtingJournal()));
    }

    [TestMethod]
    public void AJournalThatAnswers_GivesNoReason()
    {
        var changes = ChangeHints.WhatChanged(new NamingJournal("sub"), Kept(), Set, Prior, Now);

        Assert.IsNull(changes.WalksInFullBecause);
        Assert.IsNotNull(changes.Folders);
    }

    private static readonly JournalPosition Place = new("vol", 7, 100);

    private static KeptJournalPlaces Kept() =>
        new(Convert.ToHexStringLower(Prior), Ms(Now), [(Root, Place)]);

    private static string? Because(KeptJournalPlaces? kept, IChangeJournal? journal = null) =>
        ChangeHints.WhatChanged(journal ?? new NamingJournal("sub"), kept, Set, Prior, Now).WalksInFullBecause;

    private static ulong Ms(DateTimeOffset at) => (ulong)at.ToUnixTimeMilliseconds();

    /// <summary>A journal that gives a place for every folder and never says what changed since one.</summary>
    private sealed class DoubtingJournal : IChangeJournal
    {
        public JournalPosition? PositionOf(string folder) => Place;

        public IReadOnlyList<ChangedFolder>? ChangedSince(JournalPosition since, IReadOnlyCollection<string> roots) =>
            null;
    }
}
