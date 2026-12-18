using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Why a destination is left behind where the set's newest backup is held
/// whole only elsewhere, at destinations that could not be read, is one whole
/// clause for each case it chooses between (NFR-UX-002, ADR-0031 Amendment
/// 17): one holder or several, with the reasons the peers among them gave or
/// without.
/// </summary>
/// <remarks>
/// The reason once joined the holders' names with "and" and added the peers'
/// reasons as a clause only when there were any. Each case is now a resource
/// of its own, the names and the reasons in holes. Where a sync is left behind
/// for this reason is held by <see cref="SyncSourceTests"/>; this class does
/// not establish FR-DEST-014.
/// </remarks>
[TestClass]
public sealed class HeldElsewhereSentencesTests
{
    [TestMethod]
    public void OneHolder_IsNamed_WithTheReasonItGaveWhereItGaveOne()
    {
        Assert.AreEqual(
            "the set's newest backup is held whole only at 'vault-two', which could not be read; "
            + "this destination is brought current from there once it answers",
            SyncSource.HeldElsewhere(["vault-two"], []));
        Assert.AreEqual(
            "the set's newest backup is held whole only at 'friend', which could not be read "
            + "('friend': the peer did not answer); this destination is brought current from there once it answers",
            SyncSource.HeldElsewhere(["friend"], ["'friend': the peer did not answer"]));
    }

    [TestMethod]
    public void SeveralHolders_AreNamedEach_WithTheReasonsTheyGaveWhereTheyGaveAny()
    {
        Assert.AreEqual(
            "the set's newest backup is held whole only at 'friend', 'vault-two', none of which could be read; "
            + "this destination is brought current from one of them once it answers",
            SyncSource.HeldElsewhere(["friend", "vault-two"], []));
        Assert.AreEqual(
            "the set's newest backup is held whole only at 'friend', 'cousin', none of which could be read "
            + "('friend': refused; 'cousin': the peer did not answer); "
            + "this destination is brought current from one of them once it answers",
            SyncSource.HeldElsewhere(["friend", "cousin"], ["'friend': refused", "'cousin': the peer did not answer"]));
    }
}
