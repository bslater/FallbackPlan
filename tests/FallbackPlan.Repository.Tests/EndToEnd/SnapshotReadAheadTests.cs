using System.Collections.Concurrent;
using FallbackPlan.Agent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A catalogue projection and a publication survey each read eight snapshots
/// at a time, as a full load opens its blobs (ADR-0242 Amendment 2), and take
/// each in the order the store lists it: the projection still records every
/// snapshot and its findings in that order (FR-MAN-002), and the survey still
/// names the first listed of two snapshots with the highest counter.
/// </summary>
/// <remarks>
/// Both run over a destination's store: the survey for each archive
/// discovery finds there and for an adoption, the projection when a
/// catalogue is rebuilt over a replica for a restore source, a heal or an
/// adoption. Each listed the snapshots and read one, one round trip apiece,
/// before asking for the next. The round trip these tests put in front of the
/// store is the destination's.
/// </remarks>
[TestClass]
public sealed class SnapshotReadAheadTests : ArchiveTestHarness
{
    private const int Snapshots = 10;

    [TestMethod]
    public async Task AProjection_ReadsEightSnapshotsAtOnce_AndProjectsEveryOne()
    {
        var store = await PublishAsync();
        var watched = new SnapshotWatch(store, _ => TimeSpan.FromMilliseconds(100));
        using var catalogue = Open("projected");

        var report = await ProjectAsync(store, watched, catalogue);

        Assert.AreEqual(8, watched.PeakHeld);
        Assert.AreEqual(Snapshots, report.Snapshots);
        Assert.HasCount(Snapshots, catalogue.EnumerateSnapshots());
    }

    [TestMethod]
    public async Task AProjection_RecordsWhatItCannotOpen_InListingOrder_ThoughTheFirstListedIsReadLast()
    {
        var store = await PublishAsync();
        var listed = await ListedSnapshotsAsync(store);
        Tamper(listed[0]);
        Tamper(listed[1]);

        // The first listed snapshot is held until the rest have been read.
        var watched = new SnapshotWatch(store, key => key == listed[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero);
        using var catalogue = Open("tampered");

        var report = await ProjectAsync(store, watched, catalogue);

        Assert.AreEqual(Snapshots - 2, report.Snapshots);
        var findings = catalogue.Findings();
        Assert.HasCount(2, findings);
        Assert.Contains(listed[0].Value, findings[0].Detail, StringComparison.Ordinal);
        Assert.Contains(listed[1].Value, findings[1].Detail, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASurvey_ReadsEightSnapshotsAtOnce_AndFindsTheNewest()
    {
        var store = await PublishAsync();
        var newest = await NewestBySurveyOneAtATimeAsync(store);
        var watched = new SnapshotWatch(store, _ => TimeSpan.FromMilliseconds(100));

        var survey = await FanOut.PublicationSurveyAsync(watched, CancellationToken.None);

        Assert.AreEqual(8, watched.PeakHeld);
        Assert.AreEqual(Snapshots, survey.SnapshotObjects);
        Assert.AreEqual(newest.Sequence, survey.Sequence);
        Assert.AreEqual(newest.Key, survey.NewestSnapshotKey);
    }

    [TestMethod]
    public async Task ASurvey_NamesTheFirstListedOfTwoWithTheHighestCounter_ThoughItIsReadLast()
    {
        var store = await PublishAsync();
        var newest = await NewestBySurveyOneAtATimeAsync(store);

        // A copy of the newest snapshot under the key listed next carries the
        // same counter. The survey names the first listed of the two, as it
        // did reading one at a time, though that one is read last.
        var copy = Repository.Packing.MetadataStoreKeys.Snapshot(Device, Set, Enumerable.Repeat((byte)0x11, 16).ToArray());
        File.Copy(Path.Combine(StoreRoot, newest.Key), Path.Combine(StoreRoot, copy.Value));
        var listed = await ListedSnapshotsAsync(store);
        CollectionAssert.AreEqual(new[] { newest.Key, copy.Value }, listed.Take(2).Select(key => key.Value).ToArray());

        var watched = new SnapshotWatch(store, key => key == listed[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero);
        var survey = await FanOut.PublicationSurveyAsync(watched, CancellationToken.None);

        Assert.AreEqual(Snapshots + 1, survey.SnapshotObjects);
        Assert.AreEqual(newest.Sequence, survey.Sequence);
        Assert.AreEqual(newest.Key, survey.NewestSnapshotKey);
    }

    private static readonly byte[] Device = Enumerable.Repeat((byte)0x2A, 16).ToArray();
    private static readonly byte[] Set = Enumerable.Repeat((byte)0x3B, 16).ToArray();

    /// <summary>
    /// Publishes <see cref="Snapshots"/> snapshots of one small file each,
    /// the newest filed under the key the store lists first.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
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
                    SnapshotId = Enumerable.Repeat((byte)(index == Snapshots - 1 ? 0x10 : 0x70 + index), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_700_000_000UL + ((ulong)index * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "snapshot-read-ahead-tests/1.0",
                },
                CancellationToken.None);
        }

        return store;
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    /// <summary>
    /// Projects every snapshot <paramref name="watched"/> lists through a
    /// reader loaded from <paramref name="store"/>.
    /// </summary>
    private static async Task<CatalogueProjector.ProjectionReport> ProjectAsync(
        LocalFileSystemObjectStore store, IObjectStore watched, CatalogueDb catalogue)
    {
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        return await CatalogueProjector.ProjectAsync(catalogue, reader, watched, Repo, keys, credential, CancellationToken.None);
    }

    private static async Task<List<ObjectKey>> ListedSnapshotsAsync(LocalFileSystemObjectStore store)
    {
        var listed = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, CancellationToken.None))
        {
            listed.Add(entry.Key);
        }

        return listed;
    }

    /// <summary>
    /// The highest counter among the snapshots, and the first listed key
    /// carrying it, read one at a time.
    /// </summary>
    private static async Task<(ulong Sequence, string Key)> NewestBySurveyOneAtATimeAsync(LocalFileSystemObjectStore store)
    {
        var highest = 0UL;
        string? newest = null;
        foreach (var key in await ListedSnapshotsAsync(store))
        {
            using var read = await store.OpenReadAsync(key, range: null, CancellationToken.None);
            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory);
            var counter = Repository.Format.Records.StandaloneRecordFraming.Parse(memory.ToArray()).Counter;
            if (newest is null || counter > highest)
            {
                highest = counter;
                newest = key.Value;
            }
        }

        return (highest, newest!);
    }

    /// <summary>Flips the last byte of a snapshot object, so it frames but does not authenticate.</summary>
    private void Tamper(ObjectKey key)
    {
        var path = Path.Combine(StoreRoot, key.Value);
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// Every read of a snapshot object, holding each for what
    /// <c>hold</c> gives its key and counting how many are held at once.
    /// </summary>
    private sealed class SnapshotWatch(IObjectStore inner, Func<ObjectKey, TimeSpan> hold) : IObjectStore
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

                    if (hold(key) is { } wait && wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, cancellationToken);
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
