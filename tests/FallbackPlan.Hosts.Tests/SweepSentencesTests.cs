using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a deep sweep says, in each of the cases it chooses between, is whole
/// sentences of its own (NFR-UX-002, ADR-0031 Amendment 10).
/// </summary>
/// <remarks>
/// A sweep's notice once set a clause of where it stopped inside the
/// sentence that named the destination, and its finding joined what was
/// replaced, what could not be, and why it stays, by conditions into one
/// sentence. Each case is now whole words of its own, one resource each,
/// so a translation reads each as a person does. The sweeps that say these
/// are held where they run (FR-VER-003, FR-VER-005, ADR-0035); these name
/// the cases and the words each one says. This class does not establish
/// FR-VER-003 or FR-VER-005.
/// </remarks>
[TestClass]
public sealed class SweepSentencesTests
{
    private const string NothingAltered =
        " Nothing is known to be altered, and the sweep keeps trying, further apart each time; a device that will "
        + "not give back a backup's bytes is one to check.";

    private const string LocalClosing =
        " Its storage altered a backup once and may again: check the device, the filesystem, and anything else "
        + "that writes there before counting on it.";

    private const string PeerClosing = " Its storage altered a backup once and may again.";

    private const string Found = "destination 'vault' of set 'docs' was found holding ";

    [TestMethod]
    public void AStall_IsSaid_InWholeSentences_AtABlobOrAtTheReplica()
    {
        Assert.AreEqual(
            "The deep sweep of destination 'vault' of set 'docs' has stopped 3 times in a row at blob abc, which "
            + "would not read: the read timed out. Until it reads, what needs that blob cannot be restored from there."
            + NothingAltered,
            ReplicaSweepJob.StallNotice("vault", "docs", 3, "abc", "the read timed out"));
        Assert.AreEqual(
            "The deep sweep of destination 'vault' of set 'docs' could not read the replica 3 times in a row: access "
            + "denied. Nothing there is being re-read until it can." + NothingAltered,
            ReplicaSweepJob.StallNotice("vault", "docs", 3, stalledOn: null, "access denied"));
    }

    [TestMethod]
    public void APeerRefusingTheRetrievalSession_IsSaid_AsOneNotice()
    {
        Assert.AreEqual(
            "destination 'friend' of set 'docs' is to be re-read every 30 day(s), but it would not serve the "
            + "retrieval session this installation reads a peer over (its build is older), so nothing there is being "
            + "re-read. Nothing is known to be wrong with what it holds. Upgrade that peer, or remove the cadence.",
            ReplicaSweepJob.RefusalNotice("friend", "docs", 30, "its build is older"));
    }

    [TestMethod]
    public void TheRowsReason_SaysWhatWasFound_AndWhetherAnyStands()
    {
        Assert.AreEqual(
            "deep verification found 2 damaged object(s): blob x failed its hash; each was replaced from a sound "
            + "copy and re-verified, and the next sync re-checks the destination",
            ReplicaSweepJob.DamageReason(2, "blob x failed its hash.", outstanding: null));
        Assert.AreEqual(
            "deep verification found 2 damaged object(s): blob x failed its hash; "
            + DestinationSyncStore.DamageStatement(["k1", "k2"]),
            ReplicaSweepJob.DamageReason(2, "blob x failed its hash.", ["k1", "k2"]));
    }

    [TestMethod]
    public void AStoresFinding_SaysEachCase_InWholeSentences()
    {
        Assert.AreEqual(
            Found + "1 object(s) that no longer match what was sealed: blob k1 failed its hash. Each was replaced "
            + "from a sound copy (destination 'other') and re-verified where it landed, so the destination is whole "
            + "again." + LocalClosing,
            ReplicaSweepJob.StoreFinding(
                "vault", "docs", DestinationKind.LocalPath, ["blob k1 failed its hash."],
                [new ReplicaRepairOutcome("k1", "destination 'other'", "replaced")], reach: null));
        Assert.AreEqual(
            Found + "2 object(s) that no longer match what was sealed: blob k1 failed its hash; blob k2 failed its "
            + "hash. 1 were replaced from a sound copy (destination 'other') and re-verified; 1 could not be, because "
            + "no sound copy of them could be found (no copy holds it sound). Those bytes cannot be restored from "
            + "there until they are replaced. No snapshot this installation lists needs them." + LocalClosing,
            ReplicaSweepJob.StoreFinding(
                "vault", "docs", DestinationKind.LocalPath, ["blob k1 failed its hash.", "blob k2 failed its hash."],
                [
                    new ReplicaRepairOutcome("k1", "destination 'other'", "replaced"),
                    new ReplicaRepairOutcome("k2", RepairedFrom: null, "no copy holds it sound"),
                ],
                DamageReach.None));
        Assert.AreEqual(
            Found + "1 object(s) that no longer match what was sealed: blob k2 failed its hash. 1 could not be "
            + "replaced, because no sound copy of them could be found (no copy holds it sound). Those bytes cannot be "
            + "restored from there until they are replaced." + LocalClosing,
            ReplicaSweepJob.StoreFinding(
                "vault", "docs", DestinationKind.LocalPath, ["blob k2 failed its hash."],
                [new ReplicaRepairOutcome("k2", RepairedFrom: null, "no copy holds it sound")], reach: null));
    }

    [TestMethod]
    public void AStoresFinding_ClosesWithWhatItsKindAsksAPersonToCheck()
    {
        ReplicaRepairOutcome[] replaced = [new("k1", "destination 'other'", "replaced")];

        Assert.EndsWith(
            " The store altered a backup once and may again: check who else holds a key to the bucket, and the "
            + "provider's object lock or versioning, before counting on it.",
            ReplicaSweepJob.StoreFinding("vault", "docs", DestinationKind.S3, ["f"], replaced, reach: null),
            StringComparison.Ordinal);
        Assert.EndsWith(
            " The store altered a backup once and may again: check who else holds the account key or a shared access "
            + "signature for the container, and the account's immutability policies or versioning, before counting "
            + "on it.",
            ReplicaSweepJob.StoreFinding("vault", "docs", DestinationKind.AzureBlob, ["f"], replaced, reach: null),
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void APeersFinding_SaysEachCase_InWholeSentences()
    {
        Assert.AreEqual(
            Found + "1 object(s) that no longer match what was sealed: blob k1 failed its hash. Each was replaced "
            + "from a sound copy (destination 'vault2'), which the peer took because its own check of its copy found "
            + "it damaged too, and re-verified where it landed, so the replica there is whole again." + PeerClosing,
            ReplicaSweepJob.PeerFinding(
                "vault", "docs", "repo-1", ["blob k1 failed its hash."],
                [new ReplicaRepairOutcome("k1", "destination 'vault2'", "replaced")], takesRepair: true, reach: null,
                here: null));
        Assert.AreEqual(
            Found + "2 object(s) that no longer match what was sealed: blob k1 failed its hash; blob k2 failed its "
            + "hash. 1 were replaced from a sound copy (destination 'vault2') and re-verified where they landed. No "
            + "snapshot this installation lists needs them. No other copy of the set here holds them sound. What "
            + "remains could not be replaced from here (no copy holds it sound), so those bytes cannot be restored "
            + "from there until they are gone. Ask the owner of that machine to remove them from its replica of "
            + "repository repo-1: k2; the next sync sends them again whole." + PeerClosing,
            ReplicaSweepJob.PeerFinding(
                "vault", "docs", "repo-1", ["blob k1 failed its hash.", "blob k2 failed its hash."],
                [
                    new ReplicaRepairOutcome("k1", "destination 'vault2'", "replaced"),
                    new ReplicaRepairOutcome("k2", RepairedFrom: null, "no copy holds it sound"),
                ],
                takesRepair: true, DamageReach.None, new ReplicaSweepJob.SoundCopies(0, 1, [])));
        Assert.AreEqual(
            Found + "1 object(s) that no longer match what was sealed: blob k1 failed its hash. A peer's replica "
            + "cannot be repaired from here — that peer's build takes no repair, and this installation can read what "
            + "it holds but not replace it — so those bytes cannot be restored from there until they are gone. Ask "
            + "the owner of that machine to remove them from its replica of repository repo-1: k1; the next sync "
            + "sends them again whole." + PeerClosing,
            ReplicaSweepJob.PeerFinding(
                "vault", "docs", "repo-1", ["blob k1 failed its hash."],
                [new ReplicaRepairOutcome("k1", RepairedFrom: null, ReplicaSweepJob.PeerTakesNoRepair)],
                takesRepair: false, reach: null, here: null));
    }

    [TestMethod]
    public void WhereACopyHereHoldsThemSound_IsOneWholeSentence()
    {
        Assert.AreEqual(
            "No other copy of the set here holds them sound.", new ReplicaSweepJob.SoundCopies(0, 2, []).Sentence);
        Assert.AreEqual(
            "Every one of them is held sound by destination 'vault', which a restore of the set reads them from.",
            new ReplicaSweepJob.SoundCopies(2, 2, ["destination 'vault'"]).Sentence);
        Assert.AreEqual(
            "Every one of them is held sound by destination 'a' and destination 'b' and destination 'c', which a "
            + "restore of the set reads them from.",
            new ReplicaSweepJob.SoundCopies(2, 2, ["destination 'a'", "destination 'b'", "destination 'c'"]).Sentence);
        Assert.AreEqual(
            "1 of them are held sound by destination 'vault'; no copy here holds the rest sound.",
            new ReplicaSweepJob.SoundCopies(1, 2, ["destination 'vault'"]).Sentence);
    }

    [TestMethod]
    public void WhyADestinationIsNotSwept_NamesItsKind()
    {
        Assert.AreEqual("a Dropbox destination is not served yet", ReplicaSweepJob.NotSweptBecause(DestinationKind.Dropbox));
        Assert.AreEqual("that peer's build takes no repair", ReplicaSweepJob.PeerTakesNoRepair);
    }
}
