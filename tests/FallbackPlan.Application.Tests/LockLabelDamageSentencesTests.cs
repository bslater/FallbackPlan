using System.Globalization;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// Who holds a state directory's writer role, what is wrong with a root's
/// label, and what damage still stands at a destination are each one whole
/// sentence or clause for each case (NFR-UX-002, ADR-0031 Amendment 24).
/// </summary>
/// <remarks>
/// The holder's sentence once added how long it had held the role and whether
/// its process still runs as phrases; the damage statement added how many
/// more there were. Each case is now a resource of the application project's
/// own. Whether the role is taken, which labels a set accepts, and where the
/// statement is recorded are held by the tests of those behaviours.
/// </remarks>
[TestClass]
public sealed class LockLabelDamageSentencesTests
{
    private static readonly WriterLockOwner Agent = new()
    {
        Role = "agent", Process = "fallbackplan-agent", ProcessId = 4242, AcquiredAt = "2026-12-18T10:00:00Z",
    };

    private static string HeldSince => DateTimeOffset.Parse("2026-12-18T10:00:00Z", CultureInfo.InvariantCulture)
        .ToLocalTime().ToString("u", CultureInfo.InvariantCulture);

    [TestMethod]
    public void AHolderThatRecordedNothing_IsSaidToHoldTheRole_WithoutAName()
    {
        Assert.AreEqual(
            "Another process holds the writer role for '/state'. It did not record who it is, so it cannot be named — "
            + "but the role is taken and this command will not proceed.",
            StateDirectoryLock.DescribeHolder("/state", null, running: true));
    }

    [TestMethod]
    public void ANamedHolder_SaysSinceWhenWhereItRecordedIt_AndWhetherItsProcessRuns()
    {
        Assert.AreEqual(
            $"The writer role for '/state' is held by agent 'fallbackplan-agent' (pid 4242), held since {HeldSince}.",
            StateDirectoryLock.DescribeHolder("/state", Agent, running: true));
        Assert.AreEqual(
            "The writer role for '/state' is held by agent 'fallbackplan-agent' (pid 4242).",
            StateDirectoryLock.DescribeHolder("/state", Agent with { AcquiredAt = "not a time" }, running: true));
        Assert.AreEqual(
            $"The writer role for '/state' is held by agent 'fallbackplan-agent' (pid 4242), held since {HeldSince} "
            + "(its process is no longer running; the role will free itself).",
            StateDirectoryLock.DescribeHolder("/state", Agent, running: false));
        Assert.AreEqual(
            "The writer role for '/state' is held by agent 'fallbackplan-agent' (pid 4242) "
            + "(its process is no longer running; the role will free itself).",
            StateDirectoryLock.DescribeHolder("/state", Agent with { AcquiredAt = "not a time" }, running: false));
    }

    [TestMethod]
    [DataRow(" ", "it is empty")]
    [DataRow("..", "'.' and '..' are path steps, not names")]
    [DataRow("a/b", "it may not contain / \\ : * or ?")]
    [DataRow("e\u0301", "it must be NFC-normalised, the spelling rules and trees speak")]
    public void ALabelThatCannotNameARoot_SaysWhy(string label, string defect)
    {
        Assert.AreEqual(defect, ClientConfiguration.LabelDefect(label));
    }

    [TestMethod]
    public void ALabelTooLong_SaysTheLimit_AndAGoodOneHasNoDefect()
    {
        Assert.AreEqual(
            "it exceeds 255 UTF-8 bytes, the smallest component limit a restore may meet",
            ClientConfiguration.LabelDefect(new string('a', 256)));
        Assert.IsNull(ClientConfiguration.LabelDefect("photos"));
    }

    [TestMethod]
    public void DamageStillStanding_NamesTheFirstObject_AndHowManyMore()
    {
        Assert.AreEqual(
            "1 object(s) found damaged here have had no sound copy put in their place: blob k1 — what needs them "
            + "cannot be restored from this destination until they are replaced",
            DestinationSyncStore.DamageStatement(["k1"]));
        Assert.AreEqual(
            "3 object(s) found damaged here have had no sound copy put in their place: blob k1 and 2 more — what "
            + "needs them cannot be restored from this destination until they are replaced",
            DestinationSyncStore.DamageStatement(["k1", "k2", "k3"]));
    }
}
