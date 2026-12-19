using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the command line says of a job's state when it ends, and why it will
/// not keep a plan where a file already is, each read whole (NFR-UX-002,
/// ADR-0031 Amendment 72).
/// </summary>
[TestClass]
public sealed class JobStateAndPlanFileSentencesTests
{
    [TestMethod]
    [DataRow(JobState.Complete, "complete")]
    [DataRow(JobState.CompletedWithFailures, "PARTIAL — the snapshot is committed, but not everything could be read")]
    [DataRow(JobState.Cancelled, "cancelled")]
    [DataRow(JobState.Paused, "PAUSED — suspended with its state held; it resumes unattended")]
    [DataRow(JobState.FailedRecoverable, "FAILED (recoverable) — the service retries on its next pass")]
    [DataRow(JobState.FailedPermanent, "FAILED — needs intervention; it will not be retried")]
    [DataRow(JobState.Scanning, "scanning")]
    public void AJobsState_IsSaidWhole(JobState state, string said) =>
        Assert.AreEqual(said, ServiceGateway.Describe(state));

    [TestMethod]
    public void APlanKeptWhereAFileAlreadyIs_IsRefusedWhole() =>
        Assert.AreEqual(
            "'/kept/plan.json' already exists. A plan is kept in a new file and leaves that one alone; name another.",
            RestorePlanExport.Refusal("/kept/plan.json"));
}
