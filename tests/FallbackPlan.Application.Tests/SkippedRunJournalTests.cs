using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// A scheduled run skipped because none of its set's destinations could be
/// reached (ADR-0233 §3), as the job journal keeps it. It is settled, so the
/// set's next run may begin. It is no committed run, so nothing reads it as
/// the set's last backup. And it anchors the set's schedule, so the next
/// attempt is the next scheduled time rather than the next pass. Establishes
/// the journal's half of FR-DEST-015's skipped run.
/// </summary>
[TestClass]
public sealed class SkippedRunJournalTests
{
    private const string SetId = "set-1";

    private string _directory = null!;

    [TestInitialize]
    public void Initialize() =>
        _directory = Directory.CreateTempSubdirectory("fp-skipped-run-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    public void ASkippedRun_IsSettled_AndHoldsTheSetForNothing()
    {
        var store = JobStateStore.Open(_directory);
        var job = store.Begin(SetId, 1_000);
        store.Transition(job.Id, JobState.Skipped, 2_000, "skipped");

        Assert.IsTrue(JobStateStore.HasSettled(JobState.Skipped));
        Assert.IsTrue(JobStateStore.IsSettled(JobState.Skipped));
        Assert.IsNull(store.LiveJobFor(SetId));
    }

    [TestMethod]
    public void ASkippedRun_IsNoCommittedRun()
    {
        var store = JobStateStore.Open(_directory);
        var job = store.Begin(SetId, 1_000);
        store.Transition(job.Id, JobState.Skipped, 2_000, "skipped");

        Assert.IsFalse(JobStateStore.IsCommitted(JobState.Skipped));
        Assert.IsNull(store.LastCompleted(SetId));
    }

    [TestMethod]
    public void ASkippedRun_AnchorsTheSchedule_WhereItCameAfterTheLastBackup()
    {
        var store = JobStateStore.Open(_directory);
        var done = store.Begin(SetId, 1_000);
        store.Transition(done.Id, JobState.Complete, 2_000, "done");
        var skipped = store.Begin(SetId, 5_000);
        store.Transition(skipped.Id, JobState.Skipped, 6_000, "skipped");

        Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(6_000), store.ScheduleAnchor(SetId));
        Assert.AreEqual(2_000UL, store.LastCompleted(SetId)!.UpdatedAt);
    }

    [TestMethod]
    public void ASkippedRun_AnchorsTheSchedule_OfASetNeverBackedUp()
    {
        var store = JobStateStore.Open(_directory);
        var skipped = store.Begin(SetId, 5_000);
        store.Transition(skipped.Id, JobState.Skipped, 6_000, "skipped");

        Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(6_000), store.ScheduleAnchor(SetId));
    }

    [TestMethod]
    public void ABackupAfterASkippedRun_AnchorsTheSchedule()
    {
        var store = JobStateStore.Open(_directory);
        var skipped = store.Begin(SetId, 1_000);
        store.Transition(skipped.Id, JobState.Skipped, 2_000, "skipped");
        var done = store.Begin(SetId, 5_000);
        store.Transition(done.Id, JobState.Complete, 6_000, "done");

        Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(6_000), store.ScheduleAnchor(SetId));
    }

    [TestMethod]
    public void AFailedRun_StillAnchorsNothing()
    {
        // The guard: a failure is retried on the next pass (10 §3), so only
        // a skip moves the anchor past the last backup.
        var store = JobStateStore.Open(_directory);
        var done = store.Begin(SetId, 1_000);
        store.Transition(done.Id, JobState.Complete, 2_000, "done");
        var failed = store.Begin(SetId, 5_000);
        store.Transition(failed.Id, JobState.FailedRecoverable, 6_000, "failed");

        Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(2_000), store.ScheduleAnchor(SetId));
    }

    [TestMethod]
    public void ASkippedRun_IsReadBackAsSkipped()
    {
        var store = JobStateStore.Open(_directory);
        var job = store.Begin(SetId, 1_000);
        store.Transition(job.Id, JobState.Skipped, 2_000, "skipped");

        Assert.AreEqual(JobState.Skipped, Assert.ContainsSingle(JobStateStore.Open(_directory).Jobs).State);
    }

    [TestMethod]
    public void AnotherSetsSkippedRun_AnchorsNothingHere()
    {
        var store = JobStateStore.Open(_directory);
        var done = store.Begin(SetId, 1_000);
        store.Transition(done.Id, JobState.Complete, 2_000, "done");
        var other = store.Begin("set-2", 5_000);
        store.Transition(other.Id, JobState.Skipped, 6_000, "skipped");

        Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(2_000), store.ScheduleAnchor(SetId));
    }
}
