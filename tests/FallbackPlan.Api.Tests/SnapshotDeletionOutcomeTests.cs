namespace FallbackPlan.Api.Tests;

/// <summary>
/// The line a person reads for one snapshot of a deletion, the same from the
/// CLI and the agent's verb (FR-GC-013): what would go and from where, or what
/// the deletion still waits on. No set stages (ADR-0233), so a snapshot goes
/// from this machine and from the copies that hold it.
/// </summary>
[TestClass]
public sealed class SnapshotDeletionOutcomeTests
{
    [TestMethod]
    public void ADryRun_NoCopyHolds_SaysItGoesFromThisMachine() =>
        Assert.AreEqual(
            "s1: would delete from this machine",
            new SnapshotDeletionOutcome("s1", "would-delete", []).Describe());

    [TestMethod]
    public void ADryRun_CopiesHold_NamesThem() =>
        Assert.AreEqual(
            "s1: would delete from this machine and from vault, friend",
            new SnapshotDeletionOutcome("s1", "would-delete", ["vault", "friend"]).Describe());

    [TestMethod]
    public void APendingDeletion_NamesWhatItWaitsOn() =>
        Assert.AreEqual(
            "s1: deletion pending, waiting on friend",
            new SnapshotDeletionOutcome("s1", "pending", ["friend"]).Describe());

    [TestMethod]
    public void APendingDeletion_WaitingOnNothingNamed_SaysOnlyThatItIsPending() =>
        Assert.AreEqual(
            "s1: deletion pending",
            new SnapshotDeletionOutcome("s1", "pending", []).Describe());

    [TestMethod]
    public void ADeletedSnapshot_SaysSo() =>
        Assert.AreEqual("s1: deleted", new SnapshotDeletionOutcome("s1", "deleted", []).Describe());
}
