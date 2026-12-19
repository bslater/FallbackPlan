using System.Globalization;
using FallbackPlan.Api;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a restore's plan says of a backup not yet proven at the destination
/// it reads, read whole for each state its check can be in (NFR-UX-002,
/// ADR-0031 Amendment 90): none finished, failed at a blob, counted, or under
/// way, each with the newest backup proven there or none.
/// </summary>
[TestClass]
public sealed class NotProvenLineTests
{
    private const string Planned = "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b";
    private const string Earlier = "0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a";
    private const string Other = "0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c";

    private static readonly ulong EarlierAt =
        (ulong)DateTimeOffset.Parse("2026-11-20T14:03:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    [TestMethod]
    public void ABackupNoCheckHasReached_SaysNoneHasFinished_AndThatNoneIsProvenThere() =>
        Assert.AreEqual(
            "not proven: this backup is not proven at vault: no check of it there has finished; no backup is proven there yet "
            + "— the restore still checks each file as it writes it",
            RestorePlanReport.NotProven(At(new NewBackupProofDescriptor(null, null, ProvingSnapshotId: Other)), Planned));

    [TestMethod]
    public void ABackupWhoseCheckFailed_SaysWhere_AndNamesTheNewestBackupProvenThere() =>
        Assert.AreEqual(
            "not proven: this backup is not proven at vault: its check there failed at blobs/data/ab/cd; "
            + "the newest backup proven there is the backup of 2026-11-20 14:03 — the restore still checks each file as it writes it",
            RestorePlanReport.NotProven(
                At(new NewBackupProofDescriptor(Earlier, EarlierAt, ProvingSnapshotId: Planned, FailedBlob: "blobs/data/ab/cd")),
                Planned));

    [TestMethod]
    public void ABackupWhoseCheckIsCounted_SaysHowFar_AndNamesAnUndatedBackupByItsIdentity() =>
        Assert.AreEqual(
            "not proven: this backup is not proven at vault: its check there has proven 3 of 10 blobs; "
            + $"the newest backup proven there is backup {Earlier} — the restore still checks each file as it writes it",
            RestorePlanReport.NotProven(
                At(new NewBackupProofDescriptor(Earlier, null, ProvingSnapshotId: Planned, BlobsProven: 3, BlobsLeft: 7)),
                Planned));

    [TestMethod]
    public void ABackupWhoseCheckIsNotYetCounted_SaysItIsUnderWay() =>
        Assert.AreEqual(
            "not proven: this backup is not proven at vault: its check there is under way; no backup is proven there yet "
            + "— the restore still checks each file as it writes it",
            RestorePlanReport.NotProven(At(new NewBackupProofDescriptor(null, null, ProvingSnapshotId: Planned)), Planned));

    private static NotProvenAtDescriptor At(NewBackupProofDescriptor proof) => new("vault", proof);
}
