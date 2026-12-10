using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// Which physical disks a path's volume lives on (FR-DEST-017, ADR-0233 §5):
/// on Linux from sysfs, on Windows from the volume's disk extents, on macOS
/// from what diskutil says of the volume. A volume over several disks is all
/// of them: a device-mapper or md volume is the disks beneath it, and an
/// APFS volume is its container's physical stores. A disk that is virtual
/// (a loop device, a mounted disk image or virtual hard disk) or a volume no
/// disk holds (a network share, a memory file system) is not established,
/// and the answer is null rather than a guess.
/// </summary>
[TestClass]
public sealed class PhysicalDiskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fbp-disk-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_APartition_IsItsDisk()
    {
        var sys = SysFs();
        Disk(sys, "pci0000:00/0000:00:1f.2/ata1/host0/block/sda", partitions: ["sda1", "sda2"]);
        Device(sys, "8:2", "pci0000:00/0000:00:1f.2/ata1/host0/block/sda/sda2");

        CollectionAssert.AreEqual(new[] { "sda" }, PhysicalDisk.LinuxDisks(sys, 8, 2)!.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_AWholeDisk_IsItself()
    {
        var sys = SysFs();
        Disk(sys, "pci0000:00/0000:00:02.0/virtio1/block/vda", partitions: []);
        Device(sys, "254:0", "pci0000:00/0000:00:02.0/virtio1/block/vda");

        CollectionAssert.AreEqual(new[] { "vda" }, PhysicalDisk.LinuxDisks(sys, 254, 0)!.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_ADeviceMapperVolume_IsTheDiskBeneathIt()
    {
        // An encrypted or LVM volume on a partition of nvme0n1.
        var sys = SysFs();
        Disk(sys, "pci0000:00/0000:00:1d.0/nvme/nvme0/nvme0n1", partitions: ["nvme0n1p3"]);
        Virtual(sys, "dm-0", slaves: [("nvme0n1p3", "pci0000:00/0000:00:1d.0/nvme/nvme0/nvme0n1/nvme0n1p3")]);
        Device(sys, "253:0", "virtual/block/dm-0");

        CollectionAssert.AreEqual(new[] { "nvme0n1" }, PhysicalDisk.LinuxDisks(sys, 253, 0)!.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_AVolumeOverTwoDisks_IsBoth()
    {
        // An LVM volume on an md mirror of sda1 and sdb1: two layers down, two disks.
        var sys = SysFs();
        Disk(sys, "pci0000:00/ata1/block/sda", partitions: ["sda1"]);
        Disk(sys, "pci0000:00/ata2/block/sdb", partitions: ["sdb1"]);
        Virtual(sys, "md0", slaves: [("sda1", "pci0000:00/ata1/block/sda/sda1"), ("sdb1", "pci0000:00/ata2/block/sdb/sdb1")]);
        Virtual(sys, "dm-1", slaves: [("md0", "virtual/block/md0")]);
        Device(sys, "253:1", "virtual/block/dm-1");

        CollectionAssert.AreEqual(new[] { "sda", "sdb" }, PhysicalDisk.LinuxDisks(sys, 253, 1)!.ToArray());
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_AVirtualDiskOrAMissingDevice_IsNotEstablished()
    {
        // A loop device is a file somewhere else, which may be on any disk.
        var sys = SysFs();
        Virtual(sys, "loop0", slaves: []);
        Device(sys, "7:0", "virtual/block/loop0");

        Assert.IsNull(PhysicalDisk.LinuxDisks(sys, 7, 0));
        Assert.IsNull(PhysicalDisk.LinuxDisks(sys, 9, 9));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "the fixture is a sysfs tree of symbolic links")]
    public void OnLinux_AVolumeOverADiskAndAFile_IsNotEstablished()
    {
        // A mirror of a partition and a loop device: half of it is a file
        // that may be on any disk, so the whole is not known.
        var sys = SysFs();
        Disk(sys, "pci0000:00/ata1/block/sda", partitions: ["sda1"]);
        Virtual(sys, "loop0", slaves: []);
        Virtual(sys, "md1", slaves: [("sda1", "pci0000:00/ata1/block/sda/sda1"), ("loop0", "virtual/block/loop0")]);
        Device(sys, "9:1", "virtual/block/md1");

        Assert.IsNull(PhysicalDisk.LinuxDisks(sys, 9, 1));
    }

    [TestMethod]
    public void OnWindows_AVolumesExtents_NameEachDiskItLivesOn()
    {
        // VOLUME_DISK_EXTENTS: the count, four bytes of alignment, then a
        // 24-byte DISK_EXTENT for each, its disk number first.
        var extents = new byte[8 + (3 * 24)];
        BinaryPrimitives.WriteUInt32LittleEndian(extents, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(8 + 24), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(8 + 48), 2);

        CollectionAssert.AreEqual(
            new[] { "PhysicalDrive0", "PhysicalDrive2" }, PhysicalDisk.WindowsDisks(extents)!.ToArray());
        Assert.IsNull(PhysicalDisk.WindowsDisks(new byte[8]), "a volume on no disk is not established");
    }

    [TestMethod]
    public void OnMacOS_AnApfsVolume_IsItsContainersPhysicalStores()
    {
        // The volume's whole disk is the container APFS synthesizes, not a
        // disk at all; its physical stores are partitions of real ones.
        const string Fusion = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
                <key>APFSPhysicalStores</key>
                <array>
                    <dict><key>APFSPhysicalStore</key><string>disk0s2</string></dict>
                    <dict><key>APFSPhysicalStore</key><string>disk1s2</string></dict>
                </array>
                <key>BusProtocol</key><string>Apple Fabric</string>
                <key>DeviceIdentifier</key><string>disk3s5</string>
                <key>ParentWholeDisk</key><string>disk3</string>
            </dict>
            </plist>
            """;

        CollectionAssert.AreEqual(new[] { "disk0", "disk1" }, PhysicalDisk.MacDisks(Fusion)!.ToArray());
    }

    [TestMethod]
    public void OnMacOS_AVolumeOnAPartition_IsItsWholeDisk()
    {
        const string External = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
                <key>BusProtocol</key><string>USB</string>
                <key>DeviceIdentifier</key><string>disk4s2</string>
                <key>FilesystemType</key><string>hfs</string>
                <key>ParentWholeDisk</key><string>disk4</string>
            </dict>
            </plist>
            """;

        CollectionAssert.AreEqual(new[] { "disk4" }, PhysicalDisk.MacDisks(External)!.ToArray());
    }

    [TestMethod]
    public void OnMacOS_ADiskImage_IsNotEstablished()
    {
        const string Image = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0">
            <dict>
                <key>BusProtocol</key><string>Disk Image</string>
                <key>DeviceIdentifier</key><string>disk5s1</string>
                <key>ParentWholeDisk</key><string>disk5</string>
            </dict>
            </plist>
            """;

        Assert.IsNull(PhysicalDisk.MacDisks(Image));
        Assert.IsNull(PhysicalDisk.MacDisks("not a property list"));
    }

    [TestMethod]
    public void TheTemporaryDirectory_IsOnAnEstablishedDisk()
    {
        // Every runner keeps it on a disk. A container whose root is a
        // layered or memory file system keeps it on no disk, and says so.
        if (OperatingSystem.IsLinux() && !OnABlockDevice(Path.GetTempPath()))
        {
            Assert.Inconclusive("the temporary directory is on no block device here");
        }

        var disks = PhysicalDisk.Identify(Path.GetTempPath());

        Assert.IsNotNull(disks, "the temporary directory's disk is established");
        Assert.IsNotEmpty(disks);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "a virtual hard disk is a Windows one here")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_AVolumeOnAVirtualHardDisk_IsNotEstablished()
    {
        // CI mounts a virtual hard disk for the ReFS journal tests and names
        // a folder on it; the disk is a file on another, which may be any.
        var folder = Environment.GetEnvironmentVariable(ReFSChangeJournalTests.Variable);
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Inconclusive($"no folder on a virtual hard disk is named in {ReFSChangeJournalTests.Variable}");
            return;
        }

        Assert.IsNull(PhysicalDisk.Identify(folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.MacOs, "hdiutil is macOS's")]
    [PlatformTrait(TestPlatforms.MacOs)]
    [SupportedOSPlatform("macos")]
    public void OnMacOS_AMountedDiskImage_IsNotEstablished()
    {
        var image = Path.Combine(_root, "image.dmg");
        var mount = Path.Combine(_root, "mounted");
        Directory.CreateDirectory(mount);
        Run("hdiutil", "create", "-size", "8m", "-fs", "HFS+", "-volname", "fbp", image);
        var device = WholeDisk(Run("hdiutil", "attach", "-nobrowse", "-mountpoint", mount, image));
        try
        {
            Assert.IsNull(PhysicalDisk.Identify(Path.Combine(mount, "folder")));
        }
        finally
        {
            Detach(device);
        }
    }

    /// <summary>The whole disk an attach names first, <c>/dev/diskN</c>, not one of its slices.</summary>
    internal static string WholeDisk(string attachOutput)
    {
        var device = Regex.Match(attachOutput, @"^(/dev/disk\d+)\s", RegexOptions.Multiline);
        Assert.IsTrue(device.Success, attachOutput);
        return device.Groups[1].Value;
    }

    /// <summary>
    /// Detaches a disk image by its disk, asking again while macOS says the
    /// disk is busy. An eject can be refused with Resource busy (16) for a
    /// while after the image was attached and asked about, while a system
    /// process still holds the disk, and that says nothing of what the test
    /// asserted. A refused eject may already have unmounted the volume, so
    /// the next attempt names the disk, which outlives its mount point.
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal static void Detach(string device)
    {
        var (code, error) = (0, string.Empty);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0)
            {
                Thread.Sleep(TimeSpan.FromSeconds(5));
            }

            (code, _, error) = Exec("hdiutil", "detach", "-force", device);
            if (code == 0 || !File.Exists(device))
            {
                return;
            }
        }

        Assert.AreEqual(0, code, $"hdiutil detach -force {device}: {error}");
    }

    private static bool OnABlockDevice(string path)
    {
        Assert.IsTrue(LocalFileSystemSource.TryStat(path, out var stat));
        // statx keeps the major number in the upper half; zero is anonymous.
        return stat.Device >> 32 != 0;
    }

    internal static string Run(string program, params string[] arguments)
    {
        var (code, output, error) = Exec(program, arguments);
        Assert.AreEqual(0, code, $"{program} {string.Join(' ', arguments)}: {error}");
        return output;
    }

    private static (int Code, string Output, string Error) Exec(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    private string SysFs()
    {
        var sys = Path.Combine(_root, "sys");
        Directory.CreateDirectory(Path.Combine(sys, "dev", "block"));
        Directory.CreateDirectory(Path.Combine(sys, "devices", "virtual", "block"));
        return sys;
    }

    private static void Disk(string sys, string device, string[] partitions)
    {
        var disk = Path.Combine(sys, "devices", device);
        Directory.CreateDirectory(Path.Combine(disk, "slaves"));
        foreach (var partition in partitions)
        {
            Directory.CreateDirectory(Path.Combine(disk, partition));
            File.WriteAllText(Path.Combine(disk, partition, "partition"), "1\n");
        }
    }

    private static void Virtual(string sys, string name, (string Name, string Device)[] slaves)
    {
        var device = Path.Combine(sys, "devices", "virtual", "block", name);
        Directory.CreateDirectory(Path.Combine(device, "slaves"));
        foreach (var (slave, target) in slaves)
        {
            File.CreateSymbolicLink(
                Path.Combine(device, "slaves", slave),
                Path.GetRelativePath(Path.Combine(device, "slaves"), Path.Combine(sys, "devices", target)));
        }
    }

    private static void Device(string sys, string number, string device) =>
        File.CreateSymbolicLink(
            Path.Combine(sys, "dev", "block", number),
            Path.Combine("..", "..", "devices", device));
}
