using Bodu;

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
                    nameof(roots), capture.Method, $"root '{capture.Root.Path}' names a consistency method no volume snapshot gives");
            }

            if (capture.Method != ConsistencyMethod.Live
                && string.Equals(capture.Root.ReadPath, capture.Root.Path, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"root '{capture.Root.Path}' claims a volume snapshot and is read where it is declared", nameof(roots));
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
