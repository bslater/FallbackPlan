using System.Globalization;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// What a retention pass says of its sweep, and of what it held beside a
/// backup or a restore, is one whole line for each thing it says
/// (NFR-UX-002, FR-GC-005, ADR-0031 Amendment 58).
/// </summary>
/// <remarks>
/// Each was a literal of the retention project's, a line of the report of
/// a pass that applied, its clauses joined as the counts fell. Each is now
/// a resource of that project's own, with its numbers written invariantly
/// whatever the process's culture. When a pass defers, holds or sweeps is
/// held by the suites that drive one: <see cref="SweepFailureTests"/>,
/// <see cref="CollectionBesideABackupTests"/> and
/// <see cref="RetentionCycleTests"/>.
/// </remarks>
[TestClass]
public sealed class RunnerLineSentencesTests
{
    private const string Swept = "swept: 3 deleted, 2 awaiting grace, 1 tombstone(s) cleared";

    [TestMethod]
    public void ASweepThatDeferredNothing_IsOneLine()
    {
        Assert.AreEqual(Swept, RetentionRunner.DescribeSweep(new SweepOutcome(3, 2, 1, [])));
    }

    [TestMethod]
    public void ASweepThatDeferredOrHeld_SaysWhatItDidNotReclaim_InOneLine()
    {
        Assert.AreEqual(
            "swept: 3 deleted, 2 awaiting grace, 1 tombstone(s) cleared, 4 deferred (1,048,576 byte(s) not reclaimed)",
            RetentionRunner.DescribeSweep(Deferred()));
        Assert.AreEqual(
            "swept: 3 deleted, 2 awaiting grace, 1 tombstone(s) cleared, 5 blob(s) held behind them "
                + "(2,097,152 byte(s) not reclaimed)",
            RetentionRunner.DescribeSweep(HeldBehind()));
        Assert.AreEqual(
            "swept: 3 deleted, 2 awaiting grace, 1 tombstone(s) cleared, 4 deferred (1,048,576 byte(s) not reclaimed), "
                + "5 blob(s) held behind them (2,097,152 byte(s) not reclaimed)",
            RetentionRunner.DescribeSweep(Both()));
    }

    [TestMethod]
    public void TheSweepsNumbers_AreWrittenInvariantly_WhateverTheCulture()
    {
        var expected = RetentionRunner.DescribeSweep(Both());
        foreach (var culture in new[] { "de-DE", "fr-FR", "ar-SA" })
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                Assert.AreEqual(expected, RetentionRunner.DescribeSweep(Both()), culture);
                Assert.AreEqual(
                    "held beside a backup: 1200 blob(s) not tombstoned, 1300 not deleted while write intent 1400, "
                        + "1500 is in flight; the next pass takes them up",
                    Assert.ContainsSingle(RetentionRunner.DescribeHolds(1_200, 1_300, [1_400, 1_500], besideABackup: true, besideARestore: false)),
                    culture);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }

    [TestMethod]
    public void WhatAPassHeldBesideABackupOrARestore_IsOneLineForEach()
    {
        Assert.AreEqual(
            "held beside a backup: 2 blob(s) not tombstoned, 3 not deleted while write intent 7, 9 is in flight; "
                + "the next pass takes them up",
            Assert.ContainsSingle(RetentionRunner.DescribeHolds(2, 3, [7, 9], besideABackup: true, besideARestore: false)));
        Assert.AreEqual(
            "held beside a backup: 2 blob(s) not tombstoned, 3 not deleted while a backup of the set is queued, "
                + "running or parked; the next pass takes them up",
            Assert.ContainsSingle(RetentionRunner.DescribeHolds(2, 3, [], besideABackup: true, besideARestore: false)));
        Assert.AreEqual(
            "held beside a restore: 2 blob(s) not tombstoned, 3 not deleted while a restore of the set is under way; "
                + "the next pass takes them up",
            Assert.ContainsSingle(RetentionRunner.DescribeHolds(2, 3, [], besideABackup: false, besideARestore: true)));
        SequenceAssert.AreEqual(
            [
                "held beside a backup: 2 blob(s) not tombstoned, 3 not deleted while a backup of the set is queued, "
                    + "running or parked; the next pass takes them up",
                "held beside a restore: 2 blob(s) not tombstoned, 3 not deleted while a restore of the set is under way; "
                    + "the next pass takes them up",
            ],
            RetentionRunner.DescribeHolds(2, 3, [], besideABackup: true, besideARestore: true));
        Assert.IsEmpty(RetentionRunner.DescribeHolds(2, 3, [], besideABackup: false, besideARestore: false));
    }

    private static SweepOutcome Deferred() => new(3, 2, 1, []) { Deferred = 4, DeferredBytes = 1024 * 1024 };

    private static SweepOutcome HeldBehind() =>
        new(3, 2, 1, []) { HeldForStanding = 5, HeldForStandingBytes = 2 * 1024 * 1024 };

    private static SweepOutcome Both() => new(3, 2, 1, [])
    {
        Deferred = 4,
        DeferredBytes = 1024 * 1024,
        HeldForStanding = 5,
        HeldForStandingBytes = 2 * 1024 * 1024,
    };
}
