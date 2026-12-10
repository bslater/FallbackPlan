using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A repository on this machine's own disk, and the backups a test takes into
/// it of a folder, through whatever provider the test gives: the agent's
/// provider asking a real helper, or none.
/// </summary>
internal sealed class BackupRig : IDisposable
{
    private static readonly RepositoryId Repo = RepositoryId.FromBytes(Convert.FromHexString("0172000000000000000000000000004b"));
    private static readonly WriterId Writer = WriterId.FromBytes(Convert.FromHexString("b072000000000000000000000000004b"));

    // A folder of its own at the top of the temporary folder: the rig runs as
    // root in CI's root step and unprivileged in the suite's, and a parent
    // the two shared would be root's.
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fbp-sh-backup-{Guid.NewGuid():n}");

    public BackupRig()
    {
        Directory.CreateDirectory(Spool);
        Catalogue = CatalogueDb.Open(Path.Combine(_root, "catalogue.db"), Repo);
    }

    /// <summary>The catalogue every backup is projected into.</summary>
    public CatalogueDb Catalogue { get; }

    private string Spool => Path.Combine(_root, "spool");

    /// <summary>A backup of one folder, the snapshot before it named where there is one.</summary>
    /// <param name="folder">The folder, where it is declared.</param>
    /// <param name="provider">What takes its volume snapshot.</param>
    /// <param name="prior">The snapshot before it, or null for a full backup.</param>
    /// <returns>The published snapshot, and its identity.</returns>
    public async Task<(PublishedTreeSnapshot Published, byte[] SnapshotId)> BackUpAsync(
        string folder, IVolumeSnapshotProvider provider, byte[]? prior = null)
    {
        var snapshotId = Guid.NewGuid().ToByteArray();
        using var keys = RepositoryKeySet.FromWriteCredential(TestAuthority.Shared.Credential);
        using var credential = TestAuthority.Shared.Credential.Clone();
        var published = await new PublicationOrchestrator(
            CapturePolicy.Default with { DedupTrustDomain = DedupTrustDomain.Device },
            Repo,
            Writer,
            KeyGeneration.Zero,
            keys,
            credential,
            new LocalFileSystemObjectStore(Path.Combine(_root, "store")),
            new WriterSequence(new FileSequenceStateStore(Path.Combine(Spool, "sequence.txt"))),
            Spool,
            FormatVersions.SealedDataPlane,
            observer: null,
            Catalogue).PublishAsync(
                new SnapshotJob
                {
                    Source = new LocalFileSystemSource(),
                    Roots = [new ScanRoot(folder)],
                    VolumeSnapshots = provider,
                    DeviceId = Enumerable.Repeat((byte)0x4b, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x72, 16).ToArray(),
                    SnapshotId = snapshotId,
                    PriorSnapshotId = prior is { } before ? new ReadOnlyMemory<byte>(before) : null,
                    NowUnixMilliseconds = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 1,
                    ClientVersion = "snapshot-helper-tests/1.0",
                },
                CancellationToken.None);
        return (published, snapshotId);
    }

    public void Dispose()
    {
        Catalogue.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}

/// <summary>
/// A provider that does something once the volume snapshots are taken, before
/// either walk reads them: changes the live folder, as a change the walks must
/// not see, or looks at what was taken.
/// </summary>
/// <param name="inner">The provider that takes the volume snapshots.</param>
/// <param name="then">What is done once they are taken.</param>
internal sealed class ThenChanging(IVolumeSnapshotProvider inner, Action<VolumeSnapshotSet> then) : IVolumeSnapshotProvider
{
    public async ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken)
    {
        var taken = await inner.TakeAsync(roots, cancellationToken);
        then(taken);
        return taken;
    }
}

/// <summary>
/// A provider whose volume snapshots outlive the backup that took them, until
/// the test releases them: held, a volume snapshot's device is one no other
/// can be given.
/// </summary>
/// <param name="inner">The provider that takes the volume snapshots.</param>
internal sealed class HoldingOn(IVolumeSnapshotProvider inner) : IVolumeSnapshotProvider, IAsyncDisposable
{
    private readonly List<VolumeSnapshotSet> _held = [];

    public async ValueTask<VolumeSnapshotSet> TakeAsync(IReadOnlyList<ScanRoot> roots, CancellationToken cancellationToken)
    {
        var taken = await inner.TakeAsync(roots, cancellationToken);
        _held.Add(taken);
        return new VolumeSnapshotSet(taken.Roots);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var set in _held)
        {
            await set.DisposeAsync();
        }
    }
}
