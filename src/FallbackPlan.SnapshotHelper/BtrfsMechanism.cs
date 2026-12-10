using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// Btrfs's volume snapshot, behind the helper (ADR-0072 Amendment 4): a
/// read-only snapshot of the subvolume the probe's offer names, kept in a
/// folder of the file system's top level and shown, read-only, beneath the
/// helper's own folder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Where it is kept.</b> In <see cref="Container"/>, a folder of the top
/// level that only root may enter, which the helper reaches through a mount
/// of the top level it makes for the moment it takes, releases or lists, in
/// a folder of its own only root may enter. The top level is mounted nowhere
/// else in the usual layouts, so the volume snapshot is in no tree a backup
/// walks and no folder a person sees, and it is never inside the subvolume it
/// copies. The top level itself is refused, since it would hold its own
/// volume snapshots.
/// </para>
/// <para>
/// <b>Where it is shown.</b> At <c>snapshots/&lt;name&gt;</c> beneath the
/// helper's folder, by a read-only mount that runs nothing, takes no device
/// and honours no set-user bit. Every account may pass the folders above it,
/// so the helper takes a volume snapshot only of a subvolume whose root every
/// account may reach live (<see cref="LiveReach"/>); beneath the root the
/// volume snapshot keeps every mode, owner and access list.
/// </para>
/// <para>
/// The calls are the kernel's own ioctls, so no Btrfs tool need be installed:
/// <c>BTRFS_IOC_SNAP_CREATE_V2</c> with <c>BTRFS_SUBVOL_RDONLY</c> to take,
/// <c>BTRFS_IOC_SNAP_DESTROY</c> by name to delete, and
/// <c>BTRFS_IOC_INO_LOOKUP</c> to name a subvolume. Their numbers are those of
/// the asm-generic ioctl encoding, which x86-64 and AArch64 share.
/// </para>
/// </remarks>
/// <param name="folder">The helper's folder, beneath which it mounts and shows.</param>
[SupportedOSPlatform("linux")]
internal sealed partial class BtrfsMechanism(string folder) : IVolumeSnapshotMechanism
{
    /// <summary>The folder at a file system's top level the helper keeps its volume snapshots in.</summary>
    internal const string Container = ".fallbackplan-snapshots";

    /// <summary>The subvolume id of a Btrfs file system's top level.</summary>
    private const ulong TopLevelId = 5;

    /// <summary>The inode number of every subvolume's root directory.</summary>
    private const ulong SubvolumeRootInode = 256;

    private const UnixFileMode RootAlone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryonePasses =
        RootAlone | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>Any permission for the group or everyone else.</summary>
    private const uint GroupOrOthersAny = 0x3F;

    /// <summary>Write permission for the group or everyone else.</summary>
    private const uint GroupOrOthersWrite = 0x12;

    private static readonly System.Buffers.SearchValues<char> Octal = System.Buffers.SearchValues.Create("01234567");

    /// <summary>The device each volume snapshot it took or found is on, by name.</summary>
    private readonly Dictionary<string, string> _devices = new(StringComparer.Ordinal);

    /// <summary>Where the volume snapshots it holds are shown, each at its name.</summary>
    private string Shown => Path.Combine(folder, "snapshots");

    /// <summary>Where it mounts a file system's top level for a moment.</summary>
    private string TopLevels => Path.Combine(folder, "volumes");

    /// <inheritdoc />
    public string Kind => "btrfs";

    /// <inheritdoc />
    public bool Takes(VolumeSnapshotOffer offer) => offer is VolumeSnapshotOffer.Btrfs;

    /// <inheritdoc />
    public ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        var subvolume = ((VolumeSnapshotOffer.Btrfs)volume.Offer).SubvolumeRoot;
        var device = volume.Source ?? throw new IOException(Strings.FormatBtrfsMechanism_NoDevice(subvolume));
        Single(name);

        using var source = Descriptor.Open(subvolume) ?? throw Failed(Strings.FormatBtrfsMechanism_Opening(subvolume));

        // Opened by the path the probe found, so it is that subvolume's root
        // only if nothing was put in its place since: the descriptor is what
        // the volume snapshot copies, and what is judged below is the path.
        if (!string.Equals(new FileInfo($"/proc/self/fd/{source.Number}").LinkTarget, subvolume, StringComparison.Ordinal)
            || source.Inode() != SubvolumeRootInode)
        {
            throw new IOException(Strings.FormatBtrfsMechanism_NotTheSubvolume(subvolume));
        }

        var id = source.SubvolumeId() ?? throw Failed(Strings.FormatBtrfsMechanism_Naming(subvolume));
        if (id == TopLevelId)
        {
            throw new IOException(Strings.FormatBtrfsMechanism_TopLevel(subvolume));
        }

        if (LiveReach.WhyNot(subvolume) is { } unreachable)
        {
            throw new IOException(unreachable);
        }

        using (var top = TopLevel.Mount(TopLevels, device))
        {
            using var kept = top.Kept(create: true)!;
            if (!kept.Snapshot(source, name))
            {
                throw Failed(Strings.FormatBtrfsMechanism_Taking(name));
            }

            try
            {
                Show(Path.Combine(top.Path, Container, name), name);
            }
            catch
            {
                kept.Delete(name);
                throw;
            }
        }

        _devices[name] = device;
        return ValueTask.FromResult(new TakenVolumeSnapshot(Path.Combine(Shown, name), subvolume));
    }

    /// <inheritdoc />
    public ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        Single(name);
        Hide(name);

        if (!_devices.TryGetValue(name, out var device))
        {
            _ = Listed();
            if (!_devices.TryGetValue(name, out device))
            {
                // Held on no file system mounted here: there is nothing left to delete.
                return ValueTask.CompletedTask;
            }
        }

        using (var top = TopLevel.Mount(TopLevels, device))
        using (var kept = top.Kept(create: false))
        {
            if (kept is not null && !kept.Delete(name))
            {
                throw Failed(Strings.FormatBtrfsMechanism_Deleting(name));
            }
        }

        _devices.Remove(name);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Those kept at the top level of every Btrfs file system mounted here,
    /// and those shown but kept nowhere, which a helper that stopped left
    /// mounted. A file system whose top level cannot be reached is passed
    /// over, and what it keeps waits for the next sweep.
    /// </remarks>
    public ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>(Listed());

    /// <summary>A device each Btrfs file system a mount table's text names is mounted from, each file system once.</summary>
    /// <param name="mountInfo">The table, as <c>/proc/self/mountinfo</c> gives it.</param>
    /// <returns>The devices, in the table's order.</returns>
    internal static IReadOnlyList<string> BtrfsDevices(string mountInfo)
    {
        Dictionary<string, string> devices = new(StringComparer.Ordinal);
        foreach (var line in mountInfo.Split('\n'))
        {
            // Six fields, any number of optional ones, a lone dash, then the
            // type and the source; the third is the file system's own device,
            // the same for every mount of it.
            var fields = line.Split(' ');
            var separator = fields.Length > 6 ? Array.IndexOf(fields, "-", 6) : -1;
            if (separator > 0 && separator + 2 < fields.Length && fields[separator + 1] == "btrfs")
            {
                devices.TryAdd(fields[2], Unescape(fields[separator + 2]));
            }
        }

        return [.. devices.Values];
    }

    /// <summary>Throws unless a name is one path component: a name the helper gave, or found in its own folder.</summary>
    private static void Single(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/', StringComparison.Ordinal) || name.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException(Strings.FormatBtrfsMechanism_NotAName(name), nameof(name));
        }
    }

    private static IOException Failed(string doing) =>
        new(Strings.FormatBtrfsMechanism_Failed(doing, Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())));

    /// <summary>
    /// Makes a folder of the helper's own with <paramref name="mode"/> where it
    /// is missing, and refuses one that is a link or is not root's, or that
    /// lets another account do more than the mode it is made with: enter it,
    /// where that is root's alone, or write it, where every account passes.
    /// Root mounts beneath these, so one another account could change is
    /// refused, never repaired.
    /// </summary>
    private static void Owned(string path, UnixFileMode mode)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists && info.LinkTarget is null)
        {
            info.Create();
            File.SetUnixFileMode(path, mode);
            info.Refresh();
        }

        var others = mode == RootAlone ? GroupOrOthersAny : GroupOrOthersWrite;
        if (info.LinkTarget is not null
            || !LocalFileSystemSource.TryStat(path, out var stat)
            || !stat.IsDirectory
            || stat.Uid != 0
            || (stat.PermissionBits & others) != 0)
        {
            throw new IOException(mode == RootAlone
                ? Strings.FormatBtrfsMechanism_OthersEnter(path)
                : Strings.FormatBtrfsMechanism_OthersWrite(path));
        }
    }

    /// <summary>A mount table field as the kernel spells it, its octal escapes decoded.</summary>
    private static string Unescape(string field)
    {
        var decoded = new StringBuilder(field.Length);
        for (var index = 0; index < field.Length; index++)
        {
            if (field[index] == '\\' && index + 3 < field.Length && field.AsSpan(index + 1, 3).IndexOfAnyExcept(Octal) < 0)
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

    private List<string> Listed()
    {
        List<string> names = [];
        string mountInfo;
        try
        {
            mountInfo = File.ReadAllText("/proc/self/mountinfo");
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            mountInfo = string.Empty;
        }

        foreach (var device in BtrfsDevices(mountInfo))
        {
            try
            {
                using var top = TopLevel.Mount(TopLevels, device);
                var kept = Path.Combine(top.Path, Container);
                if (!Directory.Exists(kept))
                {
                    continue;
                }

                foreach (var name in Directory.EnumerateDirectories(kept).Select(Path.GetFileName).OfType<string>())
                {
                    _devices[name] = device;
                    names.Add(name);
                }
            }
            catch (Exception unreachable) when (unreachable is IOException or UnauthorizedAccessException)
            {
                // Passed over: what it keeps waits for the next sweep.
            }
        }

        if (Directory.Exists(Shown))
        {
            names.AddRange(Directory.EnumerateDirectories(Shown)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !names.Contains(name, StringComparer.Ordinal)));
        }

        return names;
    }

    /// <summary>Shows a volume snapshot at its name beneath the helper's folder: read-only, running nothing, taking no device and honouring no set-user bit.</summary>
    private void Show(string kept, string name)
    {
        Owned(folder, EveryonePasses);
        Owned(Shown, EveryonePasses);
        var at = Path.Combine(Shown, name);
        Directory.CreateDirectory(at, RootAlone);
        if (Native.Mount(kept, at, null, Native.Bind, null) != 0)
        {
            var failure = Failed(Strings.FormatBtrfsMechanism_Showing(name, at));
            Directory.Delete(at);
            throw failure;
        }

        if (Native.Mount(null, at, null, Native.Remount | Native.Bind | Native.ReadOnly | Native.Confined, null) != 0)
        {
            var failure = Failed(Strings.FormatBtrfsMechanism_Showing(name, at));
            Hide(name);
            throw failure;
        }
    }

    /// <summary>Stops showing a volume snapshot: unmounted, at once where nothing reads it and as soon as nothing does where something does, and its folder removed.</summary>
    private void Hide(string name)
    {
        var at = Path.Combine(Shown, name);
        if (!Directory.Exists(at))
        {
            return;
        }

        if (Native.Unmount(at, 0) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == Native.Busy ? Native.Unmount(at, Native.Detach) != 0 : error != Native.NotMounted)
            {
                throw Failed(Strings.FormatBtrfsMechanism_Hiding(at));
            }
        }

        Directory.Delete(at);
    }

    /// <summary>A file system's top level, mounted for a moment in a folder only root may enter, and unmounted as it is disposed.</summary>
    private sealed class TopLevel : IDisposable
    {
        private TopLevel(string path) => Path = path;

        public string Path { get; }

        public static TopLevel Mount(string under, string device)
        {
            Owned(System.IO.Path.GetDirectoryName(under)!, EveryonePasses);
            Owned(under, RootAlone);
            var path = System.IO.Path.Combine(under, RandomNumberGenerator.GetHexString(16, lowercase: true));
            Directory.CreateDirectory(path, RootAlone);
            if (Native.Mount(device, path, "btrfs", Native.Confined, "subvolid=5") != 0)
            {
                var failure = Failed(Strings.FormatBtrfsMechanism_MountingTopLevel(device));
                Directory.Delete(path);
                throw failure;
            }

            return new TopLevel(path);
        }

        /// <summary>The folder the helper keeps its volume snapshots in, made where missing and <paramref name="create"/> says to; null where it is missing and not made.</summary>
        public Descriptor? Kept(bool create)
        {
            var kept = System.IO.Path.Combine(Path, Container);
            if (!create && !Directory.Exists(kept))
            {
                return null;
            }

            Owned(kept, RootAlone);
            return Descriptor.Open(kept) ?? throw Failed(Strings.FormatBtrfsMechanism_Opening(kept));
        }

        public void Dispose()
        {
            if (Native.Unmount(Path, 0) != 0 && Native.Unmount(Path, Native.Detach) != 0)
            {
                return;
            }

            Directory.Delete(Path);
        }
    }

    /// <summary>An open directory, by its descriptor.</summary>
    private sealed class Descriptor : IDisposable
    {
        private Descriptor(int number) => Number = number;

        public int Number { get; }

        public static Descriptor? Open(string path)
        {
            var number = Native.Open(path, Native.DirectoryNoFollow);
            return number < 0 ? null : new Descriptor(number);
        }

        /// <summary>Its inode number, or null where it cannot be stated.</summary>
        public unsafe ulong? Inode()
        {
            var statx = stackalloc byte[Native.StatxBytes];
            byte empty = 0;
            return Native.Statx(Number, &empty, Native.EmptyPath, Native.StatxInode, statx) == 0
                ? BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(statx + Native.StatxInodeOffset, sizeof(ulong)))
                : null;
        }

        /// <summary>The id of the subvolume it is in, or null where the kernel will not say.</summary>
        public unsafe ulong? SubvolumeId()
        {
            // BTRFS_IOC_INO_LOOKUP: given no tree, it answers the descriptor's own.
            var arguments = stackalloc byte[Native.ArgumentBytes];
            new Span<byte>(arguments, Native.ArgumentBytes).Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(new Span<byte>(arguments + 8, sizeof(ulong)), SubvolumeRootInode);
            return Native.Ioctl(Number, Native.InoLookup, arguments) == 0
                ? BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(arguments, sizeof(ulong)))
                : null;
        }

        /// <summary>Takes a read-only snapshot of the subvolume <paramref name="source"/> is the root of, in this folder, by name.</summary>
        public unsafe bool Snapshot(Descriptor source, string name)
        {
            // struct btrfs_ioctl_vol_args_v2: the source's descriptor, a
            // transaction id, the flags, four unused words, then the name.
            var arguments = stackalloc byte[Native.ArgumentBytes];
            var span = new Span<byte>(arguments, Native.ArgumentBytes);
            span.Clear();
            BinaryPrimitives.WriteInt64LittleEndian(span, source.Number);
            BinaryPrimitives.WriteUInt64LittleEndian(span[16..], Native.ReadOnlySubvolume);
            Encoding.UTF8.GetBytes(name, span[56..^1]);
            return Native.Ioctl(Number, Native.SnapshotCreate, arguments) == 0;
        }

        /// <summary>Deletes the subvolume of this name in this folder; one already gone counts as deleted.</summary>
        public unsafe bool Delete(string name)
        {
            // struct btrfs_ioctl_vol_args: a descriptor, unused here, then the name.
            var arguments = stackalloc byte[Native.ArgumentBytes];
            var span = new Span<byte>(arguments, Native.ArgumentBytes);
            span.Clear();
            Encoding.UTF8.GetBytes(name, span[8..^1]);
            return Native.Ioctl(Number, Native.SnapshotDestroy, arguments) == 0 || Marshal.GetLastPInvokeError() == Native.NoEntry;
        }

        public void Dispose() => _ = Native.Close(Number);
    }

    private static partial class Native
    {
        /// <summary>The size of every Btrfs argument structure used here.</summary>
        public const int ArgumentBytes = 4096;

        /// <summary>_IOW(0x94, 23, struct btrfs_ioctl_vol_args_v2): BTRFS_IOC_SNAP_CREATE_V2.</summary>
        public const nuint SnapshotCreate = 0x5000_9417;

        /// <summary>_IOW(0x94, 15, struct btrfs_ioctl_vol_args): BTRFS_IOC_SNAP_DESTROY.</summary>
        public const nuint SnapshotDestroy = 0x5000_940F;

        /// <summary>_IOWR(0x94, 18, struct btrfs_ioctl_ino_lookup_args): BTRFS_IOC_INO_LOOKUP.</summary>
        public const nuint InoLookup = 0xD000_9412;

        /// <summary>BTRFS_SUBVOL_RDONLY.</summary>
        public const ulong ReadOnlySubvolume = 1 << 1;

        public const int DirectoryNoFollow = 0x10000 | 0x20000 | 0x80000;

        public const int EmptyPath = 0x1000;

        public const uint StatxInode = 0x100;

        public const int StatxBytes = 256;

        public const int StatxInodeOffset = 32;

        public const nuint ReadOnly = 1;

        /// <summary>MS_NOSUID, MS_NODEV and MS_NOEXEC.</summary>
        public const nuint Confined = 2 | 4 | 8;

        public const nuint Remount = 32;

        public const nuint Bind = 4096;

        public const int Detach = 2;

        public const int NoEntry = 2;

        public const int Busy = 16;

        public const int NotMounted = 22;

        [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int Open(string path, int flags);

        [LibraryImport("libc", EntryPoint = "close")]
        public static partial int Close(int descriptor);

        [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
        public static unsafe partial int Ioctl(int descriptor, nuint request, byte* arguments);

        [LibraryImport("libc", EntryPoint = "statx", SetLastError = true)]
        public static unsafe partial int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "mount", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int Mount(string? source, string target, string? type, nuint flags, string? data);

        [LibraryImport("libc", EntryPoint = "umount2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int Unmount(string target, int flags);
    }
}
