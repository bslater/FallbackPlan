using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// How far behind a destination is, on the line under its row of
/// <c>status</c> (FR-DEST-004, ADR-0088 Amendment 2): how many of the set's
/// newest backup's files are not backed up there, a file counting as backed
/// up once all its content is there. All of them read as backed up only where
/// the destination holds that backup whole, its snapshot record included; a
/// destination nothing has been counted at reads as not counted, never as
/// holding none.
/// </summary>
/// <remarks>
/// The figure is the row's own files held and files total, as the service
/// counts them from the ledger; the bytes held of owed are not it. Numbers are
/// written with the invariant culture's grouping, so a reader on any machine
/// reads the same line.
/// </remarks>
[TestClass]
public sealed class StatusFilesNotBackedUpLineTests
{
    [TestMethod]
    public void ADestinationLackingSomeOfTheNewestBackupsFiles_SaysHowManyAreNotBackedUpThere() =>
        Assert.AreEqual(
            "3 of 1,204 files not backed up",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 1_201, total: 1_204, whole: false)));

    [TestMethod]
    public void ADestinationHoldingTheNewestBackupWhole_SaysAllItsFilesAreBackedUp() =>
        Assert.AreEqual(
            "all 1,204 files backed up",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 1_204, total: 1_204, whole: true)));

    [TestMethod]
    public void ADestinationHoldingEveryFilesContentButNotTheBackupWhole_IsNeverReadAsAllBackedUp() =>
        Assert.AreEqual(
            "1,204 of 1,204 files held, not yet the backup whole",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 1_204, total: 1_204, whole: false)));

    [TestMethod]
    public void ADestinationNobodyHasCounted_SaysSo_NeverThatItHoldsNone() =>
        Assert.AreEqual(
            "not counted yet",
            CliApplication.DescribeFilesNotBackedUp(Row(held: null, total: 1_204, whole: false)));

    [TestMethod]
    public void ADestinationOfASetWithNoBackupYet_SaysNothingIsBackedUpYet() =>
        Assert.AreEqual(
            "nothing backed up yet",
            CliApplication.DescribeFilesNotBackedUp(Row(held: null, total: null, whole: false)));

    [TestMethod]
    public void ABackupOfOneFile_SaysFile() =>
        Assert.AreEqual(
            "1 of 1 file not backed up",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 0, total: 1, whole: false)));

    [TestMethod]
    public void ABackupOfOneFileHeldWhole_SaysFile() =>
        Assert.AreEqual(
            "all 1 file backed up",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 1, total: 1, whole: true)));

    [TestMethod]
    public void ABackupOfOneFileHeldButNotWhole_SaysFile() =>
        Assert.AreEqual(
            "1 of 1 file held, not yet the backup whole",
            CliApplication.DescribeFilesNotBackedUp(Row(held: 1, total: 1, whole: false)));

    [TestMethod]
    public void TheLine_IsPrintedUnderTheDestinationsRow()
    {
        using var output = new StringWriter();

        CliApplication.WriteDestinationRow(output, Row(held: 1_201, total: 1_204, whole: false));

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(2, lines);
        Assert.StartsWith("  -> vault", lines[0], StringComparison.Ordinal);
        Assert.AreEqual("     3 of 1,204 files not backed up", lines[1]);
    }

    private static DestinationStatusDescriptor Row(long? held, long? total, bool whole) =>
        new("vault", "local-path", "in-sync", LastSuccessAt: 1_000, Detail: null, "independent", "proven",
            FilesHeld: held, FilesTotal: total, HoldsNewest: whole);
}
