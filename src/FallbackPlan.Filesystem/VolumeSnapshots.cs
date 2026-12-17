using Bodu;
using FallbackPlan.Filesystem.Resources;

namespace FallbackPlan.Filesystem;

/// <summary>
/// How a capture read what it published: the snapshot manifest's
/// <c>consistency_method</c> (specification 06 §6 key 10), for the values a
/// volume snapshot, or the lack of one, can give. Key 10's value 4,
/// application-quiesced capture, needs a hook contract of its own and no
/// provider records it (ADR-0072).
/// </summary>
public enum ConsistencyMethod : byte
{
    /// <summary>1 — read live, where the root is declared: a torn read is detected, not prevented.</summary>
    Live = 1,

    /// <summary>2 — read through a Windows shadow copy (VSS).</summary>
    Vss = 2,

    /// <summary>3 — read through a filesystem's own snapshot: APFS, Btrfs, ZFS or LVM.</summary>
    FilesystemSnapshot = 3,
}

/// <summary>
/// One root of a publication as its capture reads it (ADR-0072 Amendment 1):
/// the root, whose <see cref="ScanRoot.ReadPath"/> says where the walk reads
/// it from, and the consistency method that reading gives.
/// </summary>
/// <param name="Root">
/// The root as the job declared it, its <see cref="ScanRoot.ReadPath"/> the
/// volume snapshot's path where one was taken.
/// </param>
/// <param name="Method">How the root is read.</param>
/// <param name="LiveBecause">
/// Why a root read live was not read through a volume snapshot, where the
/// provider knows: its volume offers no mechanism, or the mechanism refused.
/// Null for a root read through one, and for a root no provider was asked to
/// take one for.
/// </param>
public sealed record RootCapture(ScanRoot Root, ConsistencyMethod Method, string? LiveBecause = null);

/// <summary>
/// The volume snapshots taken for one publication, and how each of its roots
/// is read (ADR-0072 Amendment 1): one <see cref="RootCapture"/> per root, in
/// the order the roots were given. Disposing it releases what was taken,
/// once, however often it is disposed.
/// </summary>
public sealed class VolumeSnapshotSet : IAsyncDisposable
{
    private Func<ValueTask>? _release;

    /// <summary>A set of root captures.</summary>
    /// <param name="roots">One capture per root; at least one.</param>
    /// <param name="release">Releases every volume snapshot taken for the set; null where none was.</param>
    /// <exception cref="ArgumentOutOfRangeException">A capture names a method no volume snapshot gives.</exception>
    /// <exception cref="ArgumentException">
    /// A capture claims a volume snapshot for a root it reads where the root is
    /// declared — the one claim that would make the snapshot's record stronger
    /// than its read.
    /// </exception>
    public VolumeSnapshotSet(IReadOnlyList<RootCapture> roots, Func<ValueTask>? release = null)
    {
        ThrowHelper.ThrowIfNull(roots);
        ThrowHelper.ThrowIfZeroOrNegative(roots.Count);

        foreach (var capture in roots)
        {
            ThrowHelper.ThrowIfNull(capture);
            if (!Enum.IsDefined(capture.Method))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(roots),
                    capture.Method,
                    Strings.FormatVolumeSnapshotSet_NoSuchConsistencyMethod(capture.Root.Path));
            }

            if (capture.Method != ConsistencyMethod.Live
                && string.Equals(capture.Root.ReadPath, capture.Root.Path, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    Strings.FormatVolumeSnapshotSet_RootClaimsVolumeSnapshot(capture.Root.Path), nameof(roots));
            }
        }

        Roots = roots;
        ScanRoots = [.. roots.Select(capture => capture.Root)];
        ConsistencyMethod = ConsistencyFloor.Of([.. roots.Select(capture => capture.Method)]);
        _release = release;
    }

    /// <summary>How each root is read, in the order the roots were given.</summary>
    public IReadOnlyList<RootCapture> Roots { get; }

    /// <summary>The roots for the walk, each read from its <see cref="ScanRoot.ReadPath"/>.</summary>
    public IReadOnlyList<ScanRoot> ScanRoots { get; }

    /// <summary>The method the snapshot records: the weakest any root got (<see cref="ConsistencyFloor"/>).</summary>
    public ConsistencyMethod ConsistencyMethod { get; }

    /// <summary>Every root read where it is declared, with nothing taken and nothing to release.</summary>
    /// <param name="roots">The roots.</param>
    /// <param name="because">Why, where there is a reason to give.</param>
    /// <returns>The set.</returns>
    public static VolumeSnapshotSet Live(IReadOnlyList<ScanRoot> roots, string? because = null)
    {
        ThrowHelper.ThrowIfNull(roots);
        return new([.. roots.Select(root => new RootCapture(root, ConsistencyMethod.Live, because))]);
    }

    /// <summary>Releases what was taken; a second call does nothing.</summary>
    /// <returns>A task completing once the release has.</returns>
    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _release, null)?.Invoke() ?? ValueTask.CompletedTask;
}

/// <summary>
/// Takes the volume snapshots a publication reads its roots through, before
/// either walk, and says how each root is read (ADR-0072 Amendment 1).
/// </summary>
/// <remarks>
/// A provider answers for every root it is given, in order. A root whose
/// volume offers no volume snapshot is read live, saying why where the
/// provider knows; that is an answer, not a failure. A provider that throws
/// instead leaves the publication to read every root live.
/// </remarks>
public interface IVolumeSnapshotProvider
{
    /// <summary>Takes a volume snapshot of each root's volume that offers one, for one run.</summary>
    /// <param name="roots">The publication's roots, as declared.</param>
    /// <param name="cancellationToken">Cancels the taking.</param>
    /// <returns>How each root is read; disposing it releases what was taken.</returns>
    ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken);
}

/// <summary>
/// The provider that takes nothing: every root is read where it is declared
/// and records <see cref="ConsistencyMethod.Live"/>. It is what a publication
/// uses where it is given no other.
/// </summary>
public sealed class LiveCapture : IVolumeSnapshotProvider
{
    private LiveCapture()
    {
    }

    /// <summary>The one instance.</summary>
    public static LiveCapture Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken) =>
        ValueTask.FromResult(VolumeSnapshotSet.Live(roots));
}

/// <summary>
/// The volume a path is on, as the probe finds it, and the volume snapshot
/// that volume offers, or why it offers none (ADR-0072 Amendment 2).
/// </summary>
/// <param name="MountPoint">
/// Where the volume is mounted: on Linux and macOS the mount point holding the
/// path, on Windows the volume mount point, a drive's root or a folder a volume
/// is mounted at. Null where the volume could not be identified.
/// </param>
/// <param name="FileSystem">
/// The filesystem's type as the platform names it, in lower case, as the
/// probe's <see cref="SourceFilesystemInfo.Name"/> gives it: <c>ext4</c>,
/// <c>btrfs</c>, <c>apfs</c>, <c>ntfs</c>; <c>unknown</c> where it could not be
/// identified.
/// </param>
/// <param name="Source">
/// What is mounted there, as the platform names it: a device, a ZFS dataset, a
/// network export, a Windows volume GUID path. Null where it names none.
/// </param>
/// <param name="Offer">The volume snapshot the volume offers, or why none.</param>
public sealed record VolumeDescription(string? MountPoint, string FileSystem, string? Source, VolumeSnapshotOffer Offer)
{
    /// <summary>A volume that could not be identified, which offers nothing, and says so.</summary>
    public static VolumeDescription NotIdentified =>
        new(null, "unknown", null, new VolumeSnapshotOffer.None(Strings.VolumeDescription_NotIdentified));
}

/// <summary>
/// The volume snapshot a volume offers, with what its mechanism needs to take
/// one, or <see cref="None"/> and why (ADR-0072 Amendment 2). An offer is what
/// the volume could give; nothing is taken by naming it.
/// </summary>
public abstract record VolumeSnapshotOffer
{
    private VolumeSnapshotOffer()
    {
    }

    /// <summary>
    /// Every kind an offer names, as the snapshot helper's protocol and the
    /// client-service contract name them (ADR-0072 Amendment 8).
    /// </summary>
    public static IReadOnlyList<string> Kinds { get; } = ["vss", "apfs", "btrfs", "zfs", "lvm"];

    /// <summary>
    /// The kind of volume snapshot offered, one of <see cref="Kinds"/>: what
    /// the snapshot helper is asked whether it takes, and what a draft's
    /// report says a volume offers. Null for <see cref="None"/>.
    /// </summary>
    public string? Kind => this switch
    {
        Vss => "vss",
        Apfs => "apfs",
        Btrfs => "btrfs",
        Zfs => "zfs",
        Lvm => "lvm",
        _ => null,
    };

    /// <summary>A Windows shadow copy of the volume.</summary>
    /// <param name="VolumeGuidPath">The volume's GUID path, <c>\\?\Volume{…}\</c>, which names it to VSS.</param>
    public sealed record Vss(string VolumeGuidPath) : VolumeSnapshotOffer;

    /// <summary>An APFS volume snapshot.</summary>
    /// <param name="Device">The APFS volume's device, <c>/dev/diskNsM</c>.</param>
    public sealed record Apfs(string Device) : VolumeSnapshotOffer;

    /// <summary>A Btrfs snapshot of the subvolume holding the path.</summary>
    /// <param name="SubvolumeRoot">
    /// The subvolume's root directory, which is not always the one mounted: a
    /// subvolume inside another has a device of its own and no mount.
    /// </param>
    public sealed record Btrfs(string SubvolumeRoot) : VolumeSnapshotOffer;

    /// <summary>A ZFS snapshot of the dataset holding the path.</summary>
    /// <param name="Dataset">The dataset's name, <c>pool/…</c>.</param>
    /// <param name="MountPoint">Where the dataset is mounted, under which its snapshots appear.</param>
    public sealed record Zfs(string Dataset, string MountPoint) : VolumeSnapshotOffer;

    /// <summary>An LVM snapshot of the logical volume the filesystem is on.</summary>
    /// <param name="VolumeGroup">The volume group's name.</param>
    /// <param name="LogicalVolume">The logical volume's name.</param>
    public sealed record Lvm(string VolumeGroup, string LogicalVolume) : VolumeSnapshotOffer;

    /// <summary>No volume snapshot: a root here is read live.</summary>
    /// <param name="Reason">Why, in words a person can act on.</param>
    public sealed record None(string Reason) : VolumeSnapshotOffer;
}
