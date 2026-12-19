using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// How a kept restore receipt is headed, read whole (FR-RST-004, NFR-UX-002,
/// ADR-0031 Amendment 94): its run, outcome, end and snapshot, with its set
/// where it records one; then what became of its files, each count a clause
/// of its own, the earlier versions it restored, and what it read and from
/// which other copies; then where it wrote them.
/// </summary>
[TestClass]
public sealed class ReceiptHeadSentencesTests
{
    private const string Run = "0123456789abcdef";
    private const ulong EndedAt = 1_700_000_000_000;
    private static readonly string SnapshotId = new('e', 32);

    [TestMethod]
    public void AReceiptOfASet_WithEveryCount_AndWhatItReadFromEachCopy_IsHeadedWhole() =>
        Assert.AreEqual(
            $"{Run}  partial  ended 2023-11-14 22:13:20Z  snapshot {SnapshotId} of docs{Environment.NewLine}"
            + "  5 restored (1 found in place, 2 resumed within), 0 skipped, 1 failed, 1 degraded; "
            + "2 restored as the version backed up before; "
            + "read 9216 byte(s), 8192 of them from vault, 512 from offsite, 2 blob(s) from site-c"
            + $"{Environment.NewLine}  written to /srv/restored{Environment.NewLine}",
            Head(new RestoreReceiptDescriptor(
                Run, "partial", EndedAt, SnapshotId, "/srv/restored", 5, 1, 0, 1, 1, Set: "docs", ResumedWithin: 2, EarlierVersions: 2,
                ReadBytes: 9_216,
                ReadFrom:
                [
                    new RestoreCopyDescriptor("vault", 3, ReadBytes: 8_192),
                    new RestoreCopyDescriptor("offsite", 1, ReadBytes: 512),
                    new RestoreCopyDescriptor("site-c", 2),
                ])));

    [TestMethod]
    public void AReceiptOfNoSet_ThatKeptNoFigureOfWhatItRead_SaysOnlyItsCounts() =>
        Assert.AreEqual(
            $"{Run}  complete  ended 2023-11-14 22:13:20Z  snapshot {SnapshotId}{Environment.NewLine}"
            + $"  3 restored, 0 skipped, 0 failed{Environment.NewLine}  written to /srv/restored{Environment.NewLine}",
            Head(new RestoreReceiptDescriptor(Run, "complete", EndedAt, SnapshotId, "/srv/restored", 3, 0, 0, 0, 0)));

    [TestMethod]
    public void AReceiptThatFoundFilesInPlace_AndReadFromNoOtherCopy_SaysSo() =>
        Assert.AreEqual(
            $"{Run}  complete  ended 2023-11-14 22:13:20Z  snapshot {SnapshotId}{Environment.NewLine}"
            + $"  3 restored (2 found in place), 1 skipped, 0 failed; read 512 byte(s){Environment.NewLine}"
            + $"  written to /srv/restored{Environment.NewLine}",
            Head(new RestoreReceiptDescriptor(Run, "complete", EndedAt, SnapshotId, "/srv/restored", 3, 2, 1, 0, 0, ReadBytes: 512)));

    private static string Head(RestoreReceiptDescriptor receipt)
    {
        using var output = new StringWriter();
        RestoreReceiptReport.WriteHead(output, receipt);
        return output.ToString();
    }
}
