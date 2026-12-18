using System.Globalization;
using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Why a job waits, was held, did not start or was suspended, and why
/// pending changes were not counted, is one whole clause of its own
/// (NFR-UX-002, ADR-0031 Amendment 14).
/// </summary>
/// <remarks>
/// Each reason stands where a row, a journal entry or a count leaves it a
/// hole, so each is one whole clause, and what it names, a window, a job or
/// a time, is in a hole of its own. When a window opens is the same
/// universal stamp in every culture. Whether a job is held, started or
/// suspended is held where the queue decides it, in
/// <see cref="BackgroundHoldTests"/>, <see cref="BackgroundWorkAtStopTests"/>
/// and <see cref="PreemptionTests"/>; this class does not establish
/// FR-SVC-014.
/// </remarks>
[TestClass]
public sealed class JobReasonsTests
{
    [TestMethod]
    public void AJobHeldOrWaiting_SaysWhyInOneWholeClause()
    {
        Assert.AreEqual(
            "held outside the background window 22:00-06:00", Scheduler.HeldOutsideWindow("22:00-06:00"));
        Assert.AreEqual("job 7f3a is still queued or running", Scheduler.StillQueuedOrRunning("7f3a"));
        Assert.AreEqual("suspended for a higher-priority run", JobScheduler.PreemptedReason);
    }

    [TestMethod]
    public void AShutWindow_SaysWhenItOpens_InTheSameStampInEveryCulture()
    {
        var opens = new DateTimeOffset(2026, 12, 18, 22, 0, 0, TimeSpan.Zero);
        const string Expected = "the background window 22:00-06:00 is shut; it opens 2026-12-18 22:00:00Z";
        Assert.AreEqual(Expected, Scheduler.WindowShut("22:00-06:00", opens));

        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            Assert.AreEqual(Expected, Scheduler.WindowShut("22:00-06:00", opens));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [TestMethod]
    public void ARunAFullWalkStarted_SaysSoAheadOfTheRunsOwnWords()
    {
        Assert.AreEqual("its full walk fell due", Scheduler.FullWalkFellDue);
        Assert.AreEqual(
            "its full walk fell due; 2 file(s), 2 unchanged", Scheduler.FullWalkFellDueThen("2 file(s), 2 unchanged"));
    }

    [TestMethod]
    public void ARunThatNeverStarted_SaysWhichStopEndedIt()
    {
        Assert.AreEqual("cancelled before it started", Scheduler.CancelledBeforeStart);
        Assert.AreEqual("the service stopped before it started", Scheduler.StoppedBeforeStart);
    }

    [TestMethod]
    public void ACountNotMade_SaysWhy()
    {
        Assert.AreEqual("the set has no backup yet", PendingChangesBoard.NoBackupYet);
        Assert.AreEqual("its last backup's failures would not read", PendingChangesBoard.FailuresUnread);
    }
}
