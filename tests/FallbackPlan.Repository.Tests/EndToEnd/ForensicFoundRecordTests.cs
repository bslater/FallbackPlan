using System.Collections.Concurrent;
using System.Globalization;
using FallbackPlan.Domain;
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
/// A forensic walk reads each metadata record from where the scan found it
/// (FR-MAN-009, NFR-PERF-012, NFR-PERF-001; ADR-0214). It read a record by
/// opening its blob's footer, three reads and the decoding of a table that
/// can hold 65 536 entries, and held one blob's at a time. A folder of a set
/// that changes a few files between backups names its other files' versions
/// in the blobs of the snapshots that wrote them, so the walk opened a
/// footer again each time it moved between them. The scan now keeps where
/// each record is and each blob's envelope, and the walk reads a folder's
/// manifests a blob at a time.
/// </summary>
/// <remarks>
/// The repository here is a folder of two hundred files backed up three
/// times, each backup incremental against the one before and changing a
/// twentieth of the files, so the third snapshot's folder names versions in
/// the blobs of all three.
/// </remarks>
[TestClass]
public sealed class ForensicFoundRecordTests : ArchiveTestHarness
{
    private const int Files = 200;

    private static readonly byte[][] Snapshots =
    [
        [.. Enumerable.Repeat((byte)0x61, 16)],
        [.. Enumerable.Repeat((byte)0x62, 16)],
        [.. Enumerable.Repeat((byte)0x63, 16)],
    ];

    [TestMethod]
    public async Task AWalk_ReadsNothingOfAMetadataBlobButItsRecords()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store);
        using var catalogue = Open("records");

        var report = await RebuildAsync(watched, credential, catalogue);

        // No envelope, no locator and no footer: a read the walk makes of a
        // metadata blob starts where a record does, and it asks the store
        // nothing about the blob first.
        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        var starts = records.Select(record => (record.Key, record.Offset)).ToHashSet();
        var other = watched.Reads.Where(read => !starts.Contains((read.Key, read.Offset))).ToList();
        Assert.IsEmpty(other, string.Join("; ", other.Select(read => $"{read.Key} at {read.Offset} for {read.Length}")));
        Assert.AreEqual(0, watched.MetadataAsked);
        AssertEachFileRecorded(catalogue);
    }

    [TestMethod]
    public async Task AFoldersManifests_AreReadInARunForEachBlobTheyLieIn()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);
        var watched = new WalkWatch(store);
        using var catalogue = Open("runs");

        var report = await RebuildAsync(watched, credential, catalogue);

        // Read in the order the folder names them, its files moved the walk
        // from one blob to another and back at each changed file. Read a
        // blob at a time, each snapshot's folder costs at most a read for
        // each blob its files' manifests lie in, which is three for the
        // third, and fewer where the run the walk holds from the folder
        // before covers them; and each blob is read at least once.
        Assert.IsTrue(report.TargetSatisfied);
        var blobOf = new Dictionary<ObjectId, string>();
        foreach (var record in records)
        {
            blobOf.TryAdd(record.ObjectId, record.Key);
        }

        var perFolder = Snapshots.Select(snapshot => Enumerable.Range(0, Files)
            .Select(file => blobOf[catalogue.LookupPath(snapshot, PathOf(file))!.ObjectId]).Distinct().Count()).ToList();
        Assert.AreEqual(3, perFolder[^1]);
        var reads = watched.Reads.Where(read => Covered(read, records).Count > 0).ToList();
        Assert.IsLessThanOrEqualTo(perFolder.Sum(), reads.Count, string.Join(", ", perFolder));
        Assert.IsGreaterThanOrEqualTo(perFolder[^1], reads.Count);
        AssertEachFileRecorded(catalogue);
    }

    [TestMethod]
    public async Task EachBlobTheWalkReads_IsFramedOnce_WhileTheFramingsHeldCoverThem()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var watched = new WalkWatch(store);
        using var catalogue = Open("framed");
        using var rebuilder = new ForensicRebuilder(watched, Repo, credential);

        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(16, rebuilder.FramingsHeld);
        Assert.AreEqual((long)watched.Reads.Select(read => read.Key).Distinct().Count(), rebuilder.FramingsOpened);

        // Once the walk ends it holds none.
        Assert.AreEqual(0, rebuilder.FramingsInHand);
    }

    [TestMethod]
    public async Task FewerFramingsHeldThanBlobs_LetEachGoAsTheWalkMovesOn_AndReadWhatTheyWould()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var watched = new WalkWatch(store);
        using var catalogue = Open("one-framing");
        using var rebuilder = new ForensicRebuilder(watched, Repo, credential) { FramingsHeld = 1 };

        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        // Which blobs it frames again depends on the order the walk meets
        // them; HeldFramingsTests holds that order. Here, each framing let go
        // of as the walk moves on leaves nothing it reads unread.
        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        Assert.IsGreaterThanOrEqualTo((long)watched.Reads.Select(read => read.Key).Distinct().Count(), rebuilder.FramingsOpened);
        Assert.AreEqual(0, rebuilder.FramingsInHand);
        AssertEachFileRecorded(catalogue);
    }

    [TestMethod]
    public async Task EachVersion_IsReadOnce_HoweverManyFoldersNameIt()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        using var catalogue = Open("once");
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);

        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        // Three folders of two hundred files name 220 versions: the first
        // snapshot's two hundred and the twenty the later two rewrote. Each
        // is read and recorded once, where each folder read all it named.
        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        Assert.AreEqual(220L, rebuilder.VersionsRead);
        AssertEachFileRecorded(catalogue);
    }

    [TestMethod]
    public async Task AResumedWalk_ReadsNoVersionTheWalkBeforeTheCutHadRecorded()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        using var whole = Open("whole");
        await RebuildAsync(store, credential, whole);

        // Cut as the second snapshot is read, when the first has been walked
        // whole and committed. Each snapshot names two hundred of the 220
        // versions, so a walk that resumes has twenty left to read.
        using (var cut = Open("cut"))
        {
            using var cutting = new ForensicRebuilder(new WalkWatch(store) { CutAtSnapshot = 2 }, Repo, credential);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                cutting.RebuildAsync(cut, new ForensicTarget.Everything(), CancellationToken.None).AsTask());
        }

        using var catalogue = Open("cut");
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var resumed = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(resumed.Resumed);
        Assert.IsEmpty(resumed.Findings);
        Assert.AreEqual(20L, rebuilder.VersionsRead);
        AssertEachFileRecorded(catalogue);
    }

    [TestMethod]
    public async Task AVersionThatWillNotRead_IsAFindingInEachFolderThatNamesIt()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);

        // The manifest of a file no backup changed, which all three folders
        // name, damaged where it lies.
        using var first = Open("first");
        await RebuildAsync(store, credential, first);
        var manifest = first.LookupPath(Snapshots[0], PathOf(1))!.ObjectId;
        var damaged = records.First(record => record.ObjectId == manifest);
        var path = Path.Combine(StoreRoot, damaged.Key.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[damaged.Offset + RecordHeader.Length + RecordNonce.AesGcmLength] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes);
        using var catalogue = Open("damaged");

        var report = await RebuildAsync(store, credential, catalogue);

        // A version that did not read is not one the walk has recorded, so
        // each folder that names it meets it again; the catalogue holds the
        // finding once.
        Assert.HasCount(3, report.Findings);
        Assert.IsTrue(report.Findings.All(finding => finding.Detail == $"File version {manifest} is not present in any metadata blob."));
        Assert.ContainsSingle(catalogue.Findings());
    }

    [TestMethod]
    public async Task TwoFoldersNamingOneVersion_ReadItOnce_AndRecordItAtBoth()
    {
        // Two files alike in name, content and what a manifest keeps of them,
        // in two folders, are one version, which each folder names.
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var source = new FakeFileSystemSource();
        source.AddFile("left/same.bin", [1, 2, 3, 4]);
        source.AddFile("right/same.bin", [1, 2, 3, 4]);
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
                SnapshotId = Snapshots[0],
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-found-record-tests/1.0",
            },
            CancellationToken.None);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        using var catalogue = Open("same");
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsEmpty(report.Findings);
        var left = catalogue.LookupPath(Snapshots[0], "left/same.bin");
        var right = catalogue.LookupPath(Snapshots[0], "right/same.bin");
        Assert.AreEqual(left!.ObjectId, right!.ObjectId);
        Assert.AreEqual(4UL, left.LogicalLength);
        Assert.AreEqual(4UL, right.LogicalLength);
        Assert.AreEqual(1L, rebuilder.VersionsRead);
    }

    [TestMethod]
    public void AWalkHoldingNoFraming_IsRefused()
    {
        using var credential = CreateCredential();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ForensicRebuilder(CreateStore(), Repo, credential) { FramingsHeld = 0 });
    }

    [TestMethod]
    public async Task AMetadataBlobGoneBeforeTheWalk_IsAFindingAgainstWhatTheWalkNeededOfIt()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);

        // The blob holding the manifest of a file no backup changed, which
        // every snapshot's folder names.
        using var first = Open("first");
        await RebuildAsync(store, credential, first);
        var manifest = first.LookupPath(Snapshots[0], PathOf(1))!.ObjectId;
        var gone = records.First(record => record.ObjectId == manifest).Key;
        var watched = new WalkWatch(store) { GoneOnceWalking = Path.Combine(StoreRoot, gone.Replace('/', Path.DirectorySeparatorChar)) };
        using var catalogue = Open("gone");

        var report = await RebuildAsync(watched, credential, catalogue);

        Assert.IsNotEmpty(report.Findings);
        Assert.IsTrue(report.Findings.All(finding => finding.Kind == DamageKind.MissingIndexObject), report.Findings[0].Detail);
        Assert.IsTrue(
            report.Findings.Any(finding => finding.Detail.Contains(manifest.ToString(), StringComparison.Ordinal)),
            string.Join("; ", report.Findings.Select(finding => finding.Detail)));
    }

    [TestMethod]
    public async Task AMetadataBlobGoneBeforeTheScan_IsAFindingAgainstEachVersionTheWalkNeededOfIt()
    {
        var store = await PublishIncrementallyAsync();
        using var credential = CreateCredential();
        var records = await RecordsAsync(store);

        // The blob holding the manifest of a file no backup changed. The
        // later snapshots' folders lie in blobs of their own and name it, and
        // the scan never finds it.
        using var first = Open("first");
        await RebuildAsync(store, credential, first);
        var manifest = first.LookupPath(Snapshots[^1], PathOf(1))!.ObjectId;
        var gone = records.First(record => record.ObjectId == manifest).Key;
        Assert.AreNotEqual(gone, records.First(record => record.ObjectId == first.LookupPath(Snapshots[^1], "flat")!.ObjectId).Key);
        File.Delete(Path.Combine(StoreRoot, gone.Replace('/', Path.DirectorySeparatorChar)));
        using var catalogue = Open("gone-first");

        var report = await RebuildAsync(store, credential, catalogue);

        Assert.IsTrue(report.Findings.All(finding => finding.Kind is DamageKind.MissingIndexObject or DamageKind.MissingBlob), report.Findings[0].Detail);
        Assert.IsTrue(
            report.Findings.Any(finding => finding.Detail == $"File version {manifest} is not present in any metadata blob."),
            string.Join("; ", report.Findings.Select(finding => finding.Detail)));
    }

    private static string PathOf(int file) => string.Create(CultureInfo.InvariantCulture, $"flat/f{file:D3}.bin");

    private static bool ChangedIn(int snapshot, int file) => snapshot switch
    {
        1 => file % 20 == 0,
        2 => file % 20 == 10,
        _ => false,
    };

    /// <summary>The snapshot that last wrote <paramref name="file"/> as of <paramref name="snapshot"/>.</summary>
    private static int WrittenBy(int snapshot, int file) =>
        Enumerable.Range(1, snapshot).LastOrDefault(earlier => ChangedIn(earlier, file));

    private static void AssertEachFileRecorded(CatalogueDb catalogue)
    {
        foreach (var (snapshot, snapshotId) in Snapshots.Select((id, index) => (index, id)))
        {
            for (var file = 0; file < Files; file++)
            {
                var entry = catalogue.LookupPath(snapshotId, PathOf(file));
                Assert.IsNotNull(entry, PathOf(file));
                Assert.AreEqual(4UL, entry.LogicalLength, entry.Path);
                var written = WrittenBy(snapshot, file);
                Assert.AreEqual(
                    catalogue.LookupPath(Snapshots[written], PathOf(file))!.ObjectId,
                    entry.ObjectId,
                    $"{entry.Path} in snapshot {snapshot} is not the version snapshot {written} wrote");
            }
        }
    }

    /// <summary>The file manifests that begin inside <paramref name="read"/>.</summary>
    private static List<Record> Covered((string Key, long Offset, long Length) read, IReadOnlyList<Record> records) =>
        [.. records.Where(record =>
            record.Type == ObjectType.FileVersionManifest &&
            record.Key == read.Key &&
            record.Offset >= read.Offset &&
            record.Offset < read.Offset + read.Length)];

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(IObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        return await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
    }

    private sealed record Record(string Key, long Offset, ObjectType Type, ObjectId ObjectId);

    /// <summary>Every metadata record, in the order the store lists the blobs: which blob, where it starts, what it is.</summary>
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
    /// Publishes the folder three times, each incremental against the one
    /// before through a catalogue, changing a twentieth of its files each
    /// time after the first; then deletes every index object.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishIncrementallyAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var published = CatalogueDb.Open(Path.Combine(SpoolDirectory, "published.db"), Repo);
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane,
            catalogue: published);

        var source = new FakeFileSystemSource();
        for (var file = 0; file < Files; file++)
        {
            source.AddFile(PathOf(file), BitConverter.GetBytes(file));
        }

        for (var snapshot = 0; snapshot < Snapshots.Length; snapshot++)
        {
            for (var file = 0; file < Files; file++)
            {
                if (ChangedIn(snapshot, file))
                {
                    var changed = source.AddFile(PathOf(file), BitConverter.GetBytes(file + (snapshot * Files)));
                    changed.Metadata = changed.Metadata with { ModifiedAt = 1_722_000_000_000 + ((ulong)snapshot * 1_000) };
                }
            }

            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Snapshots[snapshot],
                    PriorSnapshotId = snapshot > 0 ? Snapshots[snapshot - 1] : null,
                    NowUnixMilliseconds = 1_722_600_000_000 + (ulong)snapshot,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "forensic-found-record-tests/1.0",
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
    /// Passes everything through, and notes what the walk asks of the
    /// metadata blobs: after the snapshots are listed and before the data
    /// blobs are. Told to, it deletes a blob as the walk begins.
    /// </summary>
    private sealed class WalkWatch(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<(string Key, long Offset, long Length)> _reads = new();
        private int _phase;
        private int _metadataAsked;

        public string? GoneOnceWalking { get; init; }

        /// <summary>The snapshot whose read cuts the rebuild short, counting from one.</summary>
        public int? CutAtSnapshot { get; init; }

        private int _snapshotsRead;

        public List<(string Key, long Offset, long Length)> Reads => [.. _reads];

        public int MetadataAsked => Volatile.Read(ref _metadataAsked);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _phase) == 1 && key.ToString().StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _metadataAsked);
            }

            return inner.GetMetadataAsync(key, cancellationToken);
        }

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var name = key.ToString();
            if (name.StartsWith("snapshots/", StringComparison.Ordinal) && Interlocked.Increment(ref _snapshotsRead) == CutAtSnapshot)
            {
                throw new OperationCanceledException("cut as a snapshot is read");
            }

            if (Volatile.Read(ref _phase) == 1 && name.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                _reads.Enqueue(range is { } at ? (name, at.Offset, at.Length) : (name, 0, -1));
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
                if (GoneOnceWalking is { } gone)
                {
                    File.Delete(gone);
                }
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
