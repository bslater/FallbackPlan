using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using FallbackPlan.Filesystem;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using Counting = FallbackPlan.TestSupport.CountingObjectStore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A backup publishes where it put what it made (specification 06 §10,
/// ADR-0240), for NFR-PERF-015: for every data object it created, the data
/// blob it wrote that object into and that blob's length, in parts of at
/// most <see cref="PlacementHint.MaxPlacements"/>, before the snapshot
/// record. An incremental names only the objects it created, so what a
/// backup writes still follows what changed (NFR-PERF-005), and a part
/// costs a backup one request, which NFR-PERF-008's budget holds
/// (<c>UploadBudgetTests</c>). The hint is advisory: a store that refuses it
/// costs the backup nothing.
/// </summary>
[TestClass]
public sealed class PlacementHintTests : ArchiveTestHarness
{
    private const ulong FirstCapture = 1_722_600_000_000;

    private static byte[] SnapshotId(byte seed) => [.. Enumerable.Repeat(seed, 16)];

    private readonly List<CatalogueDb> _catalogues = [];

    /// <summary>An orchestrator over a catalogue of its own, so a second backup knows what the first stored.</summary>
    private PublicationOrchestrator CreateOrchestrator(IObjectStore store, RepositoryKeySet keys, RepositoryWriteCredential credential)
    {
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"catalogue-{_catalogues.Count}.db"), Repo);
        _catalogues.Add(catalogue);
        return new(
            SmallBlobPolicy,
            Repo,
            Writer,
            KeyGeneration.Zero,
            keys,
            credential,
            store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane,
            observer: null,
            catalogue);
    }

    [TestCleanup]
    public void CloseCatalogues()
    {
        foreach (var catalogue in _catalogues)
        {
            catalogue.Dispose();
        }
    }

    private static SnapshotJob Job(FakeFileSystemSource source, byte snapshotSeed, ulong now = FirstCapture, byte? prior = null) => new()
    {
        Source = source,
        Roots = [new ScanRoot("/")],
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = SnapshotId(snapshotSeed),
        PriorSnapshotId = prior is { } seed ? SnapshotId(seed) : null,
        NowUnixMilliseconds = now,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "placement-hint-tests/1.0",
    };

    private static byte[] Incompressible(int seed, int length)
    {
        var content = new byte[length];
        new Random(seed).NextBytes(content);
        return content;
    }

    /// <summary>Six files of 200 KB: several data blobs at the small profile.</summary>
    private static FakeFileSystemSource SourceOf(int seed = 0)
    {
        var source = new FakeFileSystemSource();
        for (var index = 0; index < 6; index++)
        {
            source.AddFile($"docs/file-{index}.bin", Incompressible(seed + index, 200_000), fileId: (ulong)(7_000 + index));
        }

        return source;
    }

    [TestMethod]
    public async Task ABackup_PlacesEveryDataObjectItCreated_InTheBlobThatHoldsIt()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        await CreateOrchestrator(store, keys, credential).PublishAsync(Job(SourceOf(), 0xA1), CancellationToken.None);

        var key = Assert.ContainsSingle(await KeysUnderAsync(store, "hints/placement/"));
        Assert.AreEqual(MetadataStoreKeys.PlacementHint(SnapshotId(0xA1), part: 0).Value, key);

        var hint = await ReadHintAsync(store, keys, key);
        Assert.IsTrue(SnapshotId(0xA1).AsSpan().SequenceEqual(hint.PublicationId.Span));
        Assert.AreEqual(0u, hint.Part);

        // Every record of every data blob, with the blob that holds it and
        // its length, and nothing of the metadata blobs.
        var placed = await DataPlacementsAsync(store, keys);
        Assert.IsGreaterThan(1, placed.Select(placement => placement.Blob).Distinct().Count(), "the fixture's premise: several data blobs");
        CollectionAssert.AreEquivalent(placed, hint.Placements.ToList());
    }

    [TestMethod]
    public async Task ABackup_PutsItsHint_BeforeItsSnapshotRecord()
    {
        var counting = new Counting(CreateStore());
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        await CreateOrchestrator(counting, keys, credential).PublishAsync(Job(SourceOf(), 0xA2), CancellationToken.None);

        // A snapshot that can be found has its hint already there.
        var puts = counting.PutKeys;
        var hint = puts.ToList().FindIndex(key => key.StartsWith("hints/placement/", StringComparison.Ordinal));
        var snapshot = puts.ToList().FindIndex(key => key.StartsWith("snapshots/", StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, hint, "no hint was put");
        Assert.IsLessThan(snapshot, hint);
        Assert.IsGreaterThan(
            puts.ToList().FindLastIndex(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)),
            hint,
            "the hint names blobs that are already durable");
    }

    [TestMethod]
    public async Task AnIncremental_PlacesOnlyTheDataObjectsItCreated()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var orchestrator = CreateOrchestrator(store, keys, credential);
        var source = SourceOf();

        await orchestrator.PublishAsync(Job(source, 0xB1), CancellationToken.None);
        var before = await DataPlacementsAsync(store, keys);

        source.AddFile("docs/file-2.bin", Incompressible(900, 200_000), fileId: 7_002).Metadata =
            EntryMetadata.Empty with { ModifiedAt = FirstCapture + 1 };
        await orchestrator.PublishAsync(Job(source, 0xB2, now: FirstCapture + 1, prior: 0xB1), CancellationToken.None);

        var created = (await DataPlacementsAsync(store, keys)).Except(before).ToList();
        Assert.IsNotEmpty(created, "the fixture's premise: the changed file made new data objects");
        var hint = await ReadHintAsync(store, keys, MetadataStoreKeys.PlacementHint(SnapshotId(0xB2), part: 0).Value);
        CollectionAssert.AreEquivalent(created, hint.Placements.ToList());
        Assert.HasCount(2, await KeysUnderAsync(store, "hints/placement/"));
    }

    [TestMethod]
    public async Task ABackupThatCreatesNoDataObject_WritesNoHint()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var orchestrator = CreateOrchestrator(store, keys, credential);
        var source = SourceOf();

        await orchestrator.PublishAsync(Job(source, 0xC1), CancellationToken.None);
        await orchestrator.PublishAsync(Job(source, 0xC2, now: FirstCapture + 1, prior: 0xC1), CancellationToken.None);

        // Nothing changed, so the second backup placed nothing: the first
        // backup's hint still names every object both snapshots hold.
        Assert.AreEqual(
            MetadataStoreKeys.PlacementHint(SnapshotId(0xC1), part: 0).Value,
            Assert.ContainsSingle(await KeysUnderAsync(store, "hints/placement/")));
    }

    [TestMethod]
    public async Task ASingleFileBackup_PlacesItsDataObjectsToo()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        await using var content = new MemoryStream(Incompressible(5, 700_000));
        await CreateOrchestrator(store, keys, credential).PublishAsync(
            new BackupJob(
                content,
                "report.bin"u8.ToArray(),
                Enumerable.Repeat((byte)0x22, 16).ToArray(),
                Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId(0xD1),
                FirstCapture, 3_600_000, 5, "placement-hint-tests/1.0"),
            CancellationToken.None);

        var hint = await ReadHintAsync(store, keys, MetadataStoreKeys.PlacementHint(SnapshotId(0xD1), part: 0).Value);
        CollectionAssert.AreEquivalent(await DataPlacementsAsync(store, keys), hint.Placements.ToList());
    }

    [TestMethod]
    public async Task MorePlacementsThanOnePartHolds_AreWrittenAsNumberedParts()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        await using var builder = new ManifestBuilder(
            Repo, Writer, KeyGeneration.Zero, keys, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "builder-sequence.txt"))),
            SpoolDirectory, SmallBlobPolicy.BlobWriteProfile, FormatVersions.SealedDataPlane);

        // A part fills partway through the second blob, so that blob is
        // named in both parts, each with the objects of its own.
        var first = Blob(0x01, length: 9_000, records: PlacementHint.MaxPlacements - 3, firstObject: 0);
        var second = Blob(0x02, length: 4_000, records: 8, firstObject: PlacementHint.MaxPlacements - 3);

        await builder.WritePlacementHintsAsync(SnapshotId(0xE1), [first, second], intentSequence: 1, CancellationToken.None);

        SequenceAssert.AreEqual(
            [MetadataStoreKeys.PlacementHint(SnapshotId(0xE1), 0).Value, MetadataStoreKeys.PlacementHint(SnapshotId(0xE1), 1).Value],
            await KeysUnderAsync(store, "hints/placement/"));
        var part0 = await ReadHintAsync(store, keys, MetadataStoreKeys.PlacementHint(SnapshotId(0xE1), 0).Value);
        var part1 = await ReadHintAsync(store, keys, MetadataStoreKeys.PlacementHint(SnapshotId(0xE1), 1).Value);
        Assert.AreEqual(0u, part0.Part);
        Assert.AreEqual(1u, part1.Part);
        Assert.HasCount(PlacementHint.MaxPlacements, part0.Placements);
        Assert.HasCount(5, part1.Placements);

        var expected = new[] { first, second }
            .SelectMany(blob => blob.RecordTable.Select(record => new Placement(record.ObjectId, new PlacedBlob(blob.BlobId, blob.Length))))
            .ToList();
        CollectionAssert.AreEquivalent(expected, part0.Placements.Concat(part1.Placements).ToList());
        Assert.IsTrue(part1.Placements.All(placement => placement.Blob.BlobId == second.BlobId));
    }

    [TestMethod]
    public async Task AHintTheStoreRefuses_CostsTheBackupNothing()
    {
        var store = new RefusingHintsStore(CreateStore());
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        var published = await CreateOrchestrator(store, keys, credential).PublishAsync(Job(SourceOf(), 0xF1), CancellationToken.None);

        Assert.IsTrue(store.Refused > 0, "the fixture's premise: the hint was offered and refused");
        Assert.IsEmpty(await KeysUnderAsync(store, "hints/placement/"));
        Assert.IsNotEmpty(await KeysUnderAsync(store, "snapshots/"), "the backup published its snapshot all the same");
        Assert.IsNotEmpty(published.ContentBlobs);
    }

    private static ArchivedBlob Blob(byte seed, long length, int records, int firstObject)
    {
        var blobId = BlobId.FromBytes([.. Enumerable.Repeat(seed, BlobId.Size)]);
        var table = Enumerable.Range(firstObject, records)
            .Select(index => new RecordTableEntry(
                ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(index))),
                (uint)(index - firstObject), 0, 1, 1, 0, 0, ObjectType.SegmentRecord))
            .ToList();
        return new ArchivedBlob(
            blobId, StoreBlobKey.FromBytes(new byte[StoreBlobKey.Size]), ObjectKey.Parse("blobs/data/aaaa/unused"),
            [], [], records, length, table);
    }

    private static async Task<List<string>> KeysUnderAsync(IObjectStore store, string prefix)
    {
        var found = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            found.Add(entry.Key.Value);
        }

        return found;
    }

    private static async Task<PlacementHint> ReadHintAsync(LocalFileSystemObjectStore store, RepositoryKeySet keys, string key)
    {
        byte[] bytes;
        using (var read = await store.OpenReadAsync(ObjectKey.Parse(key), range: null, CancellationToken.None))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome, key);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer);
            bytes = buffer.ToArray();
        }

        var record = StandaloneRecordFraming.Parse(bytes);
        Assert.AreEqual(ObjectType.PlacementHint, record.Header.ObjectType);
        var metadataKey = keys.DeriveClassKey(BlobClass.Metadata, record.KeyGeneration);
        try
        {
            Assert.IsTrue(StandaloneRecordCipher.TryOpen(record, Repo, metadataKey, out var plaintext));
            return PlacementHintCodec.Decode(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
        }
    }

    /// <summary>Every record of every data blob in the store, as the blob's own footer places it.</summary>
    private static async Task<List<Placement>> DataPlacementsAsync(LocalFileSystemObjectStore store, RepositoryKeySet keys)
    {
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var placed = new List<Placement>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            var blob = new PlacedBlob(reader.Envelope.BlobId, entry.Length);
            placed.AddRange(reader.RecordTable.Select(record => new Placement(record.ObjectId, blob)));
        }

        return placed;
    }

    /// <summary>A store that faults every put of a placement hint, and takes everything else.</summary>
    private sealed class RefusingHintsStore(IObjectStore inner) : IObjectStore
    {
        private int _refused;

        public int Refused => _refused;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("hints/placement/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _refused);
                throw new IOException("the store would not take it");
            }

            return inner.PutAsync(key, openContent, conditions, cancellationToken);
        }

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
