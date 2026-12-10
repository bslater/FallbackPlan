using FallbackPlan.Api;
using FallbackPlan.Cli;
using FallbackPlan.Domain.Status;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What a set's line of <c>status</c> says of its setting to capture through
/// a volume snapshot (FR-SNP-018, ADR-0072 Amendment 7, contract 1.113): a
/// token where the set asks, a token where its last backup read live for a
/// reason, and beneath the line each reason in the service's words.
/// </summary>
/// <remarks>
/// A set that does not ask prints no token, and a backup that gave no reason
/// prints neither the token nor a line, as a service before 1.113 does.
/// </remarks>
[TestClass]
public sealed class StatusVolumeSnapshotTokenTests
{
    private const string NoHelper = "no snapshot helper is installed; captures will be live";

    [TestMethod]
    public void ASetThatAsks_PrintsTheToken() =>
        Assert.AreEqual("capture:volume-snapshot", CliApplication.DescribeCapturesThroughVolumeSnapshot(Set(asks: true)));

    [TestMethod]
    public void ASetThatDoesNotAsk_PrintsNoToken()
    {
        Assert.AreEqual(string.Empty, CliApplication.DescribeCapturesThroughVolumeSnapshot(Set(asks: null)));
        Assert.AreEqual(string.Empty, CliApplication.DescribeCapturesThroughVolumeSnapshot(Set(asks: false)));
    }

    [TestMethod]
    public void ALastBackupThatReadLive_PrintsTheToken_AndEachReasonOnALineOfItsOwn()
    {
        var set = Set(asks: true, [NoHelper, "this root is on ext4 with no volume manager; captures will be live"]);

        Assert.AreEqual("read-live", CliApplication.DescribeReadLive(set));
        var lines = CliApplication.ReadLiveLines(set);
        Assert.HasCount(2, lines);
        Assert.AreEqual($"read live: {NoHelper}", lines[0]);
        Assert.AreEqual("read live: this root is on ext4 with no volume manager; captures will be live", lines[1]);
    }

    [TestMethod]
    public void ALastBackupThatGaveNoReason_PrintsNeitherTokenNorLine()
    {
        foreach (var set in new[] { Set(asks: true), Set(asks: true, []) })
        {
            Assert.AreEqual(string.Empty, CliApplication.DescribeReadLive(set));
            Assert.IsEmpty(CliApplication.ReadLiveLines(set));
        }
    }

    private static BackupSetStatusDescriptor Set(bool? asks, IReadOnlyList<string>? reasons = null) =>
        new("docs", new BackupSetStatus(ProtectionState.Protected, null, []),
            NextRun: null, Destinations: [], CapturesThroughVolumeSnapshot: asks, ReadLiveBecause: reasons);
}
