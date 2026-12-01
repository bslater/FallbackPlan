using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Local;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic scan reads blob footers several at a time and applies them one
/// at a time, in listing order (NFR-PERF-015, NFR-PERF-012, FR-MAN-009;
/// architecture 02 §8.2: scanning must be parallel and bounded).
/// </summary>
/// <remarks>
/// <para>
/// Each footer is a round trip or three to its store. Read one after another,
/// a scan of an object store's data blobs waits out every round trip in turn,
/// which at scale M is tens of thousands of them before the first file can be
/// restored. Read several at once, the scan waits about as long as the
/// slowest of each batch.
/// </para>
/// <para>
/// What the scan records must not depend on how many it reads at once. Its
/// catalogue is one connection, so footers are applied in the order the store
/// lists them, as they were when one was read at a time. A targeted scan
/// still stops at the blob that satisfies it; the footers it had already
/// asked for beyond that are read and dropped, never applied.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicScanWidthTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5C, 16)];

    [TestMethod]
    public async Task AScan_HasSeveralFootersInFlight_AndNeverMoreThanItsBound()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new OverlapObjectStore(store, TimeSpan.FromMilliseconds(15));
        using var catalogue = Open("bounded");

        using var rebuilder = new ForensicRebuilder(watched, Repo, credential) { FootersInFlight = 4 };
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        Assert.IsGreaterThan(8, report.DataBlobsScanned, "the scenario needs enough data blobs for a batch to overlap");
        Assert.IsGreaterThan(1, watched.PeakBlobsInFlight, "footers are read one after another");
        Assert.IsLessThanOrEqualTo(4, watched.PeakBlobsInFlight, "more footers were in flight than the scan's bound");
    }

    [TestMethod]
    public async Task OneFooterInFlight_ReadsThemOneAfterAnother()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var watched = new OverlapObjectStore(store, TimeSpan.FromMilliseconds(5));
        using var catalogue = Open("one");

        using var rebuilder = new ForensicRebuilder(watched, Repo, credential) { FootersInFlight = 1 };
        _ = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.AreEqual(1, watched.PeakBlobsInFlight);
    }

    [TestMethod]
    public async Task AScanReadingSeveralAtOnce_RecordsWhatOneAtATimeRecords()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;

        var (one, oneCatalogue) = await RebuildAsync(store, credential, width: 1, "width-1");
        var (eight, eightCatalogue) = await RebuildAsync(store, credential, width: 8, "width-8");
        using var _one = oneCatalogue;
        using var _eight = eightCatalogue;

        Assert.AreEqual(one.MetadataBlobsScanned, eight.MetadataBlobsScanned);
        Assert.AreEqual(one.DataBlobsScanned, eight.DataBlobsScanned);
        Assert.AreEqual(one.RecordsIndexed, eight.RecordsIndexed);
        SequenceAssert.AreEqual(one.Findings.Select(finding => finding.Detail), eight.Findings.Select(finding => finding.Detail));

        foreach (var objectId in await EveryRecordAsync(store))
        {
            Assert.AreEqual(
                oneCatalogue.ResolveLocation(objectId)?.BlobId,
                eightCatalogue.ResolveLocation(objectId)?.BlobId,
                $"{objectId} is located differently");
        }

        var listedOne = oneCatalogue.ListDirectory(SnapshotId, string.Empty).Select(entry => entry.Path).ToList();
        SequenceAssert.AreEqual(listedOne, eightCatalogue.ListDirectory(SnapshotId, string.Empty).Select(entry => entry.Path));
        Assert.IsNotEmpty(listedOne);
    }

    [TestMethod]
    public async Task ATargetedScan_StopsAtTheBlobThatSatisfiesIt_ReadingNoMoreThanItsBoundAhead()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var target = await FirstDataRecordInListingOrderAsync(store);
        var watched = new OverlapObjectStore(store, TimeSpan.Zero);
        using var catalogue = Open("targeted");

        using var rebuilder = new ForensicRebuilder(watched, Repo, credential) { FootersInFlight = 4 };
        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(1, report.DataBlobsScanned, "only the blob that satisfied the target is applied");
        Assert.IsNotNull(catalogue.ResolveLocation(target));
        Assert.IsLessThanOrEqualTo(4, watched.DataBlobsRead, "footers read beyond the bound the scan keeps ahead");
    }

    [TestMethod]
    public void AScan_KeepsEightFootersInFlight_UnlessToldOtherwise_AndRefusesFewerThanOne()
    {
        using var credential = CreateCredential();
        using var rebuilder = new ForensicRebuilder(CreateStore(), Repo, credential);

        Assert.AreEqual(8, rebuilder.FootersInFlight);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ForensicRebuilder(CreateStore(), Repo, credential) { FootersInFlight = 0 });
    }

    /// <summary>
    /// Publishes a 3 MiB file of incompressible bytes, which small blobs cut
    /// into a dozen data blobs, and a small one beside it; then deletes every
    /// index object.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync()
    {
        var bytes = new byte[3 * 1024 * 1024];
        new Random(20261201).NextBytes(bytes);
        var source = new FakeFileSystemSource();
        source.AddFile("big.bin", bytes);
        source.AddFile("small.bin", [1, 2, 3]);

        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-width-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private async Task<(ForensicReport Report, CatalogueDb Catalogue)> RebuildAsync(
        LocalFileSystemObjectStore store, RepositoryWriteCredential credential, int width, string name)
    {
        var catalogue = Open(name);
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = width };
        return (await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None), catalogue);
    }

    /// <summary>Every record every blob holds, read from the footers directly.</summary>
    private static async Task<List<ObjectId>> EveryRecordAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var records = new List<ObjectId>();
        foreach (var prefix in new[] { "blobs/meta/", "blobs/data/" })
        {
            await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
            {
                using var reader = await BlobReader.OpenAsync(
                    store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
                records.AddRange(reader.RecordTable.Select(record => record.ObjectId));
            }
        }

        return records;
    }

    /// <summary>A record of the first data blob the scan lists.</summary>
    private static async Task<ObjectId> FirstDataRecordInListingOrderAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            return reader.RecordTable[0].ObjectId;
        }

        throw new InvalidOperationException("no data blob was listed");
    }

    private static string Findings(ForensicReport report) => string.Join("; ", report.Findings.Select(finding => finding.Detail));

    /// <summary>
    /// Holds each read of a blob a moment, so that reads the scan asks for
    /// together are seen together, and counts how many blobs were being read
    /// at once at most, and how many data blobs were read at all.
    /// </summary>
    private sealed class OverlapObjectStore(IObjectStore inner, TimeSpan hold) : IObjectStore
    {
        private readonly ConcurrentDictionary<string, int> _reading = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _dataBlobsRead = new(StringComparer.Ordinal);
        private int _peak;

        public int PeakBlobsInFlight => Volatile.Read(ref _peak);

        public int DataBlobsRead => _dataBlobsRead.Count;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.ToString();
            if (!name.StartsWith("blobs/", StringComparison.Ordinal))
            {
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }

            if (name.StartsWith("blobs/data/", StringComparison.Ordinal))
            {
                _dataBlobsRead.TryAdd(name, true);
            }

            if (_reading.AddOrUpdate(name, 1, (_, count) => count + 1) == 1)
            {
                var now = _reading.Count(pair => pair.Value > 0);
                int seen;
                do
                {
                    seen = Volatile.Read(ref _peak);
                }
                while (now > seen && Interlocked.CompareExchange(ref _peak, now, seen) != seen);
            }

            try
            {
                if (hold > TimeSpan.Zero)
                {
                    await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
                }

                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _reading.AddOrUpdate(name, 0, (_, count) => count - 1);
            }
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
