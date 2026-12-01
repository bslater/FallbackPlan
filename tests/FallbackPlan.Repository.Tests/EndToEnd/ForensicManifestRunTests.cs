using System.Collections.Concurrent;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic walk reads a folder's file manifests in runs (FR-MAN-009,
/// NFR-PERF-012, NFR-PERF-001; ADR-0210). It read each manifest with a
/// ranged read of its own, one after another, so a walk cost a read for
/// every version it recorded, which through an object store is a round trip
/// each. It now reads the manifests of a folder's files that sit together in
/// a blob in one read, bounded by a window and a gap, and holds one such
/// read at a time.
/// </summary>
/// <remarks>
/// A bigger read changes where a record's bytes come from and nothing about
/// how they are checked, so a damaged manifest in a run is a finding against
/// it alone, a run the store will not serve leaves each manifest to be read
/// alone, a run is not read from once the walk has moved to another blob,
/// and a walk confined to a path reads only the manifests it would have
/// read one at a time.
/// </remarks>
[TestClass]
public sealed class ForensicManifestRunTests : ArchiveTestHarness
{
    private const int Files = 200;

    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5a, 16)];
    private static readonly byte[] SecondSnapshotId = [.. Enumerable.Repeat((byte)0x5b, 16)];

    [TestMethod]
    public async Task AFoldersFileManifests_AreReadInRunsRatherThanOneAtATime()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store);
        using var catalogue = Open("runs");

        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything());

        // One at a time, the walk read the root, the folder and then each of
        // its two hundred files' manifests: 202 reads. A read covering many
        // of the folder's manifests is what a run is, and each manifest is
        // still read once.
        Assert.IsTrue(report.TargetSatisfied);
        var reads = RecordReads(watched, records);
        Assert.IsLessThan(10, reads.Count, $"{reads.Count} record reads in the walk");
        Assert.IsGreaterThan(Files / 2, reads.Max(read => Covered(read, records).Count));
        Assert.AreEqual(Files, reads.Sum(read => Covered(read, records).Count));
        AssertEachFileRecorded(catalogue, damaged: null);
    }

    [TestMethod]
    public async Task ARunTheStoreWillNotServe_LeavesEachManifestToBeReadAlone()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store) { RefuseRunsOf = records };
        using var catalogue = Open("refused");

        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything());

        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        AssertEachFileRecorded(catalogue, damaged: null);
    }

    [TestMethod]
    public async Task ARunHoldsNoMoreThanItsWindow()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store);
        using var catalogue = Open("window");

        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything(), runBytes: 4_096);

        // Two hundred manifests of a few hundred bytes are several windows
        // of four kibibytes, so the folder takes several runs and none is
        // larger than the window. The folder's own tree is one record larger
        // than that, read alone, as a record over the window always is.
        Assert.IsTrue(report.TargetSatisfied);
        var runs = RecordReads(watched, records).Where(read => Covered(read, records).Count > 1).ToList();
        Assert.IsGreaterThan(Files / 50, runs.Count);
        Assert.IsLessThanOrEqualTo(4_096L, runs.Max(read => read.Length));
        AssertEachFileRecorded(catalogue, damaged: null);
    }

    [TestMethod]
    public async Task ADamagedManifestInARun_IsAFindingAgainstItAlone()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);

        // The middle one of the folder's manifests, by where it sits, so the
        // run that reads it reads manifests on either side of it.
        var manifests = records.Where(record => record.Type == ObjectType.FileVersionManifest)
            .OrderBy(record => record.Key, StringComparer.Ordinal).ThenBy(record => record.Offset).ToList();
        var damaged = manifests[manifests.Count / 2];
        var path = Path.Combine(StoreRoot, damaged.Key.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[damaged.Offset + RecordHeader.Length + RecordNonce.AesGcmLength] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes);

        var watched = new WalkWatch(store);
        using var catalogue = Open("damaged");
        var report = await RebuildAsync(watched, credential, catalogue, new ForensicTarget.Everything());

        var finding = Assert.ContainsSingle(report.Findings);
        Assert.AreEqual(DamageKind.MissingIndexObject, finding.Kind);
        Assert.Contains(damaged.ObjectId.ToString(), finding.Detail, StringComparison.Ordinal);
        AssertEachFileRecorded(catalogue, damaged.ObjectId);
    }

    [TestMethod]
    public async Task ASecondSnapshotsManifests_AreReadFromTheirOwnBlob()
    {
        // Every file changed, so the second snapshot's manifests are in a
        // blob of its own publication's, laid out as the first's were: at
        // offsets a run held over the first's covers.
        var store = await PublishWithoutTheIndexAsync(snapshots: 2);
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        Assert.HasCount(2, records.Where(record => record.Type == ObjectType.FileVersionManifest).Select(record => record.Key).Distinct());
        using var catalogue = Open("second");

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything());

        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        AssertEachFileRecorded(catalogue, damaged: null);
        AssertEachFileRecorded(catalogue, damaged: null, SecondSnapshotId);
    }

    [TestMethod]
    public async Task AWalkConfinedToAPath_ReadsNoManifestBesideItsOwn()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store);
        using var catalogue = Open("path");

        var report = await RebuildAsync(
            watched, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "flat/f100.bin"));

        // Its own manifest may be read more than once, as finding the path
        // and then walking to it; no other is read at all.
        Assert.IsTrue(report.TargetSatisfied);
        var own = catalogue.LookupPath(SnapshotId, "flat/f100.bin");
        Assert.AreEqual(4UL, own?.LogicalLength);
        var read = RecordReads(watched, records).SelectMany(read => Covered(read, records))
            .Select(record => record.ObjectId).Distinct().ToList();
        Assert.AreEqual(own!.ObjectId, Assert.ContainsSingle(read));
    }

    private static void AssertEachFileRecorded(CatalogueDb catalogue, ObjectId? damaged, byte[]? snapshotId = null)
    {
        for (var file = 0; file < Files; file++)
        {
            var entry = catalogue.LookupPath(snapshotId ?? SnapshotId, string.Create(CultureInfo.InvariantCulture, $"flat/f{file:D3}.bin"));
            Assert.IsNotNull(entry);
            Assert.AreEqual(entry.ObjectId == damaged ? null : 4UL, entry.LogicalLength, entry.Path);
        }
    }

    /// <summary>
    /// The walk's reads of records, a run's among them: those that start
    /// where a record does. Opening a blob's footer reads its envelope and its
    /// footer, which no record starts in.
    /// </summary>
    private static List<(string Key, long Offset, long Length)> RecordReads(WalkWatch watched, IReadOnlyList<Record> records)
    {
        var starts = records.Select(record => (record.Key, record.Offset)).ToHashSet();
        return [.. watched.Reads.Where(read => starts.Contains((read.Key, read.Offset)))];
    }

    /// <summary>The file manifests that begin inside <paramref name="read"/>.</summary>
    private static List<Record> Covered((string Key, long Offset, long Length) read, IReadOnlyList<Record> records) =>
        [.. records.Where(record =>
            record.Type == ObjectType.FileVersionManifest &&
            record.Key == read.Key &&
            record.Offset >= read.Offset &&
            record.Offset < read.Offset + read.Length)];

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(
        IObjectStore store,
        RepositoryWriteCredential credential,
        CatalogueDb catalogue,
        ForensicTarget target,
        int? runBytes = null)
    {
        using var rebuilder = runBytes is { } window
            ? new ForensicRebuilder(store, Repo, credential) { ManifestRunBytes = window }
            : new ForensicRebuilder(store, Repo, credential);
        return await rebuilder.RebuildAsync(catalogue, target, CancellationToken.None);
    }

    private sealed record Record(string Key, long Offset, ObjectType Type, ObjectId ObjectId);

    /// <summary>Every metadata record: which blob, where it starts, what it is.</summary>
    private static async Task<IReadOnlyList<Record>> RecordsAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        List<Record> records = [];
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            records.AddRange(reader.RecordTable.Select(record =>
                new Record(entry.Key.ToString(), (long)record.PhysicalOffset, record.ObjectType, record.ObjectId)));
        }

        return records;
    }

    /// <summary>
    /// Publishes a folder of two hundred files, and with a second snapshot
    /// the same folder with every file changed; then deletes every index
    /// object.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishWithoutTheIndexAsync(int snapshots = 1)
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        foreach (var (snapshot, snapshotId) in new[] { SnapshotId, SecondSnapshotId }.Take(snapshots).Select((id, index) => (index, id)))
        {
            var source = new FakeFileSystemSource();
            for (var file = 0; file < Files; file++)
            {
                source.AddFile(
                    string.Create(CultureInfo.InvariantCulture, $"flat/f{file:D3}.bin"), BitConverter.GetBytes(file + (snapshot * Files)));
            }

            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = snapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000 + (ulong)snapshot,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "forensic-manifest-run-tests/1.0",
                },
                CancellationToken.None);
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return store;
    }

    /// <summary>
    /// Passes everything through, and notes each ranged read of a metadata
    /// blob the walk makes: after the snapshots are listed and before the
    /// data blobs are. Told to, it fails each of those that would cover more
    /// than one file manifest, as a store failing a read would.
    /// </summary>
    private sealed class WalkWatch(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<(string Key, long Offset, long Length)> _reads = new();
        private int _phase;

        public IReadOnlyList<Record>? RefuseRunsOf { get; init; }

        public List<(string Key, long Offset, long Length)> Reads => [.. _reads];

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.ToString();
            if (Volatile.Read(ref _phase) == 1 && range is { } at && name.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                if (RefuseRunsOf is { } records && Covered((name, at.Offset, at.Length), records).Count > 1)
                {
                    throw new IOException("the store would not serve a run");
                }

                _reads.Enqueue((name, at.Offset, at.Length));
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            if (prefix.Value == "snapshots/")
            {
                Volatile.Write(ref _phase, 1);
            }
            else if (prefix.Value == "blobs/data/")
            {
                Volatile.Write(ref _phase, 2);
            }

            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
