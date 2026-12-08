using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// Names the physical disks behind a path's volume (ADR-0051, ADR-0233 §5):
/// on Linux from sysfs, on Windows from the volume's disk extents, on macOS
/// from what <c>diskutil</c> says of the volume. A volume over several disks
/// is all of them: a device-mapper or md volume is the disks beneath it, a
/// Windows volume every disk it has an extent on, an APFS volume its
/// container's physical stores.
/// </summary>
/// <remarks>
/// Where the disks cannot be named honestly the answer is null, never a
/// guess. A memory or network file system has no disk. A virtual disk — a
/// loop device, a mounted disk image or virtual hard disk, a storage pool's
/// virtual disk — is a file or a layout over disks the platform does not
/// name here, so it could be on any of them.
/// </remarks>
public static partial class PhysicalDisk
{
    /// <summary>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS: the volume's extents, each naming its disk.</summary>
    private const uint VolumeGetVolumeDiskExtents = 0x0056_0000;

    /// <summary>IOCTL_STORAGE_QUERY_PROPERTY: a disk's descriptor, its bus type among it.</summary>
    private const uint StorageQueryProperty = 0x002D_1400;

    private const uint FileShareReadWrite = 0x1 | 0x2;
    private const uint OpenExisting = 3;
    private const int ErrorMoreData = 234;

    /// <summary>The physical disks a path's volume lives on, sorted, or null when they cannot be established.</summary>
    /// <param name="path">Any path on the volume; the nearest existing ancestor is consulted.</param>
    /// <returns>Each disk's stable name (<c>sda</c>, <c>PhysicalDrive1</c>, <c>disk0</c>), or null.</returns>
    public static IReadOnlyCollection<string>? Identify(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || NearestExisting(path) is not { } probe)
        {
            return null;
        }

        try
        {
            if (OperatingSystem.IsLinux())
            {
                return IdentifyOnLinux(probe);
            }

            if (OperatingSystem.IsWindows())
            {
                return IdentifyOnWindows(probe);
            }

            if (OperatingSystem.IsMacOS())
            {
                return IdentifyOnMac(probe);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }

        return null;
    }

    /// <summary>The whole disks behind the block device <paramref name="major"/>:<paramref name="minor"/>, read from <paramref name="sysRoot"/>.</summary>
    /// <param name="sysRoot">Where sysfs is mounted: <c>/sys</c>, or a test's tree shaped like it.</param>
    /// <param name="major">The device's major number.</param>
    /// <param name="minor">The device's minor number.</param>
    /// <returns>The disks, sorted, or null when the device is virtual or not there.</returns>
    internal static IReadOnlyCollection<string>? LinuxDisks(string sysRoot, uint major, uint minor)
    {
        var node = new DirectoryInfo(Path.Combine(sysRoot, "dev", "block", $"{major}:{minor}"));
        if (node.LinkTarget is null)
        {
            return null;
        }

        var disks = new SortedSet<string>(StringComparer.Ordinal);
        var device = Path.GetFullPath(Path.Combine(node.Parent!.FullName, node.LinkTarget));
        return Collect(device, disks, depth: 0) ? [.. disks] : null;
    }

    /// <summary>The disks a VOLUME_DISK_EXTENTS structure names, sorted, or null when it names none.</summary>
    /// <param name="extents">The structure as IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS returned it.</param>
    /// <returns>Each disk as <c>PhysicalDriveN</c>.</returns>
    internal static IReadOnlyCollection<string>? WindowsDisks(ReadOnlySpan<byte> extents)
    {
        if (extents.Length < 8)
        {
            return null;
        }

        // The count, four bytes of alignment, then a 24-byte DISK_EXTENT for
        // each: its disk number, alignment, its offset and its length.
        var count = BinaryPrimitives.ReadUInt32LittleEndian(extents);
        var numbers = new SortedSet<uint>();
        for (var index = 0; index < count && 8 + ((index + 1) * 24) <= extents.Length; index++)
        {
            numbers.Add(BinaryPrimitives.ReadUInt32LittleEndian(extents[(8 + (index * 24))..]));
        }

        return numbers.Count == 0 ? null : [.. numbers.Select(number => $"PhysicalDrive{number}")];
    }

    /// <summary>The whole disks <c>diskutil info -plist</c>'s answer for a volume names, sorted, or null.</summary>
    /// <param name="infoPlist">The property list diskutil printed.</param>
    /// <returns>The disks, or null for a disk image or an answer that is not a property list.</returns>
    internal static IReadOnlyCollection<string>? MacDisks(string infoPlist)
    {
        Dictionary<string, XElement> info;
        try
        {
            // The answer names Apple's DTD, which is never fetched.
            using var reader = XmlReader.Create(
                new StringReader(infoPlist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var dict = XDocument.Load(reader).Root?.Element("dict");
            if (dict is null)
            {
                return null;
            }

            // A property list's dictionary is a key element followed by its value.
            info = dict.Elements("key")
                .Where(key => key.ElementsAfterSelf().Any())
                .GroupBy(key => key.Value, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().ElementsAfterSelf().First(), StringComparer.Ordinal);
        }
        catch (XmlException)
        {
            return null;
        }

        if (info.TryGetValue("BusProtocol", out var bus) && string.Equals(bus.Value, "Disk Image", StringComparison.Ordinal))
        {
            return null;
        }

        var disks = new SortedSet<string>(StringComparer.Ordinal);
        if (info.TryGetValue("APFSPhysicalStores", out var stores))
        {
            // The container APFS synthesizes is the volume's whole disk; the
            // disks are its stores' own.
            foreach (var store in stores.Descendants("string"))
            {
                if (WholeDisk().Match(store.Value) is { Success: true } match)
                {
                    disks.Add(match.Value);
                }
            }
        }
        else if (info.TryGetValue("ParentWholeDisk", out var whole) && WholeDisk().IsMatch(whole.Value))
        {
            disks.Add(whole.Value);
        }

        return disks.Count == 0 ? null : [.. disks];
    }

    private static IReadOnlyCollection<string>? IdentifyOnLinux(string probe)
    {
        if (!LocalFileSystemSource.TryStat(probe, out var stat))
        {
            return null;
        }

        // The stat is statx's, which keeps the major number above the minor
        // rather than packing them as glibc's dev_t does.
        var major = (uint)(stat.Device >> 32);
        var minor = (uint)stat.Device;

        // Anonymous devices — tmpfs, overlay, network mounts — have no disk.
        return major == 0 ? null : LinuxDisks("/sys", major, minor);
    }

    /// <summary>Adds the disks beneath the sysfs block device directory <paramref name="device"/>; false when one cannot be named.</summary>
    private static bool Collect(string device, SortedSet<string> disks, int depth)
    {
        // Stacks are a few layers deep (dm-crypt on LVM on md); a loop in a
        // tree that is not sysfs must not recurse for ever.
        if (depth > 16 || !Directory.Exists(device))
        {
            return false;
        }

        // A partition's directory sits inside its disk's.
        if (File.Exists(Path.Combine(device, "partition")))
        {
            return Collect(Path.GetDirectoryName(device)!, disks, depth + 1);
        }

        var slaves = Path.Combine(device, "slaves");
        var beneath = Directory.Exists(slaves) ? new DirectoryInfo(slaves).GetFileSystemInfos() : [];
        if (beneath.Length > 0)
        {
            foreach (var slave in beneath)
            {
                var target = slave.LinkTarget is { } link ? Path.GetFullPath(Path.Combine(slaves, link)) : slave.FullName;
                if (!Collect(target, disks, depth + 1))
                {
                    return false;
                }
            }

            return true;
        }

        // A virtual device with nothing beneath it — a loop device, a RAM
        // disk — is a file or memory somewhere else.
        if (device.Contains($"{Path.DirectorySeparatorChar}virtual{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            return false;
        }

        disks.Add(Path.GetFileName(device));
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyCollection<string>? IdentifyOnWindows(string probe)
    {
        var mount = new char[1024];
        if (!GetVolumePathName(probe, mount, (uint)mount.Length))
        {
            return null;
        }

        var root = new string(mount, 0, Array.IndexOf(mount, '\0'));

        // A network share, a RAM disk or a disc has no disk of its own to
        // name: 2 is removable, 3 fixed.
        if (GetDriveType(root) is not (2 or 3))
        {
            return null;
        }

        var name = new char[64];
        if (!GetVolumeNameForVolumeMountPoint(root, name, (uint)name.Length))
        {
            return null;
        }

        // \\?\Volume{guid}\ names the volume's root; without the separator it
        // names the volume device, which takes the control code.
        var volume = new string(name, 0, Array.IndexOf(name, '\0')).TrimEnd('\\');
        using var handle = CreateFile(volume, 0, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            return null;
        }

        var extents = new byte[8 + (24 * 4)];
        uint returned;
        while (!DeviceIoControl(handle, VolumeGetVolumeDiskExtents, 0, 0, extents, (uint)extents.Length, out returned, 0))
        {
            if (Marshal.GetLastPInvokeError() != ErrorMoreData || extents.Length >= 8 + (24 * 4096))
            {
                return null;
            }

            extents = new byte[extents.Length * 4];
        }

        var disks = WindowsDisks(extents.AsSpan(0, (int)returned));
        return disks is not null && disks.All(IsPhysicalOnWindows) ? disks : null;
    }

    /// <summary>Whether a disk is on a bus that holds its own media, not a file or a pool's layout.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsPhysicalOnWindows(string disk)
    {
        using var handle = CreateFile($@"\\.\{disk}", 0, FileShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            return false;
        }

        // STORAGE_PROPERTY_QUERY for StorageDeviceProperty, a standard query.
        Span<byte> query = stackalloc byte[12];
        query.Clear();
        var descriptor = new byte[1024];
        if (!DeviceIoControl(handle, StorageQueryProperty, query, (uint)query.Length, descriptor, (uint)descriptor.Length, out var returned, 0)
            || returned < 32)
        {
            return false;
        }

        // STORAGE_DEVICE_DESCRIPTOR's bus type: 15 is a file-backed virtual
        // disk (a mounted virtual hard disk), 16 a storage pool's layout over
        // disks it does not name. A hypervisor's disk is the machine's own.
        var busType = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(28));
        return busType is not (15 or 16);
    }

    private static IReadOnlyCollection<string>? IdentifyOnMac(string probe)
    {
        // diskutil answers for a mount point, so ask it for the one the path
        // is under: the longest that is a prefix of it. The mount table names
        // real paths, and /var and /tmp are links to /private's.
        var real = Canonical(probe);
        var mount = DriveInfo.GetDrives()
            .Select(drive => drive.RootDirectory.FullName)
            .Where(root => IsUnder(real, root))
            .OrderByDescending(root => root.Length)
            .FirstOrDefault();
        if (mount is null)
        {
            return null;
        }

        var start = new ProcessStartInfo("/usr/sbin/diskutil")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("info");
        start.ArgumentList.Add("-plist");
        start.ArgumentList.Add(mount);

        using var process = Process.Start(start);
        if (process is null)
        {
            return null;
        }

        var errors = process.StandardError.ReadToEndAsync();
        var plist = process.StandardOutput.ReadToEnd();
        _ = errors.GetAwaiter().GetResult();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            return null;
        }

        // A network or memory file system is not a disk diskutil knows.
        return process.ExitCode == 0 ? MacDisks(plist) : null;
    }

    private static string Canonical(string path)
    {
        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, part);
            current = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
        }

        return current;
    }

    private static bool IsUnder(string path, string root)
    {
        var withSeparator = root.EndsWith('/') ? root : root + "/";
        return string.Equals(path, root.TrimEnd('/'), StringComparison.Ordinal)
            || path.StartsWith(withSeparator, StringComparison.Ordinal)
            || root == "/";
    }

    private static string? NearestExisting(string path)
    {
        var current = Path.GetFullPath(path);
        while (current is not null && !Directory.Exists(current) && !File.Exists(current))
        {
            current = Path.GetDirectoryName(current);
        }

        return current;
    }

    [GeneratedRegex(@"^disk\d+")]
    private static partial Regex WholeDisk();

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string fileName, [Out] char[] volumePathName, uint bufferLength);

    [LibraryImport("kernel32", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveType(string rootPathName);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint bufferLength);

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, nint securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, nint templateFile);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device, uint controlCode, nint inBuffer, uint inBufferSize,
        [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, nint overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device, uint controlCode, ReadOnlySpan<byte> inBuffer, uint inBufferSize,
        [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, nint overlapped);
}
