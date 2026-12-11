using System.Globalization;
using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// LVM's thin snapshot, behind the helper (ADR-0072 Amendment 17): a snapshot
/// of the thin logical volume the probe's offer names, taken by LVM's own
/// <c>lvm</c>, read-only, tagged as the helper's, and mounted read-only beneath
/// the helper's folder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which it takes.</b> Only a snapshot of a thin logical volume, which
/// shares its pool and needs no space set aside; the probe offers no other.
/// And only where LVM says the pool is less than <see cref="PoolShareRefused"/>
/// percent full of data and of metadata, the share at which LVM's own
/// monitoring first warns: a snapshot holds the blocks the volume rewrites
/// while it is held, and a pool that fills fails the volume's own writes.
/// </para>
/// <para>
/// <b>Where it is kept.</b> In the volume's own pool and volume group, under
/// the keeper's name, in no tree a backup walks.
/// </para>
/// <para>
/// <b>Which are the helper's.</b> Each carries the tag <see cref="Tag"/>, set
/// as it is made. A release and a reap remove only a logical volume carrying
/// it, so one a person made under a name of the helper's prefix is never
/// removed.
/// </para>
/// <para>
/// <b>Where it is shown.</b> At <c>lvm/&lt;name&gt;</c> beneath the helper's
/// folder, by a read-only mount that runs nothing, takes no device and honours
/// no set-user bit, in a folder of LVM's own. Every account may pass the
/// folders above it; beneath the volume's root the snapshot keeps every mode,
/// owner and access list. So it takes one only of a volume whose mount point
/// every account may reach live, as Btrfs's does of a subvolume
/// (<see cref="LiveReach"/>). XFS refuses a second mount of a file system with
/// one's uuid, which the snapshot carries, so XFS's is mounted without the
/// check. Its log is not replayed either: the freeze the snapshot is taken
/// under leaves the log covered but not marked clean, and XFS refuses to
/// replay a log on a read-only device; the freeze has already written in place
/// everything the log holds, so what is shown is whole.
/// </para>
/// <para>
/// The programs are named by their names and found where the system keeps
/// them (Amendment 18), and run by the paths they were found at, no shell between, so
/// nothing in the environment chooses them. A machine without LVM's tools, or whose
/// kernel has no device mapper, holds none of its snapshots, and lists none.
/// </para>
/// </remarks>
/// <param name="folder">The helper's folder, beneath which it shows.</param>
/// <param name="commands">What runs the programs.</param>
[UnsupportedOSPlatform("windows")]
internal sealed class LvmMechanism(string folder, IHelperCommands commands) : IVolumeSnapshotMechanism
{
    /// <summary>LVM's program, whose first argument names the command it runs, found where the system keeps it (Amendment 18).</summary>
    internal const string Lvm = "lvm";

    /// <summary>The program that mounts.</summary>
    internal const string Mount = ZfsMechanism.Mount;

    /// <summary>The program that unmounts.</summary>
    internal const string Umount = ZfsMechanism.Umount;

    /// <summary>The tag that marks a logical volume as the helper's snapshot.</summary>
    internal const string Tag = "fallbackplan-helper";

    /// <summary>The share, in percent, of a pool's data or metadata at which no snapshot of a volume in it is taken.</summary>
    internal const double PoolShareRefused = 80;

    /// <summary>A read-only mount that runs nothing, takes no device and honours no set-user bit.</summary>
    internal const string MountOptions = ZfsMechanism.MountOptions;

    private const UnixFileMode Alone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryonePasses =
        Alone | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>Write permission for the group or everyone else.</summary>
    private const uint GroupOrOthersWrite = 0x12;

    /// <summary>What LVM's reports put between one field and the next.</summary>
    private const string Separator = "|";

    private static readonly System.Buffers.SearchValues<char> NameCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+_.-");

    /// <summary>The volume group each snapshot it took or found is in, by name.</summary>
    private readonly Dictionary<string, string> _groups = new(StringComparer.Ordinal);

    /// <summary>The names LVM listed with the tag the last time it was asked, in its order.</summary>
    private readonly List<string> _listed = [];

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

    /// <inheritdoc />
    public string Kind => "lvm";

    private string Shown => Path.Combine(folder, "lvm");

    /// <inheritdoc />
    public bool Takes(VolumeSnapshotOffer offer) => offer is VolumeSnapshotOffer.Lvm;

    /// <inheritdoc />
    public async ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        Single(name);
        var offer = (VolumeSnapshotOffer.Lvm)volume.Offer;
        var origin = $"{offer.VolumeGroup}/{offer.LogicalVolume}";
        if (!IsName(offer.VolumeGroup) || !IsName(offer.LogicalVolume))
        {
            throw new IOException(Strings.FormatLvmMechanism_NotAVolume(origin));
        }

        if (volume.MountPoint is not { } mountPoint)
        {
            throw new IOException(Strings.FormatLvmMechanism_NotMounted(origin));
        }

        if (Reach(mountPoint) is { } unreachable)
        {
            throw new IOException(unreachable);
        }

        await RefuseUnlessThinWithRoomAsync(offer.VolumeGroup, origin, cancellationToken).ConfigureAwait(false);

        var snapshot = $"{offer.VolumeGroup}/{name}";
        var taken = await commands.RunAsync(
            Lvm,
            ["lvcreate", "--snapshot", "--name", name, "--addtag", Tag, "--setactivationskip", "n", "--permission", "r", origin],
            cancellationToken).ConfigureAwait(false);
        if (!taken.Succeeded)
        {
            throw new IOException(Strings.FormatLvmMechanism_Taking(snapshot, taken.Said));
        }

        _groups[name] = offer.VolumeGroup;
        var shown = Path.Combine(Shown, name);
        try
        {
            Owned(folder, EveryonePasses);
            Owned(Shown, EveryonePasses);
            Directory.CreateDirectory(shown, Alone);
            var options = volume.FileSystem == "xfs" ? MountOptions + ",nouuid,norecovery" : MountOptions;
            var mounted = await commands.RunAsync(
                Mount, ["-t", volume.FileSystem, "-o", options, $"/dev/{snapshot}", shown], cancellationToken).ConfigureAwait(false);
            if (!mounted.Succeeded)
            {
                throw new IOException(Strings.FormatLvmMechanism_Mounting(snapshot, shown, mounted.Said));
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
        await HideAsync(name, cancellationToken).ConfigureAwait(false);

        if (!_groups.TryGetValue(name, out var group))
        {
            _ = await ListAsync(cancellationToken).ConfigureAwait(false);
            if (!_groups.TryGetValue(name, out group))
            {
                // No logical volume of this name carries the tag: nothing is the helper's to remove.
                return;
            }
        }

        var snapshot = $"{group}/{name}";
        var removed = await commands.RunAsync(Lvm, ["lvremove", "--yes", snapshot], cancellationToken).ConfigureAwait(false);
        if (!removed.Succeeded)
        {
            // One already gone counts as removed; one LVM cannot say is gone does not.
            _groups.Remove(name);
            if (!await ListAsync(cancellationToken).ConfigureAwait(false) || _groups.ContainsKey(name))
            {
                throw new IOException(Strings.FormatLvmMechanism_Removing(snapshot, removed.Said));
            }
        }

        _groups.Remove(name);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Those that carry the tag, in every volume group LVM lists, and those
    /// shown but carrying it nowhere, which a helper that stopped left
    /// mounted. A machine where LVM cannot list is passed over, and what it
    /// holds waits for the next sweep.
    /// </remarks>
    public async ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken)
    {
        _ = await ListAsync(cancellationToken).ConfigureAwait(false);
        List<string> names = [.. _listed];
        if (Directory.Exists(Shown))
        {
            names.AddRange(Directory.EnumerateDirectories(Shown)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !_listed.Contains(name))
                .Order(StringComparer.Ordinal));
        }

        return names;
    }

    /// <summary>
    /// Whether a name is one LVM reads as one volume group's or logical
    /// volume's: not empty, not an option, not a folder's own or its parent's
    /// name, and of letters, digits and <c>+_.-</c> alone.
    /// </summary>
    private static bool IsName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name[0] != '-' && !name.AsSpan().ContainsAnyExcept(NameCharacters);

    /// <summary>Throws unless <see cref="IsName"/>.</summary>
    private static void Single(string name)
    {
        if (!IsName(name))
        {
            throw new ArgumentException(Strings.FormatLvmMechanism_NotAName(name), nameof(name));
        }
    }

    /// <summary>
    /// Makes a folder of the helper's own with <paramref name="mode"/> where it
    /// is missing, and refuses one that is a link, is another account's, or
    /// lets another account write it. Root mounts beneath these, so one
    /// another account could change is refused, never repaired.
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

        if (info.LinkTarget is not null
            || !LocalFileSystemSource.TryStat(path, out var stat)
            || !stat.IsDirectory
            || stat.Uid != FileOwnership.EffectiveUserId
            || (stat.PermissionBits & GroupOrOthersWrite) != 0)
        {
            throw new IOException(Strings.FormatLvmMechanism_NotItsOwn(path));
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

    /// <summary>LVM's report's fields on its one line, or null where it gave no such line.</summary>
    private static string[]? Fields(string output, int count) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var line]
            && line.Split(Separator) is { } fields
            && fields.Length == count
            ? fields
            : null;

    /// <summary>A share LVM reports, with a point or a locale's comma, or null where it is none.</summary>
    private static double? Share(string field) =>
        double.TryParse(field.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var share) ? share : null;

    /// <summary>
    /// Refuses, in LVM's terms, a volume that is not thin in a pool LVM names,
    /// and one whose pool is at or past <see cref="PoolShareRefused"/> of its
    /// data or its metadata.
    /// </summary>
    private async Task RefuseUnlessThinWithRoomAsync(string group, string origin, CancellationToken cancellationToken)
    {
        var asked = await commands.RunAsync(
            Lvm, ["lvs", "--noheadings", "--separator", Separator, "-o", "segtype,pool_lv", origin], cancellationToken).ConfigureAwait(false);
        if (!asked.Succeeded || Fields(asked.Output, 2) is not [var type, var pool])
        {
            throw new IOException(Strings.FormatLvmMechanism_Asking(origin, asked.Said));
        }

        if (type != "thin" || !IsName(pool))
        {
            throw new IOException(Strings.FormatLvmMechanism_NotThin(origin, type));
        }

        var pooled = $"{group}/{pool}";
        var shares = await commands.RunAsync(
            Lvm, ["lvs", "--noheadings", "--separator", Separator, "-o", "data_percent,metadata_percent", pooled], cancellationToken)
            .ConfigureAwait(false);
        if (!shares.Succeeded || Fields(shares.Output, 2) is not [var dataField, var metadataField]
            || Share(dataField) is not { } data || Share(metadataField) is not { } metadata)
        {
            throw new IOException(Strings.FormatLvmMechanism_Asking(pooled, shares.Said));
        }

        if (data >= PoolShareRefused || metadata >= PoolShareRefused)
        {
            throw new IOException(Strings.FormatLvmMechanism_PoolFull(
                pooled,
                data.ToString("0.##", CultureInfo.InvariantCulture),
                metadata.ToString("0.##", CultureInfo.InvariantCulture),
                PoolShareRefused.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>
    /// Asks LVM for every logical volume that carries the tag, noting each
    /// name beside its volume group, in the order LVM lists them.
    /// </summary>
    /// <returns>Whether LVM answered; where it did not, nothing is noted.</returns>
    private async Task<bool> ListAsync(CancellationToken cancellationToken)
    {
        _listed.Clear();
        HashSet<string> seen = new(StringComparer.Ordinal);
        CommandOutcome listed;
        try
        {
            listed = await commands.RunAsync(
                Lvm, ["lvs", "--noheadings", "--separator", Separator, "-o", "vg_name,lv_name,lv_tags"], cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return false;
        }

        if (!listed.Succeeded)
        {
            return false;
        }

        foreach (var line in listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Split(Separator) is [var group, var name, var tags]
                && tags.Split(',').Contains(Tag, StringComparer.Ordinal)
                && IsName(group)
                && IsName(name)
                && seen.Add(name))
            {
                _groups[name] = group;
                _listed.Add(name);
            }
        }

        return true;
    }

    /// <summary>Stops showing a snapshot: unmounted, at once where nothing reads it and as soon as nothing does where something does, and its folder removed.</summary>
    private async Task HideAsync(string name, CancellationToken cancellationToken)
    {
        var shown = Path.Combine(Shown, name);
        if (!Directory.Exists(shown))
        {
            return;
        }

        if (Mounted(shown))
        {
            var unmounted = await commands.RunAsync(Umount, [shown], cancellationToken).ConfigureAwait(false);
            if (!unmounted.Succeeded)
            {
                var detached = await commands.RunAsync(Umount, ["-l", shown], cancellationToken).ConfigureAwait(false);
                if (!detached.Succeeded)
                {
                    throw new IOException(Strings.FormatLvmMechanism_Unmounting(shown, detached.Said));
                }
            }
        }

        Directory.Delete(shown);
    }
}
