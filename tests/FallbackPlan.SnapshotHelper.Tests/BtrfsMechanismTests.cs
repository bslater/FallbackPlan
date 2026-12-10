using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the Btrfs mechanism decides before it asks the kernel anything
/// (ADR-0072 Amendment 4; FR-SNP-017): it takes only a Btrfs offer, finds
/// each Btrfs file system in the mount table once, by the device the table
/// names for every mount of it, and deletes only a name that is one path
/// component. What it asks the kernel is <see cref="BtrfsVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[SupportedOSPlatform("linux")]
public sealed class BtrfsMechanismTests
{
    private const string OnLinux = "Btrfs is a Linux file system, and its mechanism is Linux's";

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public void ItTakes_ABtrfsOffer_AndNoOther()
    {
        var mechanism = new BtrfsMechanism("/run/fallbackplan-snapshot-helper");

        Assert.IsTrue(mechanism.Takes(new VolumeSnapshotOffer.Btrfs("/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Zfs("tank/home", "/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Lvm("vg", "home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.None("this root is on ext4 with no volume manager; captures will be live")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    public void TheMountTable_NamesEachBtrfsFileSystemOnce_ByTheDeviceItIsMountedFrom_ItsEscapesDecoded()
    {
        const string Table = """
            28 1 254:0 / / rw,relatime - ext4 /dev/vda rw
            40 28 0:42 /@ / rw,relatime - btrfs /dev/nvme0n1p2 rw,subvolid=256,subvol=/@
            41 28 0:42 /@home /home rw,relatime shared:1 - btrfs /dev/nvme0n1p2 rw,subvolid=257,subvol=/@home
            42 28 0:51 /data /mnt/my\040disk rw,relatime - btrfs /dev/disk\040one rw,subvolid=258,subvol=/data
            43 28 0:24 / /dev/shm rw - tmpfs tmpfs rw
            a line the table cannot have written
            """;

        SequenceAssert.AreEqual(["/dev/nvme0n1p2", "/dev/disk one"], BtrfsMechanism.BtrfsDevices(Table));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, OnLinux)]
    [DataRow("")]
    [DataRow(".")]
    [DataRow("..")]
    [DataRow("../etc")]
    [DataRow("fallbackplan-20261210T000000Z-0badf00d/..")]
    [DataRow("fallbackplan-\0")]
    public async Task ARelease_OfANameThatIsNotOnePathComponent_IsRefused_BeforeAnythingIsAsked(string name)
    {
        var mechanism = new BtrfsMechanism(Path.Combine("/nonexistent", Guid.NewGuid().ToString("n")));

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.ReleaseAsync(name, CancellationToken.None));
    }
}
