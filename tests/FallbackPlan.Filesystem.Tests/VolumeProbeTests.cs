using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// The probe names the volume a root is on and the volume snapshot that
/// volume offers, or why it offers none, in words a person can act on
/// (ADR-0072 Amendment 2, FR-SNP-016). On Linux it reads the process's own
/// mount table: a mount holds a path only by whole components, the longest
/// such mount wins, the table's escapes are decoded in every path field, and a
/// root declared through a link is on its target's volume. A Btrfs root offers
/// the subvolume that holds it, which need not be the one mounted; a ZFS root
/// offers its dataset; a root on an LVM logical volume offers its volume group
/// and logical volume, and Btrfs or ZFS on one offers its own mechanism first.
/// On Windows a root under a volume mounted at a folder is on that volume, and
/// NTFS and ReFS on a volume that is not remote offer a shadow copy; on macOS
/// statfs names the volume and APFS offers an APFS volume snapshot. The
/// filesystem name the probe gives, which a snapshot records in
/// <c>source_filesystem</c>, comes from the same volume (FR-SNP-008). Each
/// offer names its kind in one word, which the snapshot helper is asked
/// whether it takes and a draft's report says a volume offers (ADR-0072
/// Amendment 8).
/// </summary>
/// <remarks>
/// The temporary directory's tests assert what each CI runner has: ext4 on a
/// plain partition on Linux, NTFS on a fixed drive on Windows, APFS on macOS.
/// </remarks>
[TestClass]
public sealed partial class VolumeProbeTests : IDisposable
{
    private const string Ext4Root = "22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw,errors=remount-ro";

    /// <summary>GetDriveTypeW's answers: a removable drive, a fixed one, and a network drive.</summary>
    private const uint Removable = 2;
    private const uint Fixed = 3;
    private const uint Remote = 4;

    private const string VolumeGuidPath = @"\\?\Volume{6f1d2a3b-0000-0000-0000-100000000000}\";

    private readonly string _root = Directory.CreateTempSubdirectory("fbp-volume-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void EachOffer_NamesItsKindInOneWord_AndAVolumeOfferingNoneNamesNone()
    {
        VolumeSnapshotOffer[] offers =
        [
            new VolumeSnapshotOffer.Vss(VolumeGuidPath),
            new VolumeSnapshotOffer.Apfs("/dev/disk3s5"),
            new VolumeSnapshotOffer.Btrfs("/home"),
            new VolumeSnapshotOffer.Zfs("tank/home", "/home"),
            new VolumeSnapshotOffer.Lvm("vg", "home"),
        ];

        CollectionAssert.AreEqual(VolumeSnapshotOffer.Kinds.ToArray(), offers.Select(offer => offer.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { "vss", "apfs", "btrfs", "zfs", "lvm" }, VolumeSnapshotOffer.Kinds.ToArray());
        Assert.IsNull(new VolumeSnapshotOffer.None("this root is on ext4 with no volume manager; captures will be live").Kind);
    }

    [TestMethod]
    public void AMountPoint_HoldsAPathOnlyByWholeComponents()
    {
        // /homes is not under /home, though its name begins with it.
        var mounts = LinuxVolumes.Parse(Table(
            Ext4Root,
            "40 22 8:17 / /home rw,relatime shared:20 - xfs /dev/sdb1 rw,attr2,inode64"));

        Assert.AreEqual("/", LinuxVolumes.Holding(mounts, "/homes/someone")!.MountPoint);
        Assert.AreEqual("/home", LinuxVolumes.Holding(mounts, "/home")!.MountPoint);
        Assert.AreEqual("/home", LinuxVolumes.Holding(mounts, "/home/someone")!.MountPoint);
        Assert.AreEqual("ext4", Describe(mounts: ["40 22 8:17 / /home rw - xfs /dev/sdb1 rw"], "/homes/someone").FileSystem);
    }

    [TestMethod]
    public void TheLongestMountHoldingAPath_IsItsVolume_InWhateverOrderTheTableListsThem()
    {
        var mounts = LinuxVolumes.Parse(Table(
            "31 29 8:33 / /srv/data/archive rw - ext4 /dev/sdc1 rw",
            "29 22 8:32 / /srv rw - xfs /dev/sdc2 rw",
            Ext4Root,
            "30 29 8:34 / /srv/data rw - xfs /dev/sdc3 rw"));

        Assert.AreEqual("/dev/sdc3", LinuxVolumes.Holding(mounts, "/srv/data/photos")!.Source);
        Assert.AreEqual("/dev/sdc1", LinuxVolumes.Holding(mounts, "/srv/data/archive/2026")!.Source);
        Assert.AreEqual("/dev/sdc2", LinuxVolumes.Holding(mounts, "/srv/www")!.Source);
        Assert.AreEqual("/dev/sda1", LinuxVolumes.Holding(mounts, "/etc")!.Source);
    }

    [TestMethod]
    public void AMountOverAnother_IsTheVolumeAPathBeneathItIsOn()
    {
        // The later of two mounts at one point hides the earlier.
        var description = Describe(
            mounts:
            [
                "31 22 8:49 / /mnt/stick rw - vfat /dev/sdd1 rw",
                "32 31 0:50 / /mnt/stick rw - tmpfs tmpfs rw,size=65536k",
            ],
            "/mnt/stick/notes");

        Assert.AreEqual("tmpfs", description.FileSystem);
    }

    [TestMethod]
    [DataRow(@"\040", " ", DisplayName = "a space")]
    [DataRow(@"\011", "\t", DisplayName = "a tab")]
    [DataRow(@"\012", "\n", DisplayName = "a newline")]
    [DataRow(@"\134", @"\", DisplayName = "a backslash")]
    public void TheTablesEscapes_AreDecodedInEveryPathField(string escaped, string decoded)
    {
        var mounts = LinuxVolumes.Parse(Table(
            Ext4Root,
            $"41 22 8:65 /sub{escaped}folder /mnt/my{escaped}disk rw - vfat /dev/disk/by-label/my{escaped}label rw"));

        var mount = LinuxVolumes.Holding(mounts, $"/mnt/my{decoded}disk/notes");

        Assert.IsNotNull(mount, "a path under the decoded mount point is on that mount");
        Assert.AreEqual($"/mnt/my{decoded}disk", mount.MountPoint);
        Assert.AreEqual($"/dev/disk/by-label/my{decoded}label", mount.Source);
        Assert.AreEqual($"/sub{decoded}folder", mount.Root);
        Assert.AreEqual("vfat", mount.FileSystem);
    }

    [TestMethod]
    public void ABindMount_IsAVolumeOfItsOwn_MountedFromAFolderOfItsFilesystem()
    {
        var mounts = LinuxVolumes.Parse(Table(
            Ext4Root,
            "50 22 8:1 /var/www /srv/www rw,relatime shared:1 - ext4 /dev/sda1 rw,errors=remount-ro"));

        var mount = LinuxVolumes.Holding(mounts, "/srv/www/site");

        Assert.AreEqual("/srv/www", mount!.MountPoint);
        Assert.AreEqual("/var/www", mount.Root);
    }

    [TestMethod]
    public void AnExt4VolumeOnAPlainPartition_OffersNone_AndSaysSo()
    {
        var description = Describe(mounts: [], "/home/someone");

        Assert.AreEqual(new VolumeDescription("/", "ext4", "/dev/sda1", None(description)), description);
        Assert.AreEqual("this root is on ext4 with no volume manager; captures will be live", None(description).Reason);
    }

    [TestMethod]
    public void ABtrfsRoot_OffersTheSubvolumeMountedThere()
    {
        // Every subvolume of one Btrfs filesystem shows the table the same
        // device; each has a device number of its own to stat.
        string[] mounts =
        [
            "22 1 0:31 /@ / rw,relatime shared:1 - btrfs /dev/nvme0n1p2 rw,ssd,space_cache=v2,subvolid=256,subvol=/@",
            "45 22 0:31 /@home /home rw,relatime shared:30 - btrfs /dev/nvme0n1p2 rw,ssd,space_cache=v2,subvolid=257,subvol=/@home",
        ];
        var stat = Stats(
            ("/", 0x20, 256),
            ("/home", 0x21, 256),
            ("/home/someone", 0x21, 300),
            ("/home/someone/Documents", 0x21, 301));

        var description = LinuxVolumes.Describe(Table(mounts), "/home/someone/Documents", NoSysFs, stat);

        Assert.AreEqual(new VolumeDescription("/home", "btrfs", "/dev/nvme0n1p2", new VolumeSnapshotOffer.Btrfs("/home")), description);
    }

    [TestMethod]
    public void ABtrfsRootInANestedSubvolume_OffersTheNestedSubvolume()
    {
        // /var/lib/machines is a subvolume inside the one mounted at /, and
        // no table names it.
        string[] mounts = ["22 1 0:31 /@ / rw,relatime shared:1 - btrfs /dev/nvme0n1p2 rw,subvolid=256,subvol=/@"];
        var stat = Stats(
            ("/", 0x20, 256),
            ("/var", 0x20, 1000),
            ("/var/lib", 0x20, 1001),
            ("/var/lib/machines", 0x22, 256),
            ("/var/lib/machines/box", 0x22, 260),
            ("/var/lib/machines/box/etc", 0x22, 261));

        var offer = LinuxVolumes.Describe(Table(mounts), "/var/lib/machines/box/etc", NoSysFs, stat).Offer;

        Assert.AreEqual(new VolumeSnapshotOffer.Btrfs("/var/lib/machines"), offer);
    }

    [TestMethod]
    public void ABtrfsRootMountedFromAFolderInsideASubvolume_OffersNone_AndSaysSo()
    {
        // A bind of /@data/shared: the highest directory on the subvolume's
        // device here is the mount point, and it is not the subvolume's root.
        string[] mounts =
        [
            "22 1 8:1 / / rw - ext4 /dev/sda1 rw",
            "60 22 0:31 /@data/shared /srv/shared rw - btrfs /dev/sdb1 rw,subvolid=258,subvol=/@data",
        ];
        var stat = Stats(
            ("/", 0x801, 2),
            ("/srv", 0x801, 500),
            ("/srv/shared", 0x23, 4000),
            ("/srv/shared/notes", 0x23, 4001));

        var description = LinuxVolumes.Describe(Table(mounts), "/srv/shared/notes", NoSysFs, stat);

        Assert.AreEqual("btrfs", description.FileSystem);
        Assert.Contains("/@data/shared", None(description).Reason, StringComparison.Ordinal);
        Assert.Contains("captures will be live", None(description).Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ABtrfsRootMountedFromAFolderOfTheSubvolumeAboveIt_OffersNone_NotTheSubvolumeAbove()
    {
        // /srv/data bound at /mnt/data, all in the subvolume mounted at /: the
        // climb would reach / on one device, but /mnt/data/notes is not
        // mnt/data/notes in that subvolume, so the climb stops at the mount.
        string[] mounts =
        [
            "22 1 0:31 /@ / rw - btrfs /dev/nvme0n1p2 rw,subvolid=256,subvol=/@",
            "61 22 0:31 /@/srv/data /mnt/data rw - btrfs /dev/nvme0n1p2 rw,subvolid=256,subvol=/@",
        ];
        var stat = Stats(
            ("/", 0x20, 256),
            ("/mnt", 0x20, 700),
            ("/mnt/data", 0x20, 800),
            ("/mnt/data/notes", 0x20, 801));

        var description = LinuxVolumes.Describe(Table(mounts), "/mnt/data/notes", NoSysFs, stat);

        Assert.AreEqual("/mnt/data", description.MountPoint);
        Assert.Contains("/@/srv/data", None(description).Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ABtrfsRootThatCannotBeStated_IsNotIdentified()
    {
        string[] mounts = ["22 1 0:31 /@ / rw - btrfs /dev/nvme0n1p2 rw,subvolid=256,subvol=/@"];

        var offer = LinuxVolumes.Describe(Table(mounts), "/gone", NoSysFs, _ => null).Offer;

        Assert.AreEqual(VolumeDescription.NotIdentified.Offer, offer);
    }

    [TestMethod]
    public void AZfsRoot_OffersItsDataset_TheNearestNestedOne()
    {
        string[] mounts =
        [
            "22 1 0:23 / / rw - zfs rpool/ROOT/ubuntu rw,xattr,posixacl",
            "70 22 0:60 / /home rw - zfs rpool/home rw,xattr,posixacl",
            "71 70 0:61 / /home/someone rw - zfs rpool/home/someone rw,xattr,posixacl",
        ];

        Assert.AreEqual(
            new VolumeSnapshotOffer.Zfs("rpool/home/someone", "/home/someone"),
            LinuxVolumes.Describe(Table(mounts), "/home/someone/Documents", NoSysFs, NoStat).Offer);
        Assert.AreEqual(
            new VolumeSnapshotOffer.Zfs("rpool/home", "/home"),
            LinuxVolumes.Describe(Table(mounts), "/home/other", NoSysFs, NoStat).Offer);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a sysfs tree names a device major:minor, which Windows does not allow in a folder's name")]
    public void ARootOnAThinLvmLogicalVolume_OffersItsVolumeGroupAndLogicalVolume()
    {
        // A dash in either name is doubled in the device-mapper name. A thin
        // logical volume is kept on its pool's device, whose uuid ends -tpool.
        var sys = SysFs(("253:1", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqP3Xb9kX0cS1lUyy7j1aQ7oFq9zVbwRtXe", "my--vg-root--lv"));
        Slave(sys, "253:1", "dm-0", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqPv7Hn3Qx2Lk9cW1pZr5Tb8YeJd4Ga6NmF-tpool");

        var description = LinuxVolumes.Describe(
            Table("22 1 253:1 / / rw - ext4 /dev/mapper/my--vg-root--lv rw"), "/home/someone", sys, NoStat);

        Assert.AreEqual(new VolumeSnapshotOffer.Lvm("my-vg", "root-lv"), description.Offer);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a sysfs tree names a device major:minor, which Windows does not allow in a folder's name")]
    [DataRow("sda2", null, DisplayName = "kept on a disk")]
    [DataRow("dm-3", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqP3Xb9kX0cS1lUyy7j1aQ7oFq9zVbwRtXe-real", DisplayName = "the origin of a snapshot that is not thin")]
    [DataRow("dm-4", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqPv7Hn3Qx2Lk9cW1pZr5Tb8YeJd4Ga6NmF-pool", DisplayName = "on a device whose uuid ends -pool, not -tpool")]
    [DataRow("dm-5", "CRYPT-LUKS2-0f4c1a2b3c4d5e6f708192a3b4c5d6e7-tpool", DisplayName = "on another manager's device whose uuid ends -tpool")]
    [DataRow(null, null, DisplayName = "kept on nothing sysfs names")]
    public void ARootOnAnLvmLogicalVolumeThatIsNotThin_OffersNone_NamingIt(string? slave, string? slaveUuid)
    {
        // A snapshot of a logical volume that is not thin needs space set aside
        // for it, which the helper does not choose (ADR-0072 Amendment 17).
        var sys = SysFs(("253:1", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqP3Xb9kX0cS1lUyy7j1aQ7oFq9zVbwRtXe", "my--vg-root--lv"));
        if (slave is not null)
        {
            Slave(sys, "253:1", slave, slaveUuid);
        }

        var description = LinuxVolumes.Describe(
            Table("22 1 253:1 / / rw - ext4 /dev/mapper/my--vg-root--lv rw"), "/home/someone", sys, NoStat);

        Assert.AreEqual(
            "this root is on ext4 on LVM logical volume my-vg/root-lv, which is not thin-provisioned; captures will be live",
            None(description).Reason);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a sysfs tree names a device major:minor, which Windows does not allow in a folder's name")]
    public void ARootOnADeviceMapperVolumeThatIsNotLvm_OffersNone_NamingIt()
    {
        var sys = SysFs(("253:0", "CRYPT-LUKS2-0f4c1a2b3c4d5e6f708192a3b4c5d6e7-luks-0f4c1a2b", "luks-0f4c1a2b"));

        var description = LinuxVolumes.Describe(
            Table("22 1 253:0 / / rw - ext4 /dev/mapper/luks-0f4c1a2b rw"), "/home/someone", sys, NoStat);

        Assert.AreEqual(
            "this root is on ext4 on device-mapper volume luks-0f4c1a2b, which is not an LVM logical volume; captures will be live",
            None(description).Reason);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a sysfs tree names a device major:minor, which Windows does not allow in a folder's name")]
    public void BtrfsOrZfsOnAnLvmLogicalVolume_OffersItsOwnMechanism()
    {
        var sys = SysFs(("253:2", "LVM-Ks0vYVwL1kXcm8jPd4bIu0Tjhs2RKJqPq1C5n2PmY4b0gHk1mQ8tLw3eXr6sVd9a", "vg-data"));

        var btrfs = LinuxVolumes.Describe(
            Table(Ext4Root, "80 22 253:2 / /data rw - btrfs /dev/mapper/vg-data rw,subvolid=5,subvol=/"),
            "/data/notes",
            sys,
            Stats(("/", 0x801, 2), ("/data", 0x25, 256), ("/data/notes", 0x25, 257)));
        var zfs = LinuxVolumes.Describe(
            Table(Ext4Root, "80 22 253:2 / /data rw - zfs tank/data rw,xattr"), "/data/notes", sys, NoStat);

        Assert.AreEqual(new VolumeSnapshotOffer.Btrfs("/data"), btrfs.Offer);
        Assert.AreEqual(new VolumeSnapshotOffer.Zfs("tank/data", "/data"), zfs.Offer);
    }

    [TestMethod]
    [DataRow("nfs4", "server:/export", "a network file system")]
    [DataRow("cifs", "//server/share", "a network file system")]
    [DataRow("tmpfs", "tmpfs", "held in memory")]
    [DataRow("overlay", "overlay", "layers other file systems")]
    [DataRow("fuse.sshfs", "someone@server:", "a file system in user space")]
    [DataRow("virtiofs", "shared", "offers no volume snapshot")]
    public void ANetworkMemoryLayeredOrUserSpaceFileSystem_OffersNone_AndSaysWhichItIs(
        string fileSystem, string source, string why)
    {
        // Each is on an anonymous device, with no block device beneath it for
        // a volume manager to keep: a host's folder shared into a virtual
        // machine is one more.
        var description = Describe(mounts: [$"90 22 0:52 / /mnt/elsewhere rw - {fileSystem} {source} rw"], "/mnt/elsewhere/notes");

        Assert.AreEqual(fileSystem, description.FileSystem);
        Assert.AreEqual(source, description.Source);
        Assert.Contains(fileSystem, None(description).Reason, StringComparison.Ordinal);
        Assert.Contains(why, None(description).Reason, StringComparison.Ordinal);
        Assert.EndsWith("captures will be live", None(description).Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AnUnreadableTable_OrOneHoldingNoMountForThePath_IsNotIdentified()
    {
        Assert.AreEqual(VolumeDescription.NotIdentified, LinuxVolumes.Describe(null, "/home", NoSysFs, NoStat));
        Assert.AreEqual(VolumeDescription.NotIdentified, LinuxVolumes.Describe(string.Empty, "/home", NoSysFs, NoStat));
        Assert.AreEqual(
            VolumeDescription.NotIdentified,
            LinuxVolumes.Describe(Table("40 22 8:17 / /home rw - xfs /dev/sdb1 rw"), "/srv", NoSysFs, NoStat));
        Assert.AreEqual("the volume this root is on could not be identified; captures will be live", None(VolumeDescription.NotIdentified).Reason);
    }

    [TestMethod]
    public void ALineTheTableCannotHaveWritten_IsPassedOver()
    {
        var mounts = LinuxVolumes.Parse(Table(
            "not a mount at all",
            "23 22 8:2 / /boot rw shared:2",
            "24 22 eight:two / /efi rw - vfat /dev/sda2 rw",
            Ext4Root));

        Assert.AreEqual("/", Assert.ContainsSingle(mounts).MountPoint);
    }

    [TestMethod]
    [DataRow("ntfs", Fixed)]
    [DataRow("refs", Fixed)]
    [DataRow("ntfs", Removable)]
    public void OnWindows_NtfsOrRefsOnAVolumeThatIsNotRemote_OffersAShadowCopyOfIt(string fileSystem, uint driveType)
    {
        Assert.AreEqual(
            new VolumeSnapshotOffer.Vss(VolumeGuidPath), WindowsVolumes.Offer(fileSystem, driveType, VolumeGuidPath, @"E:\"));
    }

    [TestMethod]
    public void OnWindows_ANetworkDrive_OffersNone_NamingIt()
    {
        Assert.IsInstanceOfType<VolumeSnapshotOffer.None>(WindowsVolumes.Offer("ntfs", Remote, null, @"Z:\"), out var offer);

        Assert.AreEqual(@"this root is on network drive Z:\, which only its server can snapshot; captures will be live", offer.Reason);
    }

    [TestMethod]
    [DataRow("fat32")]
    [DataRow("exfat")]
    [DataRow("fat")]
    public void OnWindows_FatOrExFat_OffersNone_NamingIt(string fileSystem)
    {
        Assert.IsInstanceOfType<VolumeSnapshotOffer.None>(WindowsVolumes.Offer(fileSystem, Removable, VolumeGuidPath, @"E:\"), out var offer);

        Assert.AreEqual($"this root is on {fileSystem}, which offers no volume snapshot; captures will be live", offer.Reason);
    }

    [TestMethod]
    public void OnWindows_AVolumeWithNoVolumeName_IsNotIdentified()
    {
        Assert.AreEqual(VolumeDescription.NotIdentified.Offer, WindowsVolumes.Offer("ntfs", Fixed, null, @"S:\"));
    }

    [TestMethod]
    public void OnMacOS_Apfs_OffersAnApfsVolumeSnapshotOfItsDevice()
    {
        Assert.AreEqual(new VolumeSnapshotOffer.Apfs("/dev/disk3s5"), MacVolumes.Offer("apfs", "/dev/disk3s5"));
    }

    [TestMethod]
    [DataRow("hfs", "/dev/disk4s2", "offers no volume snapshot")]
    [DataRow("msdos", "/dev/disk5s1", "offers no volume snapshot")]
    [DataRow("exfat", "/dev/disk5s1", "offers no volume snapshot")]
    [DataRow("smbfs", "//someone@server/share", "a network file system")]
    [DataRow("nfs", "server:/export", "a network file system")]
    public void OnMacOS_AnythingButApfs_OffersNone_AndSaysWhichItIs(string fileSystem, string device, string why)
    {
        Assert.IsInstanceOfType<VolumeSnapshotOffer.None>(MacVolumes.Offer(fileSystem, device), out var offer);

        Assert.Contains(fileSystem, offer.Reason, StringComparison.Ordinal);
        Assert.Contains(why, offer.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ASourceThatDoesNotDescribeAVolume_SaysItCouldNotBeIdentified()
    {
        IFileSystemSource source = new SaysNothingOfVolumes();

        Assert.AreEqual(VolumeDescription.NotIdentified, source.DescribeVolume("/home/someone"));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "/proc is Linux's")]
    [PlatformTrait(TestPlatforms.Linux)]
    public void OnLinux_ARootDeclaredThroughALink_IsOnTheLinkTargetsVolume()
    {
        var link = Path.Combine(_root, "process");
        File.CreateSymbolicLink(link, "/proc");
        var source = new LocalFileSystemSource();

        var description = source.DescribeVolume(link);

        Assert.AreEqual("/proc", description.MountPoint);
        Assert.AreEqual("proc", description.FileSystem);
        Assert.AreEqual("proc", source.Probe(link).Name);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the runner's Linux temporary directory is what this asserts")]
    [PlatformTrait(TestPlatforms.Linux)]
    public void OnLinux_TheTemporaryDirectory_IsOnExt4WithNoVolumeManager()
    {
        // The runner keeps it on ext4 on a plain partition. A machine that
        // keeps it elsewhere says so, by the kernel's own word rather than
        // the probe's.
        var temp = Path.GetTempPath();
        if (!OnExt4(temp) || OnDeviceMapper(temp))
        {
            Assert.Inconclusive("the temporary directory is not on ext4 on a plain partition here");
        }

        var source = new LocalFileSystemSource();
        var description = source.DescribeVolume(temp);

        Assert.AreEqual("ext4", description.FileSystem);
        Assert.IsNotNull(description.MountPoint);
        Assert.AreEqual("this root is on ext4 with no volume manager; captures will be live", None(description).Reason);
        Assert.AreEqual("ext4", source.Probe(temp).Name);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "the runner's Windows temporary directory is what this asserts")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_TheTemporaryDirectory_OffersAShadowCopyOfItsVolume()
    {
        var temp = Path.GetFullPath(Path.GetTempPath());
        var drive = new DriveInfo(Path.GetPathRoot(temp)!);
        if (drive.DriveFormat != "NTFS" || drive.DriveType != DriveType.Fixed)
        {
            Assert.Inconclusive("the temporary directory is not on NTFS on a fixed drive here");
        }

        var source = new LocalFileSystemSource();
        var description = source.DescribeVolume(temp);

        Assert.AreEqual(Path.GetPathRoot(temp), description.MountPoint);
        Assert.AreEqual("ntfs", description.FileSystem);
        Assert.IsInstanceOfType<VolumeSnapshotOffer.Vss>(description.Offer, out var offer);
        Assert.MatchesRegex(@"^\\\\\?\\Volume\{[0-9a-fA-F-]{36}\}\\$", offer.VolumeGuidPath);
        Assert.AreEqual(offer.VolumeGuidPath, description.Source);
        Assert.AreEqual("ntfs", source.Probe(temp).Name);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "a volume mounted at a folder is a Windows one here")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_ARootUnderAVolumeMountedAtAFolder_IsOnThatVolume()
    {
        // CI makes a ReFS volume for the journal tests and names a folder on
        // it; mounted again at a folder on the NTFS temporary drive, a root
        // under that folder is on ReFS, whatever its drive letter's volume is.
        var refsFolder = Environment.GetEnvironmentVariable(ReFSChangeJournalTests.Variable);
        if (string.IsNullOrEmpty(refsFolder))
        {
            Assert.Inconclusive($"no folder on a ReFS volume is named in {ReFSChangeJournalTests.Variable}");
            return;
        }

        var volume = new char[64];
        Assert.IsTrue(
            GetVolumeNameForVolumeMountPoint(Path.GetPathRoot(Path.GetFullPath(refsFolder))!, volume, (uint)volume.Length),
            $"the ReFS volume's name: error {Marshal.GetLastPInvokeError()}");
        var volumeName = new string(volume, 0, Array.IndexOf(volume, '\0'));

        var mountPoint = Path.Combine(_root, "mounted") + @"\";
        Directory.CreateDirectory(mountPoint);
        if (!SetVolumeMountPoint(mountPoint, volumeName))
        {
            Assert.Inconclusive($"the ReFS volume could not be mounted at a folder here: error {Marshal.GetLastPInvokeError()}");
            return;
        }

        try
        {
            var source = new LocalFileSystemSource();
            var root = Path.Combine(mountPoint, "journal-tests");

            Assert.AreEqual("refs", source.Probe(root).Name);
            var description = source.DescribeVolume(root);
            Assert.AreEqual(mountPoint, description.MountPoint);
            Assert.AreEqual(new VolumeSnapshotOffer.Vss(volumeName), description.Offer);
        }
        finally
        {
            Assert.IsTrue(DeleteVolumeMountPoint(mountPoint), $"unmounting the folder: error {Marshal.GetLastPInvokeError()}");
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.MacOs, "the runner's macOS temporary directory is what this asserts")]
    [PlatformTrait(TestPlatforms.MacOs)]
    public void OnMacOS_TheTemporaryDirectory_OffersAnApfsVolumeSnapshot()
    {
        // The temporary directory is on the startup disk's data volume, which
        // macOS has kept on APFS since 10.13.
        var temp = Path.GetTempPath();
        var source = new LocalFileSystemSource();
        var description = source.DescribeVolume(temp);

        Assert.AreEqual("apfs", description.FileSystem);
        Assert.IsInstanceOfType<VolumeSnapshotOffer.Apfs>(description.Offer, out var offer);
        Assert.StartsWith("/dev/disk", offer.Device, StringComparison.Ordinal);
        Assert.AreEqual(offer.Device, description.Source);
        Assert.IsNotNull(description.MountPoint);
        Assert.AreEqual("apfs", source.Probe(temp).Name);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.MacOs, "hdiutil is macOS's")]
    [PlatformTrait(TestPlatforms.MacOs)]
    [SupportedOSPlatform("macos")]
    public void OnMacOS_ARootOnAnHfsPlusVolume_IsNamedHfs_AndOffersNone()
    {
        var image = Path.Combine(_root, "image.dmg");
        var mount = Path.Combine(_root, "mounted");
        Directory.CreateDirectory(mount);
        PhysicalDiskTests.Run("hdiutil", "create", "-size", "8m", "-fs", "HFS+", "-volname", "fbp", image);
        var device = PhysicalDiskTests.WholeDisk(
            PhysicalDiskTests.Run("hdiutil", "attach", "-nobrowse", "-mountpoint", mount, image));
        try
        {
            var source = new LocalFileSystemSource();
            var root = Path.Combine(mount, "folder");
            Directory.CreateDirectory(root);

            Assert.AreEqual("hfs", source.Probe(root).Name);
            var description = source.DescribeVolume(root);
            Assert.AreEqual("hfs", description.FileSystem);
            Assert.AreEqual(
                "this root is on hfs, which offers no volume snapshot; captures will be live", None(description).Reason);
        }
        finally
        {
            PhysicalDiskTests.Detach(device);
        }
    }

    /// <summary>The table's text, a line each, as the kernel ends them.</summary>
    private static string Table(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>Where no sysfs is: no device is device-mapper's.</summary>
    private static string NoSysFs => Path.Combine(Path.GetTempPath(), "fbp-no-sysfs-" + Guid.NewGuid().ToString("n"));

    /// <summary>A stat that finds nothing, for a volume whose offer stats nothing.</summary>
    private static (ulong Device, ulong Inode)? NoStat(string path) => null;

    /// <summary>A Linux description of <paramref name="path"/> where the root is ext4 on a plain partition and <paramref name="mounts"/> are mounted over it.</summary>
    private static VolumeDescription Describe(string[] mounts, string path) =>
        LinuxVolumes.Describe(Table([Ext4Root, .. mounts]), path, NoSysFs, NoStat);

    private static VolumeSnapshotOffer.None None(VolumeDescription description)
    {
        Assert.IsInstanceOfType<VolumeSnapshotOffer.None>(description.Offer, out var none);
        return none;
    }

    private static Func<string, (ulong Device, ulong Inode)?> Stats(params (string Path, ulong Device, ulong Inode)[] entries)
    {
        var byPath = entries.ToDictionary(entry => entry.Path, entry => (entry.Device, entry.Inode), StringComparer.Ordinal);
        return path => byPath.TryGetValue(path, out var found) ? found : null;
    }

    /// <summary>A sysfs tree whose devices are each device-mapper's, with the uuid and name it gives them.</summary>
    private string SysFs(params (string Number, string Uuid, string Name)[] devices)
    {
        var sys = Path.Combine(_root, "sys");
        foreach (var (number, uuid, name) in devices)
        {
            var dm = Path.Combine(sys, "dev", "block", number, "dm");
            Directory.CreateDirectory(dm);
            File.WriteAllText(Path.Combine(dm, "uuid"), uuid + "\n");
            File.WriteAllText(Path.Combine(dm, "name"), name + "\n");
        }

        return sys;
    }

    /// <summary>
    /// Gives a device in a sysfs tree a device beneath it, as sysfs's
    /// <c>slaves</c> folder names one: a device-mapper device where it has a
    /// uuid, a plain one where it has none.
    /// </summary>
    private static void Slave(string sys, string number, string slave, string? uuid)
    {
        var beneath = Path.Combine(sys, "dev", "block", number, "slaves", slave);
        Directory.CreateDirectory(beneath);
        if (uuid is not null)
        {
            Directory.CreateDirectory(Path.Combine(beneath, "dm"));
            File.WriteAllText(Path.Combine(beneath, "dm", "uuid"), uuid + "\n");
        }
    }

    private static bool OnExt4(string path)
    {
        // struct statfs leads with f_type on every 64-bit Linux; ext2, ext3
        // and ext4 share one magic number.
        var buffer = new byte[256];
        return Statfs(path, buffer) == 0 && BinaryPrimitives.ReadInt64LittleEndian(buffer) == 0xEF53;
    }

    private static bool OnDeviceMapper(string path)
    {
        Assert.IsTrue(LocalFileSystemSource.TryStat(path, out var stat));
        return Directory.Exists($"/sys/dev/block/{stat.Device >> 32}:{(uint)stat.Device}/dm");
    }

    [LibraryImport("libc", EntryPoint = "statfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statfs(string path, byte[] buffer);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint length);

    [LibraryImport("kernel32", EntryPoint = "SetVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetVolumeMountPoint(string mountPoint, string volumeName);

    [LibraryImport("kernel32", EntryPoint = "DeleteVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteVolumeMountPoint(string mountPoint);

    /// <summary>A source that says nothing of the volumes it reads.</summary>
    private sealed class SaysNothingOfVolumes : IFileSystemSource
    {
        public SourceFilesystemInfo Probe(string rootPath) => throw new NotSupportedException();

        public RevalidationProbe? Revalidate(ScanEntry entry) => throw new NotSupportedException();

        public IAsyncEnumerable<ScanEvent> ScanAsync(string rootPath, ScanOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Stream OpenRead(ScanEntry entry) => throw new NotSupportedException();

        public Stream OpenAlternateStream(ScanEntry entry, string streamName) => throw new NotSupportedException();

        public ulong? DeviceOf(string path) => null;

        public string? FreeAgain(ScanEntry entry) => null;

        public string? NameAccount(AccountNameKind kind, uint number) => null;

        public AccountName? NameAccount(ReadOnlySpan<byte> sid) => null;
    }
}
