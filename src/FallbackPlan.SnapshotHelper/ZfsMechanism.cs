using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// ZFS's snapshot, behind the helper (ADR-0072 Amendment 15): a snapshot of
/// the dataset the probe's offer names, taken by ZFS's own <c>zfs</c>, marked
/// as the helper's, and mounted read-only beneath the helper's folder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Where it is kept.</b> Where ZFS keeps every snapshot, in the dataset's
/// pool, under the keeper's name. It is in no tree a backup walks: ZFS shows
/// snapshots only beneath a dataset's <c>.zfs</c> folder, which no listing
/// shows unless a person asked for it.
/// </para>
/// <para>
/// <b>Which are the helper's.</b> Each carries the user property
/// <see cref="Mark"/>, set as it is taken. A release and a reap destroy only a
/// snapshot carrying it, so a snapshot a person took under a name of the
/// helper's prefix is never destroyed.
/// </para>
/// <para>
/// <b>Where it is shown.</b> At <c>zfs/&lt;name&gt;</c> beneath the helper's
/// folder, by a read-only mount that runs nothing, takes no device and honours
/// no set-user bit, in a folder of ZFS's own so that no other mechanism takes
/// a ZFS snapshot shown there for one of its own. Every account may pass the
/// folders above it; beneath the dataset's root the snapshot keeps every mode,
/// owner and access list. So it takes one only of a dataset whose mount point
/// every account may reach live, as Btrfs's does of a subvolume
/// (<see cref="LiveReach"/>).
/// </para>
/// <para>
/// The programs are named by their names and found where the system keeps
/// them (Amendment 18), and run by the paths they were found at, no shell between, so
/// nothing in the environment chooses them. A machine without ZFS's tools, or whose
/// kernel has no ZFS, holds none of its snapshots, and lists none.
/// </para>
/// </remarks>
/// <param name="folder">The helper's folder, beneath which it shows.</param>
/// <param name="commands">What runs the programs.</param>
[UnsupportedOSPlatform("windows")]
internal sealed class ZfsMechanism(string folder, IHelperCommands commands) : IVolumeSnapshotMechanism
{
    /// <summary>ZFS's program that takes, lists and destroys snapshots, found where the system keeps it (Amendment 18).</summary>
    internal const string Zfs = "zfs";

    /// <summary>The program that mounts, found as <see cref="Zfs"/> is.</summary>
    internal const string Mount = "mount";

    /// <summary>The program that unmounts, found as <see cref="Zfs"/> is.</summary>
    internal const string Umount = "umount";

    /// <summary>The user property that marks a snapshot as the helper's.</summary>
    internal const string Mark = "fallbackplan:helper";

    /// <summary>A read-only mount that runs nothing, takes no device and honours no set-user bit.</summary>
    internal const string MountOptions = "ro,nosuid,nodev,noexec";

    /// <summary>The value of <see cref="Mark"/> on a snapshot the helper took.</summary>
    private const string Marked = "taken";

    private const UnixFileMode Alone = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryonePasses =
        Alone | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>Write permission for the group or everyone else.</summary>
    private const uint GroupOrOthersWrite = 0x12;

    private static readonly System.Buffers.SearchValues<char> NotInADataset = System.Buffers.SearchValues.Create("@#%,\n\t\0");

    private static readonly System.Buffers.SearchValues<char> NameCharacters =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.:");

    /// <summary>The dataset each snapshot it took or found is of, by name.</summary>
    private readonly Dictionary<string, string> _datasets = new(StringComparer.Ordinal);

    /// <summary>The names ZFS listed with the mark the last time it was asked, in its order.</summary>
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
    public string Kind => "zfs";

    private string Shown => Path.Combine(folder, "zfs");

    /// <inheritdoc />
    public bool Takes(VolumeSnapshotOffer offer) => offer is VolumeSnapshotOffer.Zfs;

    /// <inheritdoc />
    public async ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        Single(name);
        var offer = (VolumeSnapshotOffer.Zfs)volume.Offer;
        if (!IsDataset(offer.Dataset))
        {
            throw new IOException(Strings.FormatZfsMechanism_NotADataset(offer.Dataset));
        }

        if (Reach(offer.MountPoint) is { } unreachable)
        {
            throw new IOException(unreachable);
        }

        var snapshot = $"{offer.Dataset}@{name}";
        var taken = await commands.RunAsync(Zfs, ["snapshot", "-o", $"{Mark}={Marked}", snapshot], cancellationToken).ConfigureAwait(false);
        if (!taken.Succeeded)
        {
            throw new IOException(Strings.FormatZfsMechanism_Taking(snapshot, taken.Said));
        }

        _datasets[name] = offer.Dataset;
        var shown = Path.Combine(Shown, name);
        try
        {
            Owned(folder, EveryonePasses);
            Owned(Shown, EveryonePasses);
            Directory.CreateDirectory(shown, Alone);
            var mounted = await commands.RunAsync(
                Mount, ["-t", "zfs", "-o", MountOptions, snapshot, shown], cancellationToken).ConfigureAwait(false);
            if (!mounted.Succeeded)
            {
                throw new IOException(Strings.FormatZfsMechanism_Mounting(snapshot, shown, mounted.Said));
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

        return new TakenVolumeSnapshot(shown, offer.MountPoint);
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        Single(name);
        await HideAsync(name, cancellationToken).ConfigureAwait(false);

        if (!_datasets.TryGetValue(name, out var dataset))
        {
            _ = await ListAsync(cancellationToken).ConfigureAwait(false);
            if (!_datasets.TryGetValue(name, out dataset))
            {
                // No snapshot of this name carries the mark: nothing is the helper's to destroy.
                return;
            }
        }

        var snapshot = $"{dataset}@{name}";
        var destroyed = await commands.RunAsync(Zfs, ["destroy", snapshot], cancellationToken).ConfigureAwait(false);
        if (!destroyed.Succeeded)
        {
            // One already gone counts as destroyed; one ZFS cannot say is gone does not.
            _datasets.Remove(name);
            if (!await ListAsync(cancellationToken).ConfigureAwait(false) || _datasets.ContainsKey(name))
            {
                throw new IOException(Strings.FormatZfsMechanism_Destroying(snapshot, destroyed.Said));
            }
        }

        _datasets.Remove(name);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Those that carry the mark, of every dataset ZFS lists, and those shown
    /// but carrying it nowhere, which a helper that stopped left mounted. A
    /// machine where ZFS cannot list is passed over, and what it holds waits
    /// for the next sweep.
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
    /// Whether a dataset's name is one ZFS reads as one dataset: not empty,
    /// not an option, and holding none of the characters that name a
    /// snapshot, a bookmark, a range or a list.
    /// </summary>
    private static bool IsDataset(string dataset) =>
        dataset.Length > 0 && dataset[0] != '-' && dataset.AsSpan().IndexOfAny(NotInADataset) < 0;

    /// <summary>
    /// Whether a name is one a keeper gives: one path component, and one
    /// snapshot's name to ZFS, of letters, digits and <c>-_.:</c>, not an
    /// option.
    /// </summary>
    private static bool IsName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name[0] != '-' && !name.AsSpan().ContainsAnyExcept(NameCharacters);

    /// <summary>Throws unless <see cref="IsName"/>.</summary>
    private static void Single(string name)
    {
        if (!IsName(name))
        {
            throw new ArgumentException(Strings.FormatZfsMechanism_NotAName(name), nameof(name));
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
            throw new IOException(Strings.FormatZfsMechanism_NotItsOwn(path));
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

    /// <summary>
    /// Asks ZFS for every snapshot that carries the mark, noting each name
    /// beside its dataset, in the order ZFS lists them.
    /// </summary>
    /// <returns>Whether ZFS answered; where it did not, nothing is noted.</returns>
    private async Task<bool> ListAsync(CancellationToken cancellationToken)
    {
        _listed.Clear();
        HashSet<string> seen = new(StringComparer.Ordinal);
        CommandOutcome listed;
        try
        {
            listed = await commands.RunAsync(Zfs, ["list", "-H", "-t", "snapshot", "-o", $"name,{Mark}"], cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return false;
        }

        if (!listed.Succeeded)
        {
            return false;
        }

        foreach (var line in listed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Split('\t') is [var snapshot, Marked]
                && snapshot.IndexOf('@', StringComparison.Ordinal) is > 0 and var at
                && snapshot[(at + 1)..] is var name
                && IsName(name)
                && seen.Add(name))
            {
                _datasets[name] = snapshot[..at];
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
                    throw new IOException(Strings.FormatZfsMechanism_Unmounting(shown, detached.Said));
                }
            }
        }

        Directory.Delete(shown);
    }
}
