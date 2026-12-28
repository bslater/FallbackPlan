using System.Collections.Concurrent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The recovery tool reads a folder's records in runs (ADR-0254): a file's
/// manifest is read with what the walk reads after it in the same blob, within
/// a window, and that run serves every page and manifest it covers. What the
/// walk reads after it is the rest of the folder's page, the page after it,
/// and the later entries of each folder above. One run is held at a time, so
/// what the tool holds is bounded by the window (NFR-PERF-001). It restores
/// what a restore reading each record alone restores and notes the same
/// records it could not read (FR-RST-005, NFR-REL-004).
/// </summary>
/// <remarks>
/// The tool is what a person runs on a clean machine against a copy of an
/// archive, often on a share a round trip away, and it walks every folder of
/// the snapshot it restores.
/// </remarks>
[TestClass]
public sealed class RecoveryManifestRunTests : IDisposable
{
    private const string PassphraseText = "recovery-manifest-run-passphrase";
    private const int Folders = 4;
    private const int FilesInAFolder = 12;
    private const int Files = Folders * FilesInAFolder;
    private const string MetadataBlobs = "blobs/meta/";

    private static readonly CapturePolicy SmallBlobs = CapturePolicy.Default with
    {
        DedupTrustDomain = DedupTrustDomain.Device,
        SegmentSize = SegmentSize.Create(64 * 1024),
        BlobWriteProfile = BlobWriteProfile.LocalDefault with
        {
            TargetSizeBytes = 256 * 1024,
            MaximumSizeBytes = 512 * 1024,
        },
    };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-recovery-manifest-runs", Guid.NewGuid().ToString("n"));

    private readonly List<OpenedRepository> _repositories = [];

    public RecoveryManifestRunTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var repository in _repositories)
        {
            repository.Dispose();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A scratch directory that will not delete is not a test failure.
        }
    }

    [TestMethod]
    public async Task ARestore_ReadsTheFoldersAfterItsFirstFile_InTheRunThatFileIsReadIn()
    {
        var store = (await PublishAsync(snapshots: 1)).Store;

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, manifestRunBytes: 0);

        // The root's page, the folder of folders', the first folder's, and
        // one run from the first file's manifest: every later folder's page
        // and files lie in the one metadata blob, inside the window.
        Assert.AreEqual(Files, restored.Report.Restored);
        Assert.IsGreaterThanOrEqualTo(Files, alone.Reads.Count, $"premise: a record a read, {alone.Reads.Count} reads");
        Assert.ContainsSingle(restored.Reads.Distinct());
        Assert.IsLessThanOrEqualTo(
            4, restored.Reads.Count,
            $"{restored.Reads.Count} reads of the metadata blob for {Folders} folders of {FilesInAFolder} files");
    }

    [TestMethod]
    public async Task FoldersWrittenAsChains_AreReadInTheRunsTheirFirstPagesPlanned()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var store = (await PublishAsync(snapshots: 1)).Store;

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, manifestRunBytes: 0);

        Assert.IsGreaterThan(Files + 2 + Folders, alone.Reads.Count, $"premise: the folders are chains, {alone.Reads.Count} reads");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        Assert.IsLessThanOrEqualTo(
            4, restored.Reads.Count,
            $"{restored.Reads.Count} reads of the metadata blobs for {Folders} chained folders of {FilesInAFolder} files");
    }

    [TestMethod]
    public async Task ARestoreInRuns_RestoresWhatARestoreReadingEachRecordAloneRestores()
    {
        var published = await PublishAsync(snapshots: 2);
        var store = published.Store;

        // The newer snapshot wrote the last folder's page and its first
        // file's manifest to a blob of their own; the rest it names lie in
        // the older snapshot's. The walk reads that page while it holds a
        // run of the older blob, and that manifest just before the rest of
        // its folder's. A run is read from the blob its record lies in,
        // over that blob's records alone, and serves no record of another.
        var restored = await RestoreAsync(store, "runs", snapshot: 1);
        var alone = await RestoreAsync(store, "alone", snapshot: 1, manifestRunBytes: 0);

        Assert.IsGreaterThan(1, restored.Reads.Distinct().Count(), "premise: the restore read more than one metadata blob");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(alone.Report.Restored, restored.Report.Restored);
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        foreach (var (key, offset, length) in restored.Ranges)
        {
            var blob = new FileInfo(Path.Combine(published.StoreRoot, key.Value)).Length;
            Assert.IsLessThanOrEqualTo(blob, offset + length, $"a read of {length} bytes at {offset} of {key.Value}, {blob} bytes long");
        }
    }

    [TestMethod]
    public async Task ADamagedManifest_AmongItsNeighbours_IsTheOneRecordNoted()
    {
        var published = await PublishAsync(snapshots: 1);
        var store = published.Store;
        var victim = await DamageAsync(published, folder: 1, file: 6);

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, manifestRunBytes: 0);

        var note = Assert.ContainsSingle(restored.Report.Notes);
        Assert.AreEqual(RecoveryNoteKind.RecordUnreadable, note.Kind);
        Assert.AreEqual(victim, note.Path);
        Assert.AreEqual(1, restored.Report.Failed);
        Assert.AreEqual(Files - 1, restored.Report.Restored);
        CollectionAssert.AreEqual(alone.Report.Notes.ToArray(), restored.Report.Notes.ToArray());
        AssertSameTree(alone.Output, restored.Output);
    }

    [TestMethod]
    public async Task ARunTheStoreWillNotServe_LeavesEachRecordToBeReadAlone()
    {
        var published = await PublishAsync(snapshots: 1);
        var store = published.Store;
        var longest = await LongestRecordAsync(published);

        var restored = await RestoreAsync(store, "refused", snapshot: 0, refuseLongerThan: longest);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, manifestRunBytes: 0);

        Assert.IsGreaterThan(0, restored.Refused, "premise: the store refused a run");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
    }

    [TestMethod]
    public async Task NoRun_IsLongerThanItsWindow_OrThanTheOneRecordItStartsAt()
    {
        var published = await PublishAsync(snapshots: 1);
        var store = published.Store;
        var longest = await LongestRecordAsync(published);
        const int window = 2 * 1024;

        var restored = await RestoreAsync(store, "windowed", snapshot: 0, manifestRunBytes: window);

        Assert.AreEqual(Files, restored.Report.Restored);
        Assert.IsLessThan(Files, restored.Reads.Count, $"premise: the window still joins records, {restored.Reads.Count} reads");
        var bound = Math.Max(window, longest);
        Assert.IsLessThanOrEqualTo(bound, restored.Lengths.Max(), $"the longest read was {restored.Lengths.Max()} bytes");
    }

    private static byte SnapshotByte(int index) => (byte)(0x40 + index);

    private static byte[] Content(int folder, int file, int snapshot) =>
        [.. Enumerable.Repeat((byte)((folder * FilesInAFolder) + file + (snapshot * 100)), 1024)];

    private static void AssertSameTree(string expected, string actual)
    {
        var expectedFiles = Directory.GetFiles(expected, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(expected, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var actualFiles = Directory.GetFiles(actual, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(actual, path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(expectedFiles, actualFiles);
        foreach (var file in expectedFiles)
        {
            SequenceAssert.AreEqual(File.ReadAllBytes(Path.Combine(expected, file)), File.ReadAllBytes(Path.Combine(actual, file)));
        }
    }

    /// <summary>
    /// Restores snapshot <paramref name="snapshot"/> under <paramref name="name"/>
    /// through a session that holds runs of <paramref name="manifestRunBytes"/>
    /// (the tool's own where null); what the restore read of the metadata
    /// blobs, the load's and the listing's reads not counted. A read longer
    /// than <paramref name="refuseLongerThan"/> is answered as not found.
    /// </summary>
    private async Task<Restored> RestoreAsync(
        IObjectStore store, string name, int snapshot, int? manifestRunBytes = null, long? refuseLongerThan = null)
    {
        var recording = new MetadataReadsStore(store) { RefuseLongerThan = refuseLongerThan };
        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, recording, CancellationToken.None);
        if (manifestRunBytes is { } bytes)
        {
            session.ManifestRunBytes = bytes;
        }

        await session.LoadBlobsAsync(CancellationToken.None);
        var chosen = (await session.ListSnapshotsAsync(CancellationToken.None))
            .Single(listed => listed.Manifest.SnapshotId.Span[0] == SnapshotByte(snapshot));

        recording.Recording = true;
        var output = Path.Combine(_root, name);
        var report = await session.RestoreTreeAsync(chosen.Manifest.RootTree, output, CancellationToken.None);
        recording.Recording = false;
        return new Restored(report, output, recording.Reads, recording.Lengths, recording.Ranges, recording.Refused);
    }

    /// <summary>
    /// Makes a repository from the passphrase and publishes
    /// <paramref name="snapshots"/> snapshots of <see cref="Folders"/> folders
    /// of <see cref="FilesInAFolder"/> small files; each after the first
    /// changes the first file of the last folder alone. Published into a
    /// catalogue, as a set's backups are, so a later snapshot writes only
    /// what changed.
    /// </summary>
    private async Task<Published> PublishAsync(int snapshots)
    {
        var storeRoot = Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("n"));
        var store = new LocalFileSystemObjectStore(storeRoot);
        using var passphrase = Passphrase.Create(PassphraseText);
        var (repository, authority) = await RepositoryLifecycle.CreateFromPassphraseAsync(
            store, passphrase, RepositoryCreationSettings.Default,
            createdAtUnixMilliseconds: 1_722_600_000_000, CancellationToken.None);
        using var _authority = authority;

        var spool = Directory.CreateDirectory(Path.Combine(_root, "spool-" + Guid.NewGuid().ToString("n"))).FullName;
        using var catalogue = CatalogueDb.Open(Path.Combine(spool, "published.db"), repository.RepositoryId);
        var orchestrator = new PublicationOrchestrator(
            SmallBlobs,
            repository.RepositoryId,
            WriterId.FromBytes(Enumerable.Repeat((byte)0xA4, 16).ToArray()),
            repository.CurrentDataGeneration,
            repository.Keys,
            repository.Credential,
            store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
            spool,
            FormatVersions.SealedDataPlane,
            observer: null,
            catalogue);

        for (var snapshot = 0; snapshot < snapshots; snapshot++)
        {
            var source = new FakeFileSystemSource();
            for (var folder = 0; folder < Folders; folder++)
            {
                for (var file = 0; file < FilesInAFolder; file++)
                {
                    var changed = folder == Folders - 1 && file == 0 ? snapshot : 0;
                    source.AddFile($"docs/folder-{folder}/file-{file:D2}.txt", Content(folder, file, changed));
                }
            }

            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x26, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x37, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat(SnapshotByte(snapshot), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_001UL + ((ulong)snapshot * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "recovery-manifest-runs/1.0",
                },
                CancellationToken.None);
        }

        _repositories.Add(repository);
        return new Published(store, storeRoot, repository);
    }

    /// <summary>
    /// Damages the manifest of <c>docs/folder-{folder}/file-{file}</c> in the
    /// first snapshot, in the blob its footer places it, and answers the
    /// file's path.
    /// </summary>
    private static async Task<string> DamageAsync(Published published, int folder, int file)
    {
        var path = $"docs/folder-{folder}/file-{file:D2}.txt";
        using var reader = await ReaderAsync(published);
        var root = await RootTreeAsync(published);
        var manifest = await ManifestOfAsync(reader, root, path);
        var (key, entry) = reader.Blobs
            .SelectMany(blob => blob.Records.Select(record => (blob.StoreKey, Record: record)))
            .First(found => found.Record.ObjectId.Equals(manifest));

        var target = Path.Combine(published.StoreRoot, key.Value);
        var bytes = File.ReadAllBytes(target);
        bytes[(long)entry.PhysicalOffset + RecordHeader.Length + 8] ^= 0x5A;
        File.WriteAllBytes(target, bytes);
        return path;
    }

    private static async Task<RepositoryReader> ReaderAsync(Published published)
    {
        var reader = new RepositoryReader(published.Repository.RepositoryId, published.Repository.Keys, published.Store);
        await reader.LoadBlobsAsync(CancellationToken.None);
        return reader;
    }

    /// <summary>The first snapshot's root tree.</summary>
    private static async Task<ObjectId> RootTreeAsync(Published published)
    {
        var survey = await Retention.StagingMark.SurveyAsync(published.Store, published.Repository, CancellationToken.None);
        return survey.Snapshots.Single(snapshot => snapshot.Manifest.SnapshotId.Span[0] == SnapshotByte(0)).Manifest.RootTree;
    }

    /// <summary>The manifest <paramref name="path"/> names, found from <paramref name="rootTree"/>.</summary>
    private static async Task<ObjectId> ManifestOfAsync(RepositoryReader reader, ObjectId rootTree, string path)
    {
        var tree = rootTree;
        var parts = path.Split('/');
        for (var index = 0; ; index++)
        {
            var read = await reader.ReadSegmentAsync(tree, CancellationToken.None);
            var entry = TreeManifestCodec.Decode(read.Plaintext!).Entries
                .Single(candidate => System.Text.Encoding.UTF8.GetString(candidate.Name.Span) == parts[index]);
            if (index == parts.Length - 1)
            {
                return entry.ObjectId;
            }

            tree = entry.ObjectId;
        }
    }

    /// <summary>The longest any one record of a metadata blob can be, from what its footer says it stores.</summary>
    private static async Task<long> LongestRecordAsync(Published published)
    {
        using var reader = await ReaderAsync(published);
        return reader.Blobs
            .Where(blob => blob.StoreKey.Value.StartsWith(MetadataBlobs, StringComparison.Ordinal))
            .SelectMany(blob => blob.Records)
            .Max(record => RecordFraming.MaxRecordLength(record.StoredLength));
    }

    private sealed record Published(LocalFileSystemObjectStore Store, string StoreRoot, OpenedRepository Repository);

    private sealed record Restored(
        RecoveryRestoreReport Report,
        string Output,
        IReadOnlyList<ObjectKey> Reads,
        IReadOnlyList<long> Lengths,
        IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Ranges,
        int Refused);

    /// <summary>
    /// The metadata blob reads asked for once <see cref="Recording"/> is set,
    /// and where each began and how long it was; one longer than
    /// <see cref="RefuseLongerThan"/> is answered as not found.
    /// </summary>
    private sealed class MetadataReadsStore(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<(ObjectKey Key, long Offset, long Length)> _reads = new();
        private int _refused;

        public bool Recording { get; set; }

        public long? RefuseLongerThan { get; init; }

        public int Refused => Volatile.Read(ref _refused);

        public IReadOnlyList<ObjectKey> Reads => [.. _reads.Select(read => read.Key)];

        public IReadOnlyList<long> Lengths => [.. _reads.Select(read => read.Length)];

        public IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Ranges => [.. _reads];

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Recording && key.Value.StartsWith(MetadataBlobs, StringComparison.Ordinal))
            {
                _reads.Enqueue((key, range?.Offset ?? 0, range?.Length ?? -1));
                if (range?.Length > RefuseLongerThan)
                {
                    Interlocked.Increment(ref _refused);
                    return ValueTask.FromResult(OpenReadResult.NotFound);
                }
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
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
