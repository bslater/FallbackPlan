using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FallbackPlan.Filesystem.Local.Resources;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// Why a volume offers no volume snapshot, where its filesystem's type says so
/// on any platform (ADR-0072 Amendment 2).
/// </summary>
internal static class VolumeOffers
{
    /// <summary>
    /// Why a network, memory, layered or user-space filesystem offers none;
    /// null for any other type.
    /// </summary>
    /// <param name="fileSystem">The filesystem's type, as the platform names it.</param>
    /// <returns>The reason, or null.</returns>
    public static string? WhyNone(string fileSystem) => fileSystem switch
    {
        "nfs" or "nfs4" or "cifs" or "smb3" or "smbfs" or "afpfs" or "webdav" or "9p" or "afs" or "ceph" or "glusterfs"
            or "lustre" or "ncpfs" or "coda" => Strings.FormatVolumeOffers_Network(fileSystem),
        "tmpfs" or "ramfs" => Strings.FormatVolumeOffers_Memory(fileSystem),
        "overlay" or "aufs" => Strings.FormatVolumeOffers_Layered(fileSystem),
        "fuse" or "fuseblk" => Strings.FormatVolumeOffers_UserSpace(fileSystem),
        _ when fileSystem.StartsWith("fuse.", StringComparison.Ordinal) => Strings.FormatVolumeOffers_UserSpace(fileSystem),
        _ => null,
    };

    /// <summary>Why a filesystem with no mechanism of its own offers none.</summary>
    /// <param name="fileSystem">The filesystem's type, as the platform names it.</param>
    /// <returns>The reason.</returns>
    public static string NoMechanism(string fileSystem) => Strings.FormatVolumeOffers_NoMechanism(fileSystem);
}

/// <summary>
/// The volume a path is on, on Linux, from the process's own mount table,
/// <c>/proc/self/mountinfo</c>, and the volume snapshot it offers (ADR-0072
/// Amendment 2).
/// </summary>
/// <remarks>
/// The process's own table, because a mount namespace, a service's private
/// temporary directory among them, is the process's. A Btrfs or ZFS volume
/// offers its own mechanism before any LVM volume beneath it.
/// </remarks>
internal static partial class LinuxVolumes
{
    /// <summary>The inode number of a Btrfs subvolume's root directory, in every subvolume.</summary>
    private const ulong SubvolumeRootInode = 256;

    /// <summary>The longest path <c>realpath</c> writes, its terminator included.</summary>
    private const int PathMax = 4096;

    /// <summary>The volume <paramref name="path"/> is on, its links resolved.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The volume, or <see cref="VolumeDescription.NotIdentified"/>.</returns>
    public static VolumeDescription Describe(string path) => Describe(ReadMountInfo(), Resolved(path), "/sys", Stat);

    /// <summary>The type of the filesystem <paramref name="path"/> is on, its links resolved.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The type, or <c>unknown</c>.</returns>
    public static string FileSystemOf(string path) => Holding(Parse(ReadMountInfo()), Resolved(path))?.FileSystem ?? "unknown";

    /// <summary>The volume <paramref name="path"/> is on, from a mount table's text.</summary>
    /// <param name="mountInfo">The table, as <c>/proc/self/mountinfo</c> gives it; null where it could not be read.</param>
    /// <param name="path">A full path with no link in it.</param>
    /// <param name="sysRoot">Where sysfs is: <c>/sys</c>, or a test's tree shaped like it.</param>
    /// <param name="stat">A path's device and inode, or null where it cannot be stated.</param>
    /// <returns>The volume, or <see cref="VolumeDescription.NotIdentified"/>.</returns>
    internal static VolumeDescription Describe(
        string? mountInfo, string path, string sysRoot, Func<string, (ulong Device, ulong Inode)?> stat) =>
        Holding(Parse(mountInfo), path) is { } mount
            ? new VolumeDescription(mount.MountPoint, mount.FileSystem, mount.Source, Offer(mount, path, sysRoot, stat))
            : VolumeDescription.NotIdentified;

    /// <summary>The mounts a table's text lists, in its order; a line that is not a mount's is passed over.</summary>
    /// <param name="mountInfo">The table's text, or null.</param>
    /// <returns>The mounts.</returns>
    internal static IReadOnlyList<Mount> Parse(string? mountInfo)
    {
        List<Mount> mounts = [];
        foreach (var line in (mountInfo ?? string.Empty).Split('\n'))
        {
            // Six fields, any number of optional ones, a lone dash, then the
            // type, the source and the superblock's options.
            var fields = line.Split(' ');
            var separator = fields.Length > 6 ? Array.IndexOf(fields, "-", 6) : -1;
            var device = fields.Length > 2 ? fields[2].Split(':') : [];
            if (separator < 0 || separator + 2 >= fields.Length || device.Length != 2
                || !uint.TryParse(device[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
                || !uint.TryParse(device[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            {
                continue;
            }

            mounts.Add(new Mount(
                major, minor, Unescape(fields[3]), Unescape(fields[4]), Unescape(fields[separator + 1]), Unescape(fields[separator + 2])));
        }

        return mounts;
    }

    /// <summary>
    /// The mount holding <paramref name="path"/>: the longest mount point that
    /// is the path or one of its ancestors by whole components, the later of
    /// two at one point, which hides the earlier.
    /// </summary>
    /// <param name="mounts">The table's mounts, in its order.</param>
    /// <param name="path">A full path with no link in it.</param>
    /// <returns>The mount, or null where none holds the path.</returns>
    internal static Mount? Holding(IReadOnlyList<Mount> mounts, string path)
    {
        Mount? holding = null;
        foreach (var mount in mounts)
        {
            if (Holds(mount.MountPoint, path) && (holding is null || mount.MountPoint.Length >= holding.MountPoint.Length))
            {
                holding = mount;
            }
        }

        return holding;
    }

    /// <summary>A path field as the table spells it, its octal escapes decoded.</summary>
    /// <remarks>
    /// The kernel escapes a space, a tab, a newline and a backslash in each
    /// path field as three octal digits (<c>\040</c>, <c>\011</c>,
    /// <c>\012</c>, <c>\134</c>), and nothing else.
    /// </remarks>
    /// <param name="field">The field.</param>
    /// <returns>The field decoded.</returns>
    internal static string Unescape(string field)
    {
        var decoded = new StringBuilder(field.Length);
        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' && index + 3 < field.Length
                && IsOctal(field[index + 1]) && IsOctal(field[index + 2]) && IsOctal(field[index + 3]))
            {
                decoded.Append((char)(((field[index + 1] - '0') << 6) | ((field[index + 2] - '0') << 3) | (field[index + 3] - '0')));
                index += 3;
            }
            else
            {
                decoded.Append(field[index]);
            }
        }

        return decoded.ToString();
    }

    /// <summary>
    /// The highest directory at or above <paramref name="path"/>, and below or
    /// at its mount point, on the path's own device, and whether it is a Btrfs
    /// subvolume's root. Each subvolume has a device of its own, so that
    /// directory is the root of the subvolume holding the path, where the
    /// mount reaches it.
    /// </summary>
    /// <param name="path">A full path with no link in it.</param>
    /// <param name="mountPoint">The mount point holding it, above which another mount's directories are.</param>
    /// <param name="stat">A path's device and inode, or null where it cannot be stated.</param>
    /// <returns>The directory and whether it is a subvolume's root, or null where the path cannot be stated.</returns>
    internal static (string Directory, bool IsSubvolumeRoot)? SubvolumeRoot(
        string path, string mountPoint, Func<string, (ulong Device, ulong Inode)?> stat)
    {
        if (stat(path) is not { } here)
        {
            return null;
        }

        var (directory, inode) = (path, here.Inode);
        while (!string.Equals(directory, mountPoint, StringComparison.Ordinal)
            && Parent(directory) is { } parent
            && stat(parent) is { } above
            && above.Device == here.Device)
        {
            (directory, inode) = (parent, above.Inode);
        }

        return (directory, inode == SubvolumeRootInode);
    }

    /// <summary>
    /// The volume group and logical volume a device-mapper name spells, or
    /// null where it spells none: <c>vg-lv</c>, each dash within either name
    /// doubled.
    /// </summary>
    /// <param name="name">The name, as sysfs's <c>dm/name</c> gives it.</param>
    /// <returns>The two names, or null.</returns>
    internal static (string VolumeGroup, string LogicalVolume)? LvmNames(string name)
    {
        for (var index = 0; index < name.Length; index++)
        {
            if (name[index] != '-')
            {
                continue;
            }

            if (index + 1 < name.Length && name[index + 1] == '-')
            {
                index++;
                continue;
            }

            var group = name[..index].Replace("--", "-", StringComparison.Ordinal);
            var volume = name[(index + 1)..].Replace("--", "-", StringComparison.Ordinal);
            return group.Length == 0 || volume.Length == 0 ? null : (group, volume);
        }

        return null;
    }

    private static VolumeSnapshotOffer Offer(
        Mount mount, string path, string sysRoot, Func<string, (ulong Device, ulong Inode)?> stat)
    {
        if (mount.FileSystem == "btrfs")
        {
            return SubvolumeRoot(path, mount.MountPoint, stat) switch
            {
                null => VolumeDescription.NotIdentified.Offer,
                { IsSubvolumeRoot: true } found => new VolumeSnapshotOffer.Btrfs(found.Directory),
                _ => new VolumeSnapshotOffer.None(Strings.FormatLinuxVolumes_SubvolumeOutOfReach(mount.Root)),
            };
        }

        if (mount.FileSystem == "zfs")
        {
            return new VolumeSnapshotOffer.Zfs(mount.Source, mount.MountPoint);
        }

        if (VolumeOffers.WhyNone(mount.FileSystem) is { } why)
        {
            return new VolumeSnapshotOffer.None(why);
        }

        // An anonymous device has no block device beneath it for a volume
        // manager to keep.
        if (mount.Major == 0)
        {
            return new VolumeSnapshotOffer.None(VolumeOffers.NoMechanism(mount.FileSystem));
        }

        var mapped = Path.Combine(sysRoot, "dev", "block", $"{mount.Major}:{mount.Minor}", "dm");
        if (ReadSys(Path.Combine(mapped, "uuid")) is not { } uuid)
        {
            return new VolumeSnapshotOffer.None(Strings.FormatLinuxVolumes_NoVolumeManager(mount.FileSystem));
        }

        var name = ReadSys(Path.Combine(mapped, "name"));
        if (!uuid.StartsWith("LVM-", StringComparison.Ordinal) || name is null || LvmNames(name) is not { } lvm)
        {
            return new VolumeSnapshotOffer.None(
                Strings.FormatLinuxVolumes_NotLogicalVolume(mount.FileSystem, name ?? $"{mount.Major}:{mount.Minor}"));
        }

        return OnThinPool(Path.Combine(sysRoot, "dev", "block", $"{mount.Major}:{mount.Minor}", "slaves"))
            ? new VolumeSnapshotOffer.Lvm(lvm.VolumeGroup, lvm.LogicalVolume)
            : new VolumeSnapshotOffer.None(
                Strings.FormatLinuxVolumes_NotThin(mount.FileSystem, $"{lvm.VolumeGroup}/{lvm.LogicalVolume}"));
    }

    /// <summary>
    /// Whether a logical volume is thin: kept on its pool's device, whose
    /// uuid LVM ends <c>-tpool</c>, as sysfs names the devices beneath it.
    /// One that is not would need space set aside for a snapshot of it
    /// (ADR-0072 Amendment 17).
    /// </summary>
    /// <param name="slaves">sysfs's folder of the devices beneath the logical volume's.</param>
    private static bool OnThinPool(string slaves)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(slaves).Any(slave =>
                ReadSys(Path.Combine(slave, "dm", "uuid")) is { } uuid
                && uuid.StartsWith("LVM-", StringComparison.Ordinal)
                && uuid.EndsWith("-tpool", StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Holds(string mountPoint, string path) =>
        mountPoint == "/"
        || (path.StartsWith(mountPoint, StringComparison.Ordinal)
            && (path.Length == mountPoint.Length || path[mountPoint.Length] == '/'));

    private static bool IsOctal(char digit) => digit is >= '0' and <= '7';

    private static string? Parent(string path)
    {
        if (path == "/")
        {
            return null;
        }

        var slash = path.LastIndexOf('/');
        return slash <= 0 ? "/" : path[..slash];
    }

    private static string? ReadMountInfo()
    {
        try
        {
            return File.ReadAllText("/proc/self/mountinfo");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadSys(string path)
    {
        try
        {
            return File.ReadAllText(path).TrimEnd('\n');
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (ulong Device, ulong Inode)? Stat(string path) =>
        LinuxInterop.TryStat(path, out var stat) ? (stat.Device, stat.FileId) : null;

    /// <summary>
    /// <paramref name="path"/> with every link in it resolved, or its nearest
    /// existing ancestor's where it does not exist: a path that does not exist
    /// is on its nearest existing ancestor's volume.
    /// </summary>
    internal static unsafe string Resolved(string path)
    {
        var buffer = stackalloc byte[PathMax];
        for (var current = path; current is not null; current = Parent(current))
        {
            if (NativeRealPath(current, buffer) is not null)
            {
                return Marshal.PtrToStringUTF8((nint)buffer)!;
            }
        }

        return path;
    }

    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial byte* NativeRealPath(string path, byte* resolved);

    /// <summary>One line of the mount table, its path fields decoded.</summary>
    /// <param name="Major">The major number of the device the table names for the mount.</param>
    /// <param name="Minor">Its minor number.</param>
    /// <param name="Root">The directory of its filesystem mounted there: <c>/</c>, or a bind mount's folder, or a Btrfs subvolume's path.</param>
    /// <param name="MountPoint">Where it is mounted.</param>
    /// <param name="FileSystem">The filesystem's type.</param>
    /// <param name="Source">What is mounted: a device, a ZFS dataset, a network export.</param>
    internal sealed record Mount(uint Major, uint Minor, string Root, string MountPoint, string FileSystem, string Source);
}

/// <summary>
/// The volume a path is on, on Windows: the volume mounted at the path's
/// volume mount point, which for a folder a volume is mounted at is not its
/// drive letter's (ADR-0072 Amendment 2).
/// </summary>
internal static partial class WindowsVolumes
{
    private const uint DriveRemote = 4;

    /// <summary>The longest path Windows names, in UTF-16 code units.</summary>
    private const int LongestPath = 32_768;

    /// <summary>The volume <paramref name="path"/> is on.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The volume, or <see cref="VolumeDescription.NotIdentified"/>.</returns>
    [SupportedOSPlatform("windows")]
    public static VolumeDescription Describe(string path)
    {
        if (MountPointOf(path) is not { } mountPoint || FileSystemAt(mountPoint) is not { } fileSystem)
        {
            return VolumeDescription.NotIdentified;
        }

        var volume = VolumeNameOf(mountPoint);
        return new VolumeDescription(mountPoint, fileSystem, volume, Offer(fileSystem, GetDriveType(mountPoint), volume, mountPoint));
    }

    /// <summary>The type of the filesystem <paramref name="path"/> is on, in lower case.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The type, or <c>unknown</c>.</returns>
    [SupportedOSPlatform("windows")]
    public static string FileSystemOf(string path) =>
        MountPointOf(path) is { } mountPoint ? FileSystemAt(mountPoint) ?? "unknown" : "unknown";

    /// <summary>The volume snapshot a Windows volume offers.</summary>
    /// <param name="fileSystem">Its filesystem's type, in lower case.</param>
    /// <param name="driveType">What <c>GetDriveTypeW</c> says of its mount point.</param>
    /// <param name="volumeGuidPath">Its volume GUID path, or null where it has none.</param>
    /// <param name="mountPoint">Its mount point.</param>
    /// <returns>A shadow copy for NTFS or ReFS on a volume that is not remote; otherwise none, and why.</returns>
    internal static VolumeSnapshotOffer Offer(string fileSystem, uint driveType, string? volumeGuidPath, string mountPoint)
    {
        if (driveType == DriveRemote)
        {
            return new VolumeSnapshotOffer.None(Strings.FormatWindowsVolumes_NetworkDrive(mountPoint));
        }

        if (fileSystem is not ("ntfs" or "refs"))
        {
            return new VolumeSnapshotOffer.None(VolumeOffers.NoMechanism(fileSystem));
        }

        return volumeGuidPath is null ? VolumeDescription.NotIdentified.Offer : new VolumeSnapshotOffer.Vss(volumeGuidPath);
    }

    private static string? MountPointOf(string path)
    {
        var buffer = new char[LongestPath];
        return GetVolumePathName(path, buffer, (uint)buffer.Length) ? Terminated(buffer) : null;
    }

    private static string? FileSystemAt(string mountPoint)
    {
        var buffer = new char[261];
        return GetVolumeInformation(mountPoint, 0, 0, 0, 0, 0, buffer, (uint)buffer.Length)
            ? Terminated(buffer).ToLowerInvariant()
            : null;
    }

    private static string? VolumeNameOf(string mountPoint)
    {
        var buffer = new char[64];
        return GetVolumeNameForVolumeMountPoint(mountPoint, buffer, (uint)buffer.Length) ? Terminated(buffer) : null;
    }

    private static string Terminated(char[] buffer)
    {
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathName(string fileName, [Out] char[] volumePathName, uint bufferLength);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string mountPoint, [Out] char[] volumeName, uint bufferLength);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(
        string rootPathName,
        nint volumeNameBuffer,
        uint volumeNameSize,
        nint volumeSerialNumber,
        nint maximumComponentLength,
        nint fileSystemFlags,
        [Out] char[] fileSystemNameBuffer,
        uint fileSystemNameSize);

    [LibraryImport("kernel32", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveType(string rootPathName);
}

/// <summary>
/// The volume a path is on, on macOS, from <c>statfs</c> (ADR-0072 Amendment 2).
/// </summary>
/// <remarks>
/// <c>struct statfs</c> with 64-bit inodes, the only layout on arm64 and the
/// <c>$INODE64</c> one on x64: <c>f_fstypename</c> at byte 72, sixteen bytes;
/// <c>f_mntonname</c> at 88 and <c>f_mntfromname</c> at 1112, a
/// <c>MAXPATHLEN</c> of 1024 bytes each; 2168 bytes in all. The other entry
/// point on x64 fills the older layout, whose names are 90 bytes.
/// </remarks>
internal static partial class MacVolumes
{
    private const int StatfsSize = 2168;
    private const int TypeNameOffset = 72;
    private const int TypeNameLength = 16;
    private const int MountedOnOffset = 88;
    private const int MountedFromOffset = 1112;
    private const int PathLength = 1024;

    /// <summary>The most links <see cref="Resolved"/> follows, macOS's <c>MAXSYMLINKS</c>.</summary>
    internal const int MaxLinks = 32;

    /// <summary>The volume <paramref name="path"/> is on.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The volume, or <see cref="VolumeDescription.NotIdentified"/>.</returns>
    public static VolumeDescription Describe(string path) =>
        Statfs(path) is { } volume
            ? new VolumeDescription(volume.MountedOn, volume.FileSystem, volume.MountedFrom, Offer(volume.FileSystem, volume.MountedFrom))
            : VolumeDescription.NotIdentified;

    /// <summary>
    /// <paramref name="path"/>, which exists, with every link in it resolved
    /// as <c>realpath</c> resolves them (ADR-0072 Amendment 14). A volume
    /// snapshot of the Data volume holds <c>/tmp</c>'s files beneath
    /// <c>private/tmp</c>, since <c>/tmp</c>, <c>/var</c> and <c>/etc</c> are
    /// links on the system volume, which no snapshot of the Data volume holds.
    /// </summary>
    /// <param name="path">A full path that exists.</param>
    /// <returns>The resolved path; the path as given where its links do not end within <see cref="MaxLinks"/>.</returns>
    internal static string Resolved(string path)
    {
        var pending = new Stack<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var resolved = "/";
        var links = 0;
        while (pending.TryPop(out var part))
        {
            if (part is ".")
            {
                continue;
            }

            if (part is "..")
            {
                resolved = Path.GetDirectoryName(resolved) ?? "/";
                continue;
            }

            var next = Path.Join(resolved, part);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                resolved = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                return path;
            }

            foreach (var piece in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                pending.Push(piece);
            }

            if (target.StartsWith('/'))
            {
                resolved = "/";
            }
        }

        return resolved;
    }

    /// <summary>The type of the filesystem <paramref name="path"/> is on.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>The type, or <c>unknown</c>.</returns>
    public static string FileSystemOf(string path) => Statfs(path)?.FileSystem ?? "unknown";

    /// <summary>The volume snapshot a macOS volume offers.</summary>
    /// <param name="fileSystem">Its filesystem's type, as <c>f_fstypename</c> names it.</param>
    /// <param name="device">What is mounted, as <c>f_mntfromname</c> names it.</param>
    /// <returns>An APFS volume snapshot for APFS; otherwise none, and why.</returns>
    internal static VolumeSnapshotOffer Offer(string fileSystem, string device) =>
        fileSystem == "apfs"
            ? new VolumeSnapshotOffer.Apfs(device)
            : new VolumeSnapshotOffer.None(VolumeOffers.WhyNone(fileSystem) ?? VolumeOffers.NoMechanism(fileSystem));

    /// <summary>
    /// What <c>statfs</c> says of the volume <paramref name="path"/> is on, or
    /// of its nearest ancestor it answers for: a path that does not exist is
    /// on its nearest existing ancestor's volume.
    /// </summary>
    private static (string FileSystem, string MountedOn, string MountedFrom)? Statfs(string path)
    {
        var buffer = new byte[StatfsSize];
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            var status = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? NativeStatfsArm64(current, buffer)
                : NativeStatfsX64(current, buffer);
            if (status == 0)
            {
                return (
                    Text(buffer.AsSpan(TypeNameOffset, TypeNameLength)),
                    Text(buffer.AsSpan(MountedOnOffset, PathLength)),
                    Text(buffer.AsSpan(MountedFromOffset, PathLength)));
            }
        }

        return null;
    }

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }

    [LibraryImport("libSystem", EntryPoint = "statfs$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int NativeStatfsX64(string path, byte[] buffer);

    [LibraryImport("libSystem", EntryPoint = "statfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int NativeStatfsArm64(string path, byte[] buffer);
}
