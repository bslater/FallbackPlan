using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What <c>restore-parts</c> says, read whole (FR-RST-008, NFR-UX-002,
/// ADR-0031 Amendment 93): a destination a restore in direct mode left
/// unfinished is named with its run's snapshot and set, where it lands and
/// how, when it began and what its parts hold, each in a clause of its own,
/// or with what its parts hold where its run said nothing; a letting go of
/// every destination says how many went, how many a run kept and how many
/// stay by age, one or several each in a sentence of its own.
/// </summary>
[TestClass]
public sealed class RestorePartsSentencesTests : IDisposable
{
    private const string Name = "restored-3f2a";
    private const ulong BeganAt = 1_793_097_600_000;
    private static readonly string SnapshotId = new('e', 32);
    private readonly string _state = Path.Combine(Path.GetTempPath(), "fbp-parts-words-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public void ADestinationOfASet_WithAPolicy_HoldingParts_AndARunUnderWay_IsSaidWhole() =>
        Assert.AreEqual(
            $"{Name}  snapshot {SnapshotId} of set 'docs' to /srv/restored, rename where a file is in the way, "
            + "begun 2026-10-27 10:40 UTC, holding 2097152 bytes (2.0 MiB) it had assembled; a run there is under way",
            DirectRestorePartsReport.Describe(new KeptDirectRestoreParts(
                Name, new DirectRestoreRun(SnapshotId, "docs", "/srv/restored", "rename", BeganAt), 2_097_152, DateTime.UnixEpoch, UnderWay: true)));

    [TestMethod]
    public void ADestinationOfNoSet_ToWhereItsFilesCameFrom_HoldingNothing_IsSaidWhole() =>
        Assert.AreEqual(
            $"{Name}  snapshot {SnapshotId} to where its files came from, begun 2026-10-27 10:40 UTC",
            DirectRestorePartsReport.Describe(new KeptDirectRestoreParts(
                Name, new DirectRestoreRun(SnapshotId, null, null, null, BeganAt), 0, DateTime.UnixEpoch, UnderWay: false)));

    [TestMethod]
    public void PartsWhoseRunSaidNothing_SayWhatTheyHold() =>
        Assert.AreEqual(
            $"{Name}  holding 16 bytes it had assembled; what its run restored was not kept",
            DirectRestorePartsReport.Describe(new KeptDirectRestoreParts(Name, null, 16, DateTime.UnixEpoch, UnderWay: false)));

    [TestMethod]
    public void PartsHoldingNothing_WhoseRunSaidNothing_UnderWay_SaySo() =>
        Assert.AreEqual(
            $"{Name}  holding nothing; what its run restored was not kept; a run there is under way",
            DirectRestorePartsReport.Describe(new KeptDirectRestoreParts(Name, null, 0, DateTime.UnixEpoch, UnderWay: true)));

    [TestMethod]
    [DataRow(1, 16L, 0, null, 0, "let go the parts of 1 destination, 16 bytes in all")]
    [DataRow(2, 16L, 0, null, 0, "let go the parts of 2 destinations, 16 bytes in all")]
    [DataRow(0, 0L, 1, null, 0, "let go the parts of 0 destinations, 0 bytes in all; 1 with a run under way is kept")]
    [DataRow(1, 0L, 2, null, 0, "let go the parts of 1 destination, 0 bytes in all; 2 with a run under way are kept")]
    [DataRow(1, 0L, 0, 30, 1, "let go the parts of 1 destination, 0 bytes in all; 1 whose run began within 30 days stays")]
    [DataRow(
        1, 0L, 1, 1, 2,
        "let go the parts of 1 destination, 0 bytes in all; 1 with a run under way is kept; 2 whose run began within 1 day stay")]
    [DataRow(1, 0L, 0, null, 2, "let go the parts of 1 destination, 0 bytes in all")]
    public void ALettingGoOfEvery_SaysWhatWentAndWhatStayed(int letGo, long held, int kept, int? olderThanDays, int younger, string said) =>
        Assert.AreEqual(said, DirectRestorePartsReport.LetGoSummary(letGo, held, kept, olderThanDays, younger));

    [TestMethod]
    public void AStateDirectoryWithNoParts_SaysSo()
    {
        using var output = new StringWriter();

        DirectRestorePartsReport.WriteKept(output, _state);

        Assert.AreEqual(
            $"No restore in direct mode left parts under '{DirectRestoreParts.RootUnder(_state)}'.{Environment.NewLine}",
            output.ToString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_state))
        {
            Directory.Delete(_state, recursive: true);
        }
    }
}
