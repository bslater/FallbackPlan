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
/// The recovery tool reads a file's content in runs (ADR-0255): a segment is
/// read with the segments the walk reads after it that lie in the same blob,
/// within a window and across no gap wider than a bridge, and that run serves
/// each of them. What the walk reads after it is learned only from records the
/// tool already holds: the rest of the file, then the files the walk reaches
/// next, in later folders, the pages after them and the folders above. The
/// plan stops at the first segment it cannot learn so or that does not join,
/// and one run is held at a time, so what the tool holds is bounded by the
/// window (NFR-PERF-001). It restores what a restore reading each segment
/// alone restores and notes the same files (FR-RST-005, NFR-REL-004).
/// </summary>
/// <remarks>
/// The tool is what a person runs on a clean machine against a copy of an
/// archive, often on a share a round trip away, and a restore of many small
/// files spends most of its time on their content.
/// </remarks>
[TestClass]
public sealed class RecoveryContentRunTests : IDisposable
{
    private const string PassphraseText = "recovery-content-run-passphrase";
    private const int Folders = 4;
    private const int FilesInAFolder = 12;
    private const int Files = Folders * FilesInAFolder;
    private const int SegmentBytes = 64 * 1024;
    private const int LargeFileSegments = 16;
    private const string DataBlobs = "blobs/data/";

    // One file archived at a time, so a snapshot's segments lie in its blobs
    // in the order the walk reads them, and a test that says where one lies
    // says it of every run of the suite.
    private static readonly CapturePolicy SmallBlobs = CapturePolicy.Default with
    {
        Concurrency = 1,
        DedupTrustDomain = DedupTrustDomain.Device,
        SegmentSize = SegmentSize.Create(SegmentBytes),
        BlobWriteProfile = BlobWriteProfile.LocalDefault with
        {
            TargetSizeBytes = 256 * 1024,
            MaximumSizeBytes = 512 * 1024,
        },
    };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-recovery-content-runs", Guid.NewGuid().ToString("n"));

    private readonly List<OpenedRepository> _repositories = [];

    public RecoveryContentRunTests() => Directory.CreateDirectory(_root);

    /// <summary>What each snapshot after the first changes of <see cref="Folders"/> folders of small files.</summary>
    private enum Layout
    {
        /// <summary>Nothing; the first snapshot alone.</summary>
        Folders,

        /// <summary>The first snapshot adds a file of <see cref="LargeFileSegments"/> segments after the folders.</summary>
        LargeFile,

        /// <summary>The first folder's last file changes, and a file after it holds the last folder's last file's content.</summary>
        Turned,

        /// <summary>The first snapshot adds a file of two segments after the folders, and the second swaps its halves.</summary>
        Swapped,

        /// <summary>A file in the middle of the second folder is deleted.</summary>
        Deleted,
    }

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
    public async Task ARestore_ReadsTheContentOfTheFilesAfterAFile_InTheRunThatFileIsReadIn()
    {
        var store = (await PublishAsync(Layout.Folders, snapshots: 1)).Store;

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, contentRunBytes: 0);

        // Every folder's pages and manifests lie in the run of metadata the
        // first file's manifest is read in, so the walk learns every later
        // file's content from it, and all of it lies in one data blob.
        Assert.IsGreaterThanOrEqualTo(Files, alone.Reads.Count, $"premise: a segment a read, {alone.Reads.Count} reads");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        Assert.AreEqual(
            1, restored.Reads.Count, $"{restored.Reads.Count} reads of the data blob for {Folders} folders of {FilesInAFolder} files");
    }

    [TestMethod]
    public async Task FoldersWrittenAsChains_AreReadInTheRunTheirFirstFilePlanned()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var published = await PublishAsync(Layout.Folders, snapshots: 1);
        var store = published.Store;

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, contentRunBytes: 0);

        Assert.IsTrue(await IsAChainAsync(published, "docs/folder-0"), "premise: a folder is a chain of pages");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        Assert.AreEqual(
            1, restored.Reads.Count, $"{restored.Reads.Count} reads of the data blob for {Folders} chained folders of {FilesInAFolder} files");
    }

    [TestMethod]
    public async Task AFileOfManySegments_IsReadInOneRunOfEachBlobItLiesIn()
    {
        var store = (await PublishAsync(Layout.LargeFile, snapshots: 1)).Store;

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, contentRunBytes: 0);

        var blobs = restored.Reads.Select(read => read.Key).Distinct().Count();
        Assert.IsGreaterThanOrEqualTo(Files + LargeFileSegments, alone.Reads.Count, $"premise: a segment a read, {alone.Reads.Count} reads");
        Assert.IsGreaterThan(1, blobs, "premise: the large file's segments lie in more than one data blob");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files + 1, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        Assert.AreEqual(blobs, restored.Reads.Count, $"{restored.Reads.Count} reads of {blobs} data blobs");
    }

    [TestMethod]
    public async Task ARestoreInRuns_RestoresWhatARestoreReadingEachSegmentAloneRestores()
    {
        var published = await PublishAsync(Layout.Turned, snapshots: 2);
        var store = published.Store;

        // The walk reads the first folder's files from the older blob, the
        // changed file's from the newer, the one after it from far into the
        // older, then the rest from the older again. A run is read from the
        // blob its segment lies in, over that blob's segments alone, and
        // serves no segment of another; it stops where the walk turns to
        // another blob, so it reads nothing the walk does not. What it plans
        // it learns from the records the walk holds, reading none itself.
        var restored = await RestoreAsync(store, "runs", snapshot: 1);
        var alone = await RestoreAsync(store, "alone", snapshot: 1, contentRunBytes: 0);

        Assert.IsGreaterThan(1, restored.Reads.Select(read => read.Key).Distinct().Count(), "premise: the restore read more than one data blob");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(alone.Report.Restored, restored.Report.Restored);
        Assert.AreEqual(Files + 1, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        Assert.IsLessThan(alone.Reads.Count, restored.Reads.Count, $"{restored.Reads.Count} reads against {alone.Reads.Count}");
        Assert.IsLessThanOrEqualTo(
            alone.Reads.Sum(read => read.Length), restored.Reads.Sum(read => read.Length), "the runs read more than the segments alone");
        CollectionAssert.AreEqual(alone.MetadataReads.ToArray(), restored.MetadataReads.ToArray(), "the plan read records of its own");
        foreach (var (key, offset, length) in restored.Reads)
        {
            var blob = new FileInfo(Path.Combine(published.StoreRoot, key.Value)).Length;
            Assert.IsLessThanOrEqualTo(blob, offset + length, $"a read of {length} bytes at {offset} of {key.Value}, {blob} bytes long");
        }
    }

    [TestMethod]
    public async Task AFileWhoseLaterSegmentLiesBeforeItsFirst_IsReadInOneRun()
    {
        var published = await PublishAsync(Layout.Swapped, snapshots: 2);
        var store = published.Store;
        var halves = await SegmentsOfAsync(published, "docs/large/halves.bin");

        // The newer snapshot's file is the older's two halves swapped, so its
        // first segment lies after its second in the blob: its run reaches
        // back.
        var restored = await RestoreAsync(store, "runs", snapshot: 1);
        var alone = await RestoreAsync(store, "alone", snapshot: 1, contentRunBytes: 0);

        var reading = restored.Reads
            .Where(read => halves.Any(half => read.Offset <= half && half < read.Offset + read.Length))
            .ToList();
        Assert.HasCount(2, halves, "premise: the file is two segments");
        Assert.IsGreaterThanOrEqualTo(Files + 2, alone.Reads.Count, $"premise: a segment a read, {alone.Reads.Count} reads");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files + 1, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
        var read = Assert.ContainsSingle(reading, $"{reading.Count} reads of the file's two segments");
        Assert.IsTrue(halves.All(half => read.Offset <= half && half < read.Offset + read.Length), "the run does not cover both halves");
    }

    [TestMethod]
    public async Task ADamagedSegment_AmongItsNeighbours_IsTheOneFileNoted()
    {
        var published = await PublishAsync(Layout.Folders, snapshots: 1);
        var store = published.Store;
        const string victim = "docs/folder-1/file-06.txt";
        await DamageAsync(published, victim);

        var restored = await RestoreAsync(store, "runs", snapshot: 0);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, contentRunBytes: 0);

        var note = Assert.ContainsSingle(restored.Report.Notes);
        Assert.AreEqual(RecoveryNoteKind.SegmentUnreadable, note.Kind);
        Assert.AreEqual(victim, note.Path);
        Assert.AreEqual(1, restored.Report.Failed);
        Assert.AreEqual(Files - 1, restored.Report.Restored);
        CollectionAssert.AreEqual(alone.Report.Notes.ToArray(), restored.Report.Notes.ToArray());
        AssertSameTree(alone.Output, restored.Output);
    }

    [TestMethod]
    public async Task ARunTheStoreWillNotServe_LeavesEachSegmentToBeReadAlone()
    {
        var published = await PublishAsync(Layout.Folders, snapshots: 1);
        var store = published.Store;
        var longest = await LongestDataRecordAsync(published);

        var restored = await RestoreAsync(store, "refused", snapshot: 0, refuseLongerThan: longest);
        var alone = await RestoreAsync(store, "alone", snapshot: 0, contentRunBytes: 0);

        Assert.IsGreaterThan(0, restored.Refused, "premise: the store refused a run");
        Assert.IsEmpty(restored.Report.Notes, string.Join("; ", restored.Report.Notes));
        Assert.AreEqual(Files, restored.Report.Restored);
        AssertSameTree(alone.Output, restored.Output);
    }

    [TestMethod]
    public async Task NoRun_IsLongerThanItsWindow_OrThanTheOneSegmentItStartsAt()
    {
        var published = await PublishAsync(Layout.Folders, snapshots: 1);
        var store = published.Store;
        var longest = await LongestDataRecordAsync(published);
        const int window = 4 * 1024;

        var restored = await RestoreAsync(store, "windowed", snapshot: 0, contentRunBytes: window);

        Assert.AreEqual(Files, restored.Report.Restored);
        Assert.IsLessThan(Files, restored.Reads.Count, $"premise: the window still joins segments, {restored.Reads.Count} reads");
        var bound = Math.Max(window, longest);
        Assert.IsLessThanOrEqualTo(bound, restored.Reads.Max(read => read.Length), $"the longest read was {restored.Reads.Max(read => read.Length)} bytes");
    }

    [TestMethod]
    public async Task ARun_BridgesNoGapWiderThanItsBridge()
    {
        var published = await PublishAsync(Layout.Deleted, snapshots: 2);
        var store = published.Store;
        var (_, gap) = await SegmentOfAsync(published, "docs/folder-1/file-05.txt");
        var at = (long)gap.PhysicalOffset;

        var bridged = await RestoreAsync(store, "bridged", snapshot: 1);
        var narrow = await RestoreAsync(store, "narrow", snapshot: 1, bridgeBytes: 0);

        Assert.IsTrue(
            bridged.Reads.Any(read => read.Offset <= at && at < read.Offset + read.Length),
            "premise: a run bridges the deleted file's segment");
        Assert.IsLessThan(Files - 1, narrow.Reads.Count, $"premise: the narrow bridge still joins segments, {narrow.Reads.Count} reads");
        Assert.IsEmpty(narrow.Report.Notes, string.Join("; ", narrow.Report.Notes));
        Assert.AreEqual(Files - 1, narrow.Report.Restored);
        AssertSameTree(bridged.Output, narrow.Output);
        Assert.IsFalse(
            narrow.Reads.Any(read => read.Offset <= at && at < read.Offset + read.Length),
            "a run with no bridge read across the deleted file's segment");
    }

    private static byte SnapshotByte(int index) => (byte)(0x50 + index);

    private static byte[] Content(int seed, int length)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] SmallFile(int folder, int file) => Content(1 + (folder * FilesInAFolder) + file, 1024);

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
    /// through a session that holds runs of content of
    /// <paramref name="contentRunBytes"/>, bridging gaps of
    /// <paramref name="bridgeBytes"/> (the tool's own where null); what the
    /// restore read of the data blobs and of the rest. A data read longer than
    /// <paramref name="refuseLongerThan"/> is answered as not found.
    /// </summary>
    private async Task<Restored> RestoreAsync(
        IObjectStore store, string name, int snapshot, int? contentRunBytes = null, int? bridgeBytes = null, long? refuseLongerThan = null)
    {
        var recording = new DataReadsStore(store) { RefuseLongerThan = refuseLongerThan };
        using var open = Passphrase.Create(PassphraseText);
        using var session = await RecoverySession.OpenAsync(open, recording, CancellationToken.None);
        if (contentRunBytes is { } bytes)
        {
            session.ContentRunBytes = bytes;
        }

        if (bridgeBytes is { } bridge)
        {
            session.ContentRunBridgeBytes = bridge;
        }

        await session.LoadBlobsAsync(CancellationToken.None);
        var chosen = (await session.ListSnapshotsAsync(CancellationToken.None))
            .Single(listed => listed.Manifest.SnapshotId.Span[0] == SnapshotByte(snapshot));

        recording.Recording = true;
        var output = Path.Combine(_root, name);
        var report = await session.RestoreTreeAsync(chosen.Manifest.RootTree, output, CancellationToken.None);
        recording.Recording = false;
        return new Restored(report, output, recording.Reads, recording.MetadataReads, recording.Refused);
    }

    /// <summary>
    /// Makes a repository from the passphrase and publishes
    /// <paramref name="snapshots"/> snapshots of <see cref="Folders"/> folders
    /// of <see cref="FilesInAFolder"/> small files, each after the first
    /// changed as <paramref name="layout"/> says. Published into a catalogue,
    /// as a set's backups are, so a later snapshot writes only what changed.
    /// </summary>
    private async Task<Published> PublishAsync(Layout layout, int snapshots)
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
            WriterId.FromBytes(Enumerable.Repeat((byte)0xA5, 16).ToArray()),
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
            var later = snapshot > 0;
            for (var folder = 0; folder < Folders; folder++)
            {
                var folderName = $"folder-{folder}";
                for (var file = 0; file < FilesInAFolder; file++)
                {
                    if (later && layout == Layout.Deleted && folder == 1 && file == 5)
                    {
                        continue;
                    }

                    var content = later && layout == Layout.Turned && folder == 0 && file == FilesInAFolder - 1
                        ? Content(1000, 1024)
                        : SmallFile(folder, file);
                    source.AddFile($"docs/{folderName}/file-{file:D2}.txt", content);
                }
            }

            if (later && layout == Layout.Turned)
            {
                source.AddFile($"docs/folder-0/file-{FilesInAFolder:D2}.txt", SmallFile(Folders - 1, FilesInAFolder - 1));
            }

            if (layout == Layout.Swapped)
            {
                var whole = Content(3000, 2 * SegmentBytes);
                source.AddFile("docs/large/halves.bin", later ? [.. whole[SegmentBytes..], .. whole[..SegmentBytes]] : whole);
            }

            if (layout == Layout.LargeFile)
            {
                source.AddFile("docs/large/large.bin", Content(2000, LargeFileSegments * SegmentBytes));
            }

            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x27, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x38, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat(SnapshotByte(snapshot), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_001UL + ((ulong)snapshot * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "recovery-content-runs/1.0",
                },
                CancellationToken.None);
        }

        _repositories.Add(repository);
        return new Published(store, storeRoot, repository);
    }

    /// <summary>
    /// Damages the one segment of <paramref name="path"/> in the first
    /// snapshot, in the blob its footer places it.
    /// </summary>
    private static async Task DamageAsync(Published published, string path)
    {
        var (key, entry) = await SegmentOfAsync(published, path);
        var target = Path.Combine(published.StoreRoot, key.Value);
        var bytes = File.ReadAllBytes(target);
        bytes[(long)entry.PhysicalOffset + RecordHeader.Length + 8] ^= 0x5A;
        File.WriteAllBytes(target, bytes);
    }

    /// <summary>Where the first snapshot's <paramref name="path"/> has its first segment.</summary>
    private static async Task<(ObjectKey Key, RecordTableEntry Entry)> SegmentOfAsync(Published published, string path)
    {
        using var reader = await ReaderAsync(published);
        var manifest = FileVersionManifestCodec.Decode(
            (await reader.ReadSegmentAsync(await RecordOfAsync(reader, await RootTreeAsync(published), path), CancellationToken.None)).Plaintext!);
        var segment = manifest.SegmentReferences[0].ObjectId;
        return reader.Blobs
            .SelectMany(blob => blob.Records.Select(record => (blob.StoreKey, Record: record)))
            .First(found => found.Record.ObjectId.Equals(segment));
    }

    /// <summary>Where each segment of the first snapshot's <paramref name="path"/> begins in its blob.</summary>
    private static async Task<IReadOnlyList<long>> SegmentsOfAsync(Published published, string path)
    {
        using var reader = await ReaderAsync(published);
        var manifest = FileVersionManifestCodec.Decode(
            (await reader.ReadSegmentAsync(await RecordOfAsync(reader, await RootTreeAsync(published), path), CancellationToken.None)).Plaintext!);
        var records = reader.Blobs.SelectMany(blob => blob.Records).ToList();
        return [.. manifest.SegmentReferences.Select(reference => (long)records.First(record => record.ObjectId.Equals(reference.ObjectId)).PhysicalOffset)];
    }

    /// <summary>Whether the first snapshot's folder <paramref name="path"/> continues past its first page.</summary>
    private static async Task<bool> IsAChainAsync(Published published, string path)
    {
        using var reader = await ReaderAsync(published);
        var page = await RecordOfAsync(reader, await RootTreeAsync(published), path);
        return TreeManifestCodec.Decode((await reader.ReadSegmentAsync(page, CancellationToken.None)).Plaintext!).Continuation is not null;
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

    /// <summary>The record <paramref name="path"/> names, found from <paramref name="rootTree"/> on each folder's first page.</summary>
    private static async Task<ObjectId> RecordOfAsync(RepositoryReader reader, ObjectId rootTree, string path)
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

    /// <summary>The longest any one record of a data blob can be, from what its footer says it stores.</summary>
    private static async Task<long> LongestDataRecordAsync(Published published)
    {
        using var reader = await ReaderAsync(published);
        return reader.Blobs
            .Where(blob => blob.StoreKey.Value.StartsWith(DataBlobs, StringComparison.Ordinal))
            .SelectMany(blob => blob.Records)
            .Max(record => RecordFraming.MaxRecordLength(record.StoredLength));
    }

    private sealed record Published(LocalFileSystemObjectStore Store, string StoreRoot, OpenedRepository Repository);

    private sealed record Restored(
        RecoveryRestoreReport Report,
        string Output,
        IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Reads,
        IReadOnlyList<(ObjectKey Key, long Offset, long Length)> MetadataReads,
        int Refused);

    /// <summary>
    /// The data blob reads asked for once <see cref="Recording"/> is set,
    /// where each began and how long it was, and the other reads apart; a
    /// data read longer than <see cref="RefuseLongerThan"/> is answered as
    /// not found.
    /// </summary>
    private sealed class DataReadsStore(IObjectStore inner) : IObjectStore
    {
        private readonly ConcurrentQueue<(ObjectKey Key, long Offset, long Length)> _reads = new();
        private readonly ConcurrentQueue<(ObjectKey Key, long Offset, long Length)> _metadataReads = new();
        private int _refused;

        public bool Recording { get; set; }

        public long? RefuseLongerThan { get; init; }

        public int Refused => Volatile.Read(ref _refused);

        public IReadOnlyList<(ObjectKey Key, long Offset, long Length)> Reads => [.. _reads];

        public IReadOnlyList<(ObjectKey Key, long Offset, long Length)> MetadataReads => [.. _metadataReads];

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Recording && key.Value.StartsWith(DataBlobs, StringComparison.Ordinal))
            {
                _reads.Enqueue((key, range?.Offset ?? 0, range?.Length ?? -1));
                if (range?.Length > RefuseLongerThan)
                {
                    Interlocked.Increment(ref _refused);
                    return ValueTask.FromResult(OpenReadResult.NotFound);
                }
            }
            else if (Recording)
            {
                _metadataReads.Enqueue((key, range?.Offset ?? 0, range?.Length ?? -1));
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
