using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The helper that holds a test's captures to one UTC day, so a test whose
/// premise is a daily retention deleting what it superseded does not fail
/// for running across midnight. This class does not establish FR-GC-001; it
/// keeps the tests that do from depending on the time of day.
/// </summary>
[TestClass]
public sealed class CaptureDayTests
{
    [TestMethod]
    public void BegunWithinAnHourOfMidnight_CapturesSecondsApartAreStampedOnOneDay()
    {
        var beforeMidnight = new DateTimeOffset(2026, 12, 5, 23, 59, 58, TimeSpan.Zero);
        var clock = beforeMidnight;
        CaptureDay.HoldToOneDay(() => clock);

        var first = DateTimeOffset.FromUnixTimeMilliseconds((long)BackupRunner.CaptureClock());
        clock = clock.AddSeconds(5);
        var second = DateTimeOffset.FromUnixTimeMilliseconds((long)BackupRunner.CaptureClock());

        Assert.AreEqual(first.UtcDateTime.Date, second.UtcDateTime.Date);
        Assert.AreEqual(TimeSpan.FromSeconds(5), second - first, "the stamps keep the live clock's pace");
    }

    [TestMethod]
    public void BegunFarFromMidnight_CapturesAreStampedAsTheClockReads()
    {
        var noon = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        CaptureDay.HoldToOneDay(() => noon);

        Assert.AreEqual((ulong)noon.ToUnixTimeMilliseconds(), BackupRunner.CaptureClock());
    }
}
