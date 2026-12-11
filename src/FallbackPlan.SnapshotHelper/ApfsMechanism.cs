using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// APFS's volume snapshot, behind the helper (ADR-0072 Amendment 14): a local
/// snapshot macOS's own <c>tmutil</c> takes, mounted read-only beneath the
/// helper's folder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why <c>tmutil</c>.</b> The kernel's own call, <c>fs_snapshot_create</c>,
/// is refused to a process Apple's entitlement does not name, root or not;
/// <c>tmutil</c> carries it. Its local snapshot is named by the second it was
/// taken, <c>com.apple.TimeMachine.&lt;date&gt;.local</c>, and the system may
/// remove it when it needs the space.
/// </para>
/// <para>
/// <b>What it records.</b> The keeper's name beside the date, the volume's
/// device and its mount point, in a folder only this account may enter, made
/// once the volume lists the snapshot and before it is mounted. A release and
/// a reap go by the record, so a snapshot is deleted only by a date this
/// helper took; a snapshot macOS took for its own backups is never named.
/// </para>
/// <para>
/// <b>Where it is shown.</b> At <c>snapshots/&lt;name&gt;</c> beneath the
/// helper's folder, by a read-only mount the Finder does not offer. Every
/// account may pass the folders above it;
/// beneath its root the snapshot keeps every mode, owner and access list. So
/// it takes one only of a volume whose mount point every account may reach
/// live, as Btrfs's does of a subvolume (<see cref="LiveReach"/>).
/// </para>
/// <para>
/// The programs are run by their full paths, no shell between, so nothing in
/// the environment chooses them.
/// </para>
/// </remarks>
/// <param name="folder">The helper's folder, beneath which it records and mounts.</param>
/// <param name="commands">What runs the programs.</param>
[UnsupportedOSPlatform("windows")]
internal sealed partial class ApfsMechanism(string folder, IHelperCommands commands) : IVolumeSnapshotMechanism
{
    /// <summary>macOS's program that takes, lists and deletes local snapshots.</summary>
    internal const string Tmutil = "/usr/bin/tmutil";

    /// <summary>macOS's program that mounts an APFS volume, or a snapshot of one.</summary>
    internal const string MountApfs = "/sbin/mount_apfs";

    /// <summary>The program that unmounts.</summary>
    internal const string Umount = "/sbin/umount";

    /// <summary>
    /// A read-only mount the Finder does not offer, asked to honour no device
    /// or set-user bit. macOS lists the first two on a snapshot's mount and
    /// neither of the others, though asked (ADR-0072 Amendment 14).
    /// </summary>
    internal const string MountOptions = "rdonly,nobrowse,nosuid,nodev";

    private const UnixFileMode Alone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryonePasses =
        Alone | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>Any permission for the group or everyone else.</summary>
    private const uint GroupOrOthersAny = 0x3F;

    /// <summary>Write permission for the group or everyone else.</summary>
    private const uint GroupOrOthersWrite = 0x12;

    /// <summary>
    /// Whether a folder is a mount point: by default, whether it is on
    /// another device than the folder holding it.
    /// </summary>
    internal Func<string, bool> Mounted { get; init; } = IsMountPoint;

    /// <summary>
    /// Why not every account may reach a mount point live, or null where every
    /// one may: by default, Amendment 4's rule.
    /// </summary>
    internal Func<string, string?> Reach { get; init; } = LiveReach.WhyNot;

    /// <summary>Waits, before a take asks again.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    /// <inheritdoc />
    public string Kind => "apfs";

    private string Shown => Path.Combine(folder, "snapshots");

    private string Records => Path.Combine(folder, "apfs");

    /// <inheritdoc />
    public bool Takes(VolumeSnapshotOffer offer) => offer is VolumeSnapshotOffer.Apfs;

    /// <inheritdoc />
    public async ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        Single(name);
        var device = ((VolumeSnapshotOffer.Apfs)volume.Offer).Device;
        var mountPoint = volume.MountPoint ?? throw new IOException(Strings.FormatApfsMechanism_NoMountPoint(device));
        if (Reach(mountPoint) is { } unreachable)
        {
            throw new IOException(unreachable);
        }

        // tmutil names a snapshot by the second it took it. Asked again
        // within a second, it can answer a date another name holds, which is
        // never this name's to delete.
        var date = await LocalSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (HeldDates().Contains(date))
        {
            await Wait(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            date = await LocalSnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (HeldDates().Contains(date))
            {
                throw new IOException(Strings.FormatApfsMechanism_DateHeld(date));
            }
        }

        var snapshot = await FindAsync(mountPoint, date, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            await DeleteAsync(date, CancellationToken.None).ConfigureAwait(false);
            throw new IOException(Strings.FormatApfsMechanism_NotOfTheVolume(mountPoint, date));
        }

        Owned(Records, Alone);
        File.WriteAllLines(RecordOf(name), [date, device, mountPoint]);
        var shown = Path.Combine(Shown, name);
        try
        {
            Owned(Shown, EveryonePasses);
            Directory.CreateDirectory(shown);
            var mounted = await commands.RunAsync(
                MountApfs, ["-o", MountOptions, "-s", snapshot, device, shown], cancellationToken).ConfigureAwait(false);
            if (!mounted.Succeeded)
            {
                throw new IOException(Strings.FormatApfsMechanism_Mounting(snapshot, device, mounted.Said));
            }
        }
        catch
        {
            // What was taken goes with the take that failed; the release's own
            // failure is not the one to report.
            try
            {
                await ReleaseAsync(name, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException)
            {
            }

            throw;
        }

        return new TakenVolumeSnapshot(shown, mountPoint);
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        Single(name);
        var shown = Path.Combine(Shown, name);
        if (Directory.Exists(shown))
        {
            if (Mounted(shown))
            {
                var unmounted = await commands.RunAsync(Umount, [shown], cancellationToken).ConfigureAwait(false);
                if (!unmounted.Succeeded)
                {
                    throw new IOException(Strings.FormatApfsMechanism_Unmounting(shown, unmounted.Said));
                }
            }

            Directory.Delete(shown);
        }

        var record = RecordOf(name);
        if (Read(record) is { } held)
        {
            if (await FindAsync(held.MountPoint, held.Date, cancellationToken).ConfigureAwait(false) is not null)
            {
                await DeleteAsync(held.Date, cancellationToken).ConfigureAwait(false);
            }

            File.Delete(record);
        }
        else if (File.Exists(record))
        {
            File.Delete(record);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>(
            Directory.Exists(Records)
                ? [.. Directory.EnumerateFiles(Records).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)]
                : []);

    /// <summary>The date of the local snapshot <c>tmutil</c> takes, as it names it.</summary>
    private async Task<string> LocalSnapshotAsync(CancellationToken cancellationToken)
    {
        var taken = await commands.RunAsync(Tmutil, ["localsnapshot"], cancellationToken).ConfigureAwait(false);
        return taken.Succeeded && DatePattern().Match(taken.Output) is { Success: true } match
            ? match.Groups[1].Value
            : throw new IOException(Strings.FormatApfsMechanism_Taking(taken.Said));
    }

    /// <summary>The local snapshot of a date the volume at a mount point lists, or null where it lists none.</summary>
    private async Task<string?> FindAsync(string mountPoint, string date, CancellationToken cancellationToken)
    {
        var listed = await commands.RunAsync(Tmutil, ["listlocalsnapshots", mountPoint], cancellationToken).ConfigureAwait(false);
        if (!listed.Succeeded)
        {
            throw new IOException(Strings.FormatApfsMechanism_Listing(mountPoint, listed.Said));
        }

        var wanted = $"com.apple.TimeMachine.{date}.local";
        return listed.Output
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(line => string.Equals(line, wanted, StringComparison.Ordinal))
            ? wanted
            : null;
    }

    private async Task DeleteAsync(string date, CancellationToken cancellationToken)
    {
        var deleted = await commands.RunAsync(Tmutil, ["deletelocalsnapshots", date], cancellationToken).ConfigureAwait(false);
        if (!deleted.Succeeded)
        {
            throw new IOException(Strings.FormatApfsMechanism_Deleting(date, deleted.Said));
        }
    }

    private HashSet<string> HeldDates() =>
        Directory.Exists(Records)
            ? [.. Directory.EnumerateFiles(Records).Select(Read).OfType<Held>().Select(held => held.Date)]
            : [];

    private string RecordOf(string name) => Path.Combine(Records, name);

    /// <summary>What a record holds, or null where it is missing or not one this mechanism wrote.</summary>
    private static Held? Read(string record)
    {
        try
        {
            return File.ReadAllLines(record) is [var date, var device, var mountPoint] && DatePattern().IsMatch(date)
                ? new Held(date, device, mountPoint)
                : null;
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Single(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/', StringComparison.Ordinal) || name.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException(Strings.FormatApfsMechanism_NotAName(name), nameof(name));
        }
    }

    /// <summary>
    /// Makes a folder of the helper's own with <paramref name="mode"/> where it
    /// is missing, and refuses one that is a link, is another account's, or
    /// lets another account do more than the mode it is made with. Root mounts
    /// beneath these, so one another account could change is refused, never
    /// repaired.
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

        var others = mode == Alone ? GroupOrOthersAny : GroupOrOthersWrite;
        if (info.LinkTarget is not null
            || !LocalFileSystemSource.TryStat(path, out var stat)
            || !stat.IsDirectory
            || stat.Uid != FileOwnership.EffectiveUserId
            || (stat.PermissionBits & others) != 0)
        {
            throw new IOException(Strings.FormatApfsMechanism_NotItsOwn(path));
        }
    }

    private static bool IsMountPoint(string path)
    {
        var source = new LocalFileSystemSource();
        return source.DeviceOf(path) is { } device
            && Path.GetDirectoryName(path) is { } parent
            && source.DeviceOf(parent) is { } above
            && device != above;
    }

    [GeneratedRegex(@"\b(\d{4}-\d{2}-\d{2}-\d{6})\b", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    /// <summary>A local snapshot this helper holds: its date, and the volume it is of.</summary>
    private sealed record Held(string Date, string Device, string MountPoint);
}
