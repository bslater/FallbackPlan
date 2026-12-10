using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The report a draft is answered with, end to end (FR-SNP-018, ADR-0072
/// Amendment 8): the service, asked to validate a draft whose root is a
/// Btrfs subvolume, probes the root as its own account and, where the draft
/// asks, asks the helper whether it takes Btrfs volume snapshots. With a
/// helper listening, the root will be read through a volume snapshot, and
/// nothing is taken to say so. With none, it will be read live, and the
/// report says why. A draft that does not ask reports the volume and what
/// it offers, and nothing of the helper listening.
/// </summary>
/// <remarks>
/// Root's, on CI's Btrfs file system, and alone, as
/// <see cref="BtrfsSetBackupTests"/> are and for its reason: the helper this
/// starts reaps the file system's shared top level.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class BtrfsSetReportTests
{
    [TestMethod]
    [BtrfsCondition]
    public async Task ADraftRootedOnBtrfs_WithTheHelperListening_WillBeReadThroughAVolumeSnapshot_AndNothingIsTaken()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var helper = await BtrfsHelper.StartAsync();
        try
        {
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: false, helper.Address);

            var root = await ReportAsync(rig, subvolume, asks: true);

            var volume = BtrfsVolume.Describe(subvolume);
            Assert.AreEqual(new RootVolumeDescriptor(subvolume, volume.MountPoint, "btrfs", "btrfs", true, null), root);
            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames, "a report takes no volume snapshot");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task TheSameDraft_WithNoHelperListening_WillBeReadLive_AndSaysWhy()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var nowhere = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        try
        {
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: false, nowhere);

            var root = await ReportAsync(rig, subvolume, asks: true);

            Assert.AreEqual("btrfs", root.Offers, "the volume offers one all the same");
            Assert.IsFalse(root.ThroughVolumeSnapshot);
            Assert.AreEqual(SnapshotHelperUnavailableException.NoHelper().Message, root.LiveBecause);
        }
        finally
        {
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task TheSameDraft_NotAsking_ReportsWhatItsVolumeOffers_AndNothingOfTheHelperListening()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var helper = await BtrfsHelper.StartAsync();
        try
        {
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: false, helper.Address);

            var root = await ReportAsync(rig, subvolume, asks: false);

            Assert.AreEqual(
                new RootVolumeDescriptor(subvolume, BtrfsVolume.Describe(subvolume).MountPoint, "btrfs", "btrfs", null, null), root);
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    private static async Task<RootVolumeDescriptor> ReportAsync(ServiceRig rig, string root, bool asks)
    {
        var answer = await new ServiceCommandHandler(rig.Runtime, RemoteBindingState.Off).ExecuteAsync(
            new ValidateSetDraftCommand(null, [], [], [root], CaptureThroughVolumeSnapshot: asks), CancellationToken.None);
        Assert.IsInstanceOfType<SetDraftValidationResult>(answer, out var validation, (answer as ServiceError)?.Message);
        return Assert.ContainsSingle(validation.RootVolumes!);
    }
}
