using Bodu;
using FallbackPlan.Filesystem.Local.Resources;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// The provider that asks the snapshot helper for the volume snapshots a
/// publication reads its roots through (ADR-0072 Amendment 3).
/// </summary>
/// <remarks>
/// <para>
/// It probes each root's volume itself, unprivileged, and asks the helper
/// once for each volume that offers a volume snapshot, not once for each root
/// on it: two roots one volume holds are read beneath one volume snapshot. A
/// volume is the one the offer names — a Btrfs subvolume, a ZFS dataset, an
/// LVM logical volume, a Windows or APFS volume — so two roots on one Btrfs
/// mount but in two subvolumes are two volumes.
/// </para>
/// <para>
/// A root is read live, saying why, where its volume offers none, where no
/// helper is installed, where the helper refuses, and where it does not
/// answer within the client's bound. None of these fails a backup: each is
/// the capture there would be without a helper. A cancelled run releases what
/// it had taken and is cancelled; a take already asked is answered first.
/// </para>
/// <para>
/// A volume snapshot whose root this account cannot read is released as soon
/// as it is answered, and its volume's roots are read live, saying why
/// (ADR-0072 Amendment 9). Read through, the walk would fail where reading
/// live would not, and reading live is never a failure. A root this account
/// may pass but not list errs the same way, costing the volume snapshot and
/// never the backup.
/// </para>
/// </remarks>
/// <param name="describe">The probe: the volume a root is on, as <see cref="IFileSystemSource.DescribeVolume"/> answers.</param>
/// <param name="helper">The helper, as the agent asks it.</param>
public sealed class SnapshotHelperCapture(Func<string, VolumeDescription> describe, ISnapshotHelper helper) : IVolumeSnapshotProvider
{
    private static readonly char[] PosixSeparators = ['/'];
    private static readonly char[] WindowsSeparators = ['\\', '/'];

    /// <summary>A declared path with its links resolved, as the probe resolves it.</summary>
    internal Func<string, string> Resolve { get; init; } = Resolved;

    /// <inheritdoc />
    public async ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(roots);
        ThrowHelper.ThrowIfNull(describe);
        ThrowHelper.ThrowIfNull(helper);

        var captures = new RootCapture[roots.Count];
        var volumes = new Dictionary<VolumeSnapshotOffer, List<int>>();
        List<VolumeSnapshotOffer> order = [];
        for (var index = 0; index < roots.Count; index++)
        {
            var offer = describe(Path.GetFullPath(roots[index].Path)).Offer;
            if (offer is VolumeSnapshotOffer.None none)
            {
                captures[index] = new RootCapture(roots[index], ConsistencyMethod.Live, none.Reason);
                continue;
            }

            if (!volumes.TryGetValue(offer, out var onIt))
            {
                volumes[offer] = onIt = [];
                order.Add(offer);
            }

            onIt.Add(index);
        }

        // A take in flight is not cut off, since the name it answers is the
        // only way to give back what it took: a cancelled run is seen between
        // volumes, each take bounded by the client's wait, and releases what
        // it took before it ends.
        List<string> taken = [];
        try
        {
            foreach (var offer in order)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var onIt = volumes[offer];
                var answer = await AskAsync(new HelperMessage.Take(Path.GetFullPath(roots[onIt[0]].Path)), CancellationToken.None)
                    .ConfigureAwait(false);
                if (answer is HelperMessage.Taken volumeSnapshot)
                {
                    if (WhyUnreadable(volumeSnapshot.Root) is { } unreadable)
                    {
                        // One the helper would not release stays the set's
                        // to release, so its release says it was refused.
                        if (!await ReleasedAsync(volumeSnapshot.Name).ConfigureAwait(false))
                        {
                            taken.Add(volumeSnapshot.Name);
                        }

                        answer = new HelperMessage.Refused(Strings.FormatSnapshotHelperCapture_Unreadable(unreadable));
                    }
                    else
                    {
                        taken.Add(volumeSnapshot.Name);
                    }
                }

                var method = offer is VolumeSnapshotOffer.Vss ? ConsistencyMethod.Vss : ConsistencyMethod.FilesystemSnapshot;
                foreach (var index in onIt)
                {
                    captures[index] = Capture(roots[index], answer, method);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            await ReleaseQuietlyAsync(taken).ConfigureAwait(false);
            throw;
        }

        return new VolumeSnapshotSet(captures, taken.Count == 0 ? null : () => ReleaseAsync(taken));
    }

    /// <summary>
    /// Where a walk reads a root through a volume snapshot: the snapshot's
    /// root joined with the part of the root's path beyond the mount point or
    /// subvolume root the helper answered, matched by whole components; null
    /// where the volume snapshot does not hold the root.
    /// </summary>
    /// <param name="declared">The root's full path, its links resolved.</param>
    /// <param name="root">Where the volume snapshot can be read from.</param>
    /// <param name="base">The mount point or subvolume root the volume snapshot copies.</param>
    /// <param name="windows">Whether the paths are Windows': either separator, and any case.</param>
    /// <returns>The read path, or null.</returns>
    internal static string? ReadPath(string declared, string root, string @base, bool windows)
    {
        var separators = windows ? WindowsSeparators : PosixSeparators;
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var under = @base.TrimEnd(separators);
        var path = declared.TrimEnd(separators);

        if (!path.StartsWith(under, comparison))
        {
            return null;
        }

        var beyond = path[under.Length..];
        if (beyond.Length > 0 && Array.IndexOf(separators, beyond[0]) < 0)
        {
            return null;
        }

        beyond = beyond.TrimStart(separators);
        if (beyond.Length == 0)
        {
            return root;
        }

        return windows
            ? root.TrimEnd(separators) + '\\' + beyond.Replace('/', '\\')
            : root.TrimEnd(separators) + '/' + beyond;
    }

    /// <summary>
    /// Where macOS's data volume holds a path, given the mount point the helper
    /// answered: beneath <see cref="DataVolume"/> for a path a firmlink reaches
    /// it by, such as <c>/Users</c> or <c>/private</c>, and the path itself
    /// otherwise (ADR-0072 Amendment 14).
    /// </summary>
    /// <remarks>
    /// Every firmlink macOS makes joins a folder of the system volume to the
    /// folder of the same path within the data volume, so a path the data
    /// volume holds and that is not beneath its mount point is at the same
    /// path beneath it. The helper answers the data volume's mount point only
    /// for a root its probe found on that volume.
    /// </remarks>
    /// <param name="path">A full path, its links resolved.</param>
    /// <param name="mountPoint">The mount point the helper answered.</param>
    /// <returns>The path, as one beneath the data volume's mount point where it is that volume's.</returns>
    internal static string OnDataVolume(string path, string mountPoint) =>
        string.Equals(mountPoint.TrimEnd('/'), DataVolume, StringComparison.Ordinal)
            && !string.Equals(path, DataVolume, StringComparison.Ordinal)
            && !path.StartsWith(DataVolume + "/", StringComparison.Ordinal)
            ? DataVolume + (path == "/" ? string.Empty : path)
            : path;

    /// <summary>Where macOS mounts its data volume, beneath the read-only system volume.</summary>
    internal const string DataVolume = "/System/Volumes/Data";

    /// <summary>
    /// Why this account cannot read a volume snapshot's root, in the
    /// platform's words, or null where it can: the root is opened and one
    /// entry of it read, the cheapest real read on every platform.
    /// </summary>
    /// <param name="root">The root the helper answered.</param>
    /// <returns>Why not, or null.</returns>
    internal static string? WhyUnreadable(string root)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            _ = entries.MoveNext();
            return null;
        }
        catch (Exception unreadable) when (unreadable
            is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return unreadable.Message;
        }
    }

    /// <summary>
    /// <paramref name="path"/> made full, with its links resolved through its
    /// nearest existing ancestor: on Linux, as the probe finds a root's volume
    /// (ADR-0072 Amendment 2); on macOS, so that a root beneath a link is read
    /// where the link leads on the volume snapshot (Amendment 14).
    /// </summary>
    /// <param name="path">A root's path, where it is declared.</param>
    /// <returns>The resolved path.</returns>
    internal static string Resolved(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            return full;
        }

        // The probe resolves the nearest ancestor that exists; what lies
        // beyond it is joined back, since it is where the root will be.
        List<string> beyond = [];
        for (var current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            if (Path.Exists(current))
            {
                beyond.Reverse();
                return Path.Join([OperatingSystem.IsMacOS() ? MacVolumes.Resolved(current) : LinuxVolumes.Resolved(current), .. beyond]);
            }

            beyond.Add(Path.GetFileName(current));
        }

        return full;
    }

    private RootCapture Capture(ScanRoot root, HelperMessage answer, ConsistencyMethod method)
    {
        switch (answer)
        {
            case HelperMessage.Taken taken:
                var declared = Resolve(Path.GetFullPath(root.Path));
                var read = ReadPath(
                    OperatingSystem.IsMacOS() ? OnDataVolume(declared, taken.Base) : declared,
                    taken.Root,
                    taken.Base,
                    OperatingSystem.IsWindows());

                // A read path that is the declared one would read the root
                // live and record a volume snapshot's method.
                return read is null || string.Equals(read, root.Path, StringComparison.Ordinal)
                    ? new RootCapture(root, ConsistencyMethod.Live, Strings.FormatSnapshotHelperCapture_NotHeld(taken.Name))
                    : new RootCapture(root with { ReadPath = read }, method);
            case HelperMessage.Refused refused:
                return new RootCapture(root, ConsistencyMethod.Live, refused.Reason);
            default:
                return new RootCapture(root, ConsistencyMethod.Live, Strings.SnapshotHelperCapture_AnsweredOtherwise);
        }
    }

    /// <summary>The helper's answer, or a refusal saying why it could not be asked.</summary>
    private async ValueTask<HelperMessage> AskAsync(HelperMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await helper.AskAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (SnapshotHelperUnavailableException unavailable)
        {
            return new HelperMessage.Refused(unavailable.Message);
        }
    }

    /// <summary>Releases every name, each whatever became of the others, and says which were not.</summary>
    private async ValueTask ReleaseAsync(IReadOnlyList<string> names)
    {
        List<Exception> failures = [];
        foreach (var name in names)
        {
            var answer = await AskAsync(new HelperMessage.Release(name), CancellationToken.None).ConfigureAwait(false);
            switch (answer)
            {
                case HelperMessage.Released released when string.Equals(released.Name, name, StringComparison.Ordinal):
                    break;
                case HelperMessage.Refused refused:
                    failures.Add(new IOException(Strings.FormatSnapshotHelperCapture_NotReleased(name, refused.Reason)));
                    break;
                default:
                    failures.Add(new IOException(Strings.FormatSnapshotHelperCapture_NotReleased(name, Strings.SnapshotHelperCapture_AnsweredOtherwise)));
                    break;
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }

    /// <summary>Releases one name, saying whether the helper released it.</summary>
    private async ValueTask<bool> ReleasedAsync(string name)
    {
        try
        {
            await ReleaseAsync([name]).ConfigureAwait(false);
            return true;
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    private async ValueTask ReleaseQuietlyAsync(IReadOnlyList<string> names)
    {
        try
        {
            await ReleaseAsync(names).ConfigureAwait(false);
        }
        catch (AggregateException)
        {
            // The run is cancelled, and what could not be released is the
            // helper's to reap once it outlives the longest it is held.
        }
    }
}
