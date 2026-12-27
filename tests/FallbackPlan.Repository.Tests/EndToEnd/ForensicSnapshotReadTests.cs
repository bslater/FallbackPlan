using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A targeted forensic rebuild reads the snapshot its target names and no
/// other (ADR-0243; NFR-PERF-015): the key a snapshot is filed under ends in
/// its identifier (specification 01 §2), so the rebuild reads the keys that
/// name its target, and the rest only when none of them holds it. A whole
/// rebuild reads every snapshot, eight at a time, in listing order.
/// </summary>
/// <remarks>
/// <para>
/// The key is never evidence. The snapshot read is the one its own
/// authenticated manifest says it is, as before. A key that names the target
/// and holds another snapshot, or a target filed under a key that does not
/// name it, leaves the rebuild to read the rest, and it finds the target
/// there as a rebuild that read every snapshot found it.
/// </para>
/// <para>
/// Before, a targeted rebuild read and decoded every snapshot in the
/// repository, one after another, to keep the one it wanted. With the
/// placement hint a target's footers are read in about a third of a second
/// through a 30 ms round trip, and a repository of a thousand snapshots
/// then spent half a minute more reading the snapshots it did not want.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicSnapshotReadTests : ArchiveTestHarness
{
    private const int Snapshots = 10;
    private const int Target = 4;

    [TestMethod]
    [DataRow(false, DisplayName = "a snapshot target")]
    [DataRow(true, DisplayName = "a file target")]
    public async Task ATarget_ReadsTheOneSnapshotItNames_AndNoOther(bool file)
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new SnapshotWatch(store);
        using var catalogue = Open("targeted");

        var report = await RebuildAsync(watched, credential, catalogue, TargetOf(file));

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        CollectionAssert.AreEqual(new[] { SnapshotKey(Target) }, watched.Read.Distinct().ToArray());
        Assert.AreEqual(Convert.ToHexString(SnapshotIdOf(Target)), Convert.ToHexString(Assert.ContainsSingle(catalogue.EnumerateSnapshots()).SnapshotId.Span));
    }

    [TestMethod]
    public async Task ATargetFiledUnderAKeyThatDoesNotNameIt_IsFoundAmongTheRest_ThoughTheKeyNamingItHoldsAnother()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        // The target's own key holds the next snapshot, and the target is
        // filed under a key that names no snapshot at all.
        var own = Path.Combine(StoreRoot, SnapshotKey(Target).Value);
        var elsewhere = MetadataStoreKeys.Snapshot(Device, Set, Enumerable.Repeat((byte)0xEE, 16).ToArray());
        File.Move(own, Path.Combine(StoreRoot, elsewhere.Value));
        File.Copy(Path.Combine(StoreRoot, SnapshotKey(Target + 1).Value), own);

        var watched = new SnapshotWatch(store);
        using var catalogue = Open("misfiled");
        var report = await RebuildAsync(watched, credential, catalogue, TargetOf(file: true));

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.AreEqual(SnapshotKey(Target), watched.Read[0], "the key naming the target is read first");
        Assert.Contains(elsewhere, watched.Read);
        Assert.AreEqual(Convert.ToHexString(SnapshotIdOf(Target)), Convert.ToHexString(Assert.ContainsSingle(catalogue.EnumerateSnapshots()).SnapshotId.Span));
    }

    [TestMethod]
    public async Task ATargetNoSnapshotHolds_ReadsEverySnapshot_AndIsNotFound()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new SnapshotWatch(store);
        using var catalogue = Open("absent");

        var report = await RebuildAsync(
            watched, credential, catalogue, new ForensicTarget.Snapshot(Enumerable.Repeat((byte)0xEF, 16).ToArray()));

        Assert.IsFalse(report.TargetFound);
        Assert.HasCount(Snapshots, watched.Read.Distinct().ToList());
    }

    [TestMethod]
    public async Task AWholeRebuild_ReadsEightSnapshotsAtOnce_AndProjectsEveryOne()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new SnapshotWatch(store, hold: TimeSpan.FromMilliseconds(100));
        using var catalogue = Open("whole");

        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything());

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.AreEqual(8, watched.PeakHeld);
        Assert.HasCount(Snapshots, catalogue.EnumerateSnapshots());
    }

    private static readonly byte[] Device = Enumerable.Repeat((byte)0x26, 16).ToArray();
    private static readonly byte[] Set = Enumerable.Repeat((byte)0x37, 16).ToArray();

    private static byte[] SnapshotIdOf(int index) => Enumerable.Repeat((byte)(0x60 + index), 16).ToArray();

    private static ObjectKey SnapshotKey(int index) => MetadataStoreKeys.Snapshot(Device, Set, SnapshotIdOf(index));

    private static ForensicTarget TargetOf(bool file) => file
        ? new ForensicTarget.SnapshotPath(SnapshotIdOf(Target), $"docs/file-{Target}.bin")
        : new ForensicTarget.Snapshot(SnapshotIdOf(Target));

    /// <summary>
    /// Publishes <see cref="Snapshots"/> snapshots of one small file each,
    /// then deletes every index object, the premise a forensic rebuild runs
    /// under.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        for (var index = 0; index < Snapshots; index++)
        {
            var source = new FakeFileSystemSource();
            source.AddFile($"docs/file-{index}.bin", Enumerable.Repeat((byte)index, 4096).ToArray());
            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Device,
                    BackupSetId = Set,
                    SnapshotId = SnapshotIdOf(index),
                    NowUnixMilliseconds = 1_722_600_000_000UL + ((ulong)index * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "forensic-snapshot-read-tests/1.0",
                },
                CancellationToken.None);
        }

        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("index/"), ListOptions.Default, CancellationToken.None))
        {
            await store.DeleteAsync(entry.Key, DeleteConditions.None, CancellationToken.None);
        }

        return (store, credential);
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(
        IObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue, ForensicTarget target)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        return await rebuilder.RebuildAsync(catalogue, target, CancellationToken.None);
    }

    private static string Findings(ForensicReport report) => string.Join("; ", report.Findings.Select(finding => finding.Detail));

    /// <summary>
    /// Every read of a snapshot object, in the order asked for, holding each
    /// for <c>hold</c> and counting how many are held at once.
    /// </summary>
    private sealed class SnapshotWatch(IObjectStore inner, TimeSpan hold = default) : IObjectStore
    {
        private readonly ConcurrentQueue<ObjectKey> _read = new();
        private int _held;
        private int _peakHeld;

        public IReadOnlyList<ObjectKey> Read => [.. _read];

        public int PeakHeld => Volatile.Read(ref _peakHeld);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("snapshots/", StringComparison.Ordinal))
            {
                _read.Enqueue(key);
                var held = Interlocked.Increment(ref _held);
                try
                {
                    int peak;
                    while (held > (peak = Volatile.Read(ref _peakHeld))
                        && Interlocked.CompareExchange(ref _peakHeld, held, peak) != peak)
                    {
                    }

                    if (hold > TimeSpan.Zero)
                    {
                        await Task.Delay(hold, cancellationToken);
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _held);
                }
            }

            return await inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
