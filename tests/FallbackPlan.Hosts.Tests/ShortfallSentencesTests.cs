using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a destination still lacks after a sync is one whole clause for each
/// case it chooses between (NFR-UX-002, ADR-0031 Amendment 18): the newest
/// backup short, with its record held back or not and older backups held
/// back beside it or not, or only older backups short.
/// </summary>
/// <remarks>
/// The reason once added "its record was not sent" and the older backups'
/// record as phrases between the newest backup's shortfall and what follows
/// from it. Each case is now a resource of its own, the counts and the first
/// blob in holes. When a sync is left short, and what it holds back, is held
/// by <see cref="InSyncClosureTests"/>; this class does not establish
/// FR-DEST-004. The counts differ from one another so that a count said in
/// another's hole reads wrong.
/// </remarks>
[TestClass]
public sealed class ShortfallSentencesTests
{
    private const string Newest =
        "the newest backup needs 2 blob(s) this destination does not hold and the sync could not copy from what it "
        + "read, first blob b1; ";

    [TestMethod]
    public void ADestinationLackingNothing_HasNoShortfall()
    {
        Assert.IsNull(SyncCount.ShortfallOf(null, withheld: false, olderWithheld: 0, olderLacking: []));
        Assert.IsNull(SyncCount.ShortfallOf(new SnapshotClosure([]), withheld: false, olderWithheld: 0, olderLacking: []));
    }

    [TestMethod]
    public void TheNewestBackupShort_SaysWhetherItsRecordWasHeldBack()
    {
        Assert.AreEqual(
            Newest + "it is not in sync until it holds them",
            SyncCount.ShortfallOf(Closure(), withheld: false, olderWithheld: 0, olderLacking: []));
        Assert.AreEqual(
            Newest + "its record was not sent, so the destination does not list it, and it is not in sync until it "
            + "holds them",
            SyncCount.ShortfallOf(Closure(), withheld: true, olderWithheld: 0, olderLacking: []));
    }

    [TestMethod]
    public void TheNewestBackupShort_SaysTheOlderBackupsHeldBackBesideIt()
    {
        Assert.AreEqual(
            Newest + "the record of 3 older backup(s) the pass carried, short too, was not sent; it is not in sync "
            + "until it holds them",
            SyncCount.ShortfallOf(Closure(), withheld: false, olderWithheld: 3, olderLacking: ["o2", "o1"]));
        Assert.AreEqual(
            Newest + "its record was not sent, so the destination does not list it, and the record of 3 older "
            + "backup(s) the pass carried, short too, was not sent; it is not in sync until it holds them",
            SyncCount.ShortfallOf(Closure(), withheld: true, olderWithheld: 3, olderLacking: ["o2", "o1"]));
    }

    [TestMethod]
    public void OnlyOlderBackupsShort_SaysHowManyAndWhatTheyNeed()
    {
        Assert.AreEqual(
            "3 older backup(s) the pass carried need 4 blob(s) this destination does not hold and the sync could not "
            + "copy from what it read, first blob o1; their record was not sent, so the destination does not list "
            + "them, and it is not in sync until it holds them",
            SyncCount.ShortfallOf(null, withheld: false, olderWithheld: 3, olderLacking: ["o4", "o2", "o3", "o1"]));
    }

    private static SnapshotClosure Closure() => new(["b2", "b1"]);
}
