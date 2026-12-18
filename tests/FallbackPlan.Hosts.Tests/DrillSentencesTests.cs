using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// What a drill says, in each of the cases it chooses between, is whole
/// sentences of its own (NFR-UX-002, ADR-0031 Amendment 9).
/// </summary>
/// <remarks>
/// A drill's line once joined what its restores read to the files it
/// restored, and its note on a backup not yet proven joined how far the
/// check had got, and how many passes it had to go, into one sentence by
/// conditions. Each case is now whole words of its own, one resource each,
/// so a translation reads each as a person does. The drills that say these
/// are held where they run (FR-DRL-002, ADR-0199 Amendments 8, 11 and 16);
/// these name the cases and the words each one says, the failed drill's
/// notice among them. This class does not
/// establish FR-DRL-002.
/// </remarks>
[TestClass]
public sealed class DrillSentencesTests
{
    [TestMethod]
    public void ADrillsLine_IsOneWholeClause_ForEachOutcome()
    {
        Assert.AreEqual(
            "could not restore — the replica would not open",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(0, 0, "the replica would not open") { ReadBytes = 512 }));
        Assert.AreEqual(
            "passed, 3 file(s) proved — the limit.",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(3, 0, null, "the limit.")));
        Assert.AreEqual(
            "passed, 3 file(s) proved, reading 2048 byte(s) — the limit.",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(3, 0, null, "the limit.") { ReadBytes = 2_048 }));
        Assert.AreEqual(
            "restored 3 file(s) from its replica",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(3, 300, null)));
        Assert.AreEqual(
            "restored 3 file(s) from its replica, reading 2048 byte(s)",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(3, 300, null) { ReadBytes = 2_048 }));
        Assert.AreEqual(
            "passed — its newest snapshot holds no file to restore",
            RecoveryDrillJob.Describe(new RecoveryDrillJob.DrillOutcome(0, 0, null) { ReadBytes = 2_048 }));
    }

    [TestMethod]
    [DataRow(null, 0, 0, false, "Its check was under way.")]
    [DataRow("blobs/data/ab/cd", 1, 1, true, "Its check had failed at blobs/data/ab/cd.")]
    [DataRow(null, 10, 0, true, "Its check had proven 10 of 10 blobs.")]
    [DataRow(null, 9, 1, true, "Its check had proven 9 of 10 blobs, with at least 1 more pass to go.")]
    [DataRow(null, 3, 7, true, "Its check had proven 3 of 10 blobs, with at least 7 more passes to go.")]
    public void HowFarABackupsCheckHadGot_IsOneWholeSentence(string? failedAt, int proven, int left, bool counted, string said)
    {
        var ledger = Ledger("aa") with
        {
            ProvingFailedKey = failedAt,
            ProvingBlobsProven = counted ? proven : null,
            ProvingBlobsLeft = counted ? left : null,
        };

        Assert.AreEqual(said, RecoveryDrillJob.CheckOf(ledger, "aa", share: 1));
        Assert.IsNull(RecoveryDrillJob.CheckOf(ledger, "bb", share: 1), "a backup not under proof there has no check to say");
    }

    [TestMethod]
    public void ABackupNotYetProven_IsSaid_InWholeSentences_WithItsCheckAndTheStandingThere()
    {
        Assert.AreEqual(
            "The backup drilled, backup B, was not yet proven here. The newest backup proven here was backup A.",
            RecoveryDrillJob.NotYetProvenNote("backup B", check: null, provenName: "backup A"));
        Assert.AreEqual(
            "The backup drilled, backup B, was not yet proven here. Its check was under way. No backup was proven here yet.",
            RecoveryDrillJob.NotYetProvenNote("backup B", "Its check was under way.", provenName: null));
        Assert.AreEqual(
            "The newest backup, backup B, was not yet proven here. The drill restored the newest backup proven here, backup A.",
            RecoveryDrillJob.RestoredInsteadNote("backup B", check: null, "backup A"));
        Assert.AreEqual(
            "The newest backup, backup B, was not yet proven here. Its check was under way. "
            + "The drill restored the newest backup proven here, backup A.",
            RecoveryDrillJob.RestoredInsteadNote("backup B", "Its check was under way.", "backup A"));
    }

    [TestMethod]
    public void ASampledRestoreThatFailed_SaysItsFirstFailureWhereItHasOne()
    {
        Assert.AreEqual(
            "a sampled file restored partial — 1 failed: the sampled file would not write",
            RecoveryDrillJob.SampledRestoreFailed("partial", 1, "the sampled file would not write"));
        Assert.AreEqual(
            "a sampled file restored partial — 2 failed.",
            RecoveryDrillJob.SampledRestoreFailed("partial", 2, firstFailure: null));
    }

    [TestMethod]
    public void AFailedDrillsNotice_SaysItsFailure_AndWhoMaySeeTheFileWhereItFailedAtOne()
    {
        const string Said =
            "A restore drill against 'vault' could not bring back a file from set 'docs': the replica holds no snapshot "
            + "of this set. The destination may still hold every byte it was sent — a drill tests the path back, not the "
            + "copy out — so check this before you need it.";

        Assert.AreEqual(Said, RecoveryDrillJob.NoticeOf("vault", "docs", "the replica holds no snapshot of this set.", failedAtFile: false));
        Assert.AreEqual(
            Said + " Which file it was is shown only to someone who unlocks the set with its passphrase.",
            RecoveryDrillJob.NoticeOf("vault", "docs", "the replica holds no snapshot of this set.", failedAtFile: true));
    }

    [TestMethod]
    public void TheSealedContentLimit_InEnglish_OpensWithTheWordsAnOlderClientReads()
    {
        // A client before contract 1.116 tells a write-only set's drill by how
        // its limit opens (ADR-0054 Amendment 13), so the English limit keeps
        // the words it opened with.
        Assert.StartsWith(DrillLimits.SealedContentPrefix + " this set is write-only", RecoveryDrillJob.SealedContentLimit, StringComparison.Ordinal);
    }

    private static DestinationSyncRecord Ledger(string proving) => new()
    {
        SetId = "set",
        Destination = "vault",
        State = DestinationSyncState.InSync,
        LastAttemptAt = 1,
        ProvingSnapshot = proving,
    };
}
