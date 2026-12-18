using FallbackPlan.Agent;
using FallbackPlan.Protocol;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a peer exchange gives as its reason is whole words of its own: why a
/// peer would not take a replacement, why it cannot be dialled, why it
/// stopped part-way and why a destination cannot store (NFR-UX-002, ADR-0031
/// Amendment 12).
/// </summary>
/// <remarks>
/// Each reason stands where another sentence leaves a hole after a colon,
/// so each is one whole clause, and what it says of a destination is the
/// destination's name in a hole of its own. Why a receipt is refused is
/// read whole where each check is held, in
/// <see cref="DeletionReceiptVerificationTests"/> and
/// <see cref="ReplicationReceiptVerificationTests"/>; this class does not
/// establish FR-DEST-004.
/// </remarks>
[TestClass]
public sealed class ExchangeReasonsTests
{
    [TestMethod]
    public void APeerThatWouldNotTakeAReplacement_SaysWhyInOneWholeClause()
    {
        Assert.AreEqual(
            "destination 'offsite' would not take a replacement: its own check finds its copy whole, so what it "
            + "holds is a well-formed blob other than the one sealed under that key, which only the repository's "
            + "keys can tell",
            PeerRepairTarget.Refusal("offsite", RepairVerdictCode.Intact));
        Assert.AreEqual(
            "destination 'offsite' would not take a replacement: its copy is not the length of the blob that was "
            + "sealed, so nothing left on it says which blob a replacement must be",
            PeerRepairTarget.Refusal("offsite", RepairVerdictCode.LengthDiffers));
        Assert.AreEqual(
            "destination 'offsite' would not take a replacement: its copy no longer states the locator of the blob "
            + "that was sealed, so the damage reaches the locator itself",
            PeerRepairTarget.Refusal("offsite", RepairVerdictCode.Unmatched));
        Assert.AreEqual(
            "destination 'offsite' could not be asked to take a replacement: the session ended",
            PeerRepairTarget.Unasked("offsite", new IOException("the session ended")));
    }

    [TestMethod]
    public void APeerNotPaired_IsRefusedByItsFingerprint()
    {
        Assert.AreEqual(
            "no pairing matches fingerprint 'ab:cd' — pair with the peer first", PeerAddress.NotPaired("ab:cd"));
    }

    [TestMethod]
    public void APeerOrADestinationThatFailsPartWay_SaysWhichInOneWholeClause()
    {
        var reset = new IOException("the connection was reset");

        Assert.AreEqual(
            "peer 'offsite', which the set's newest backup is read from, stopped answering: the connection was reset",
            PeerFilledObjectStore.StoppedAnswering("offsite", reset).Message);
        Assert.AreEqual(
            "Peer destination 'offsite': the connection was reset", PeerShipStore.Fault("offsite", reset).Message);
        Assert.AreEqual(
            "The destination cannot store: the disk is full",
            ReplicationResponder.CannotStore(new IOException("the disk is full")).Message);
    }

    [TestMethod]
    public void AReceiptWithNothingToHoldItAgainst_SaysSo()
    {
        Assert.AreEqual(
            "this commander had nothing to verify it against", ReplicationInitiator.NothingToVerifyAgainst);
    }

    [TestMethod]
    public void AReceiptThatCannotBeFiledHere_IsCarriedApartFromTheOther_InItsOwnWords()
    {
        var outcome = new ReplicationResponder.Outcome(
            "aa", 1, ReplicationReceiptFilingProblem: "access denied", DeletionReceiptFilingProblem: "disk full");

        Assert.AreEqual("access denied", outcome.ReplicationReceiptFilingProblem);
        Assert.AreEqual("disk full", outcome.DeletionReceiptFilingProblem);
    }
}
