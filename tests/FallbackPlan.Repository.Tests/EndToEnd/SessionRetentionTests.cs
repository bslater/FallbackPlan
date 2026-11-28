using System.Buffers.Binary;
using System.Globalization;
using System.Runtime;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a snapshot keeps in memory for each record it stores and each segment
/// its files reference (NFR-PERF-001: memory bounded by configuration, not by
/// file count). A session runs for the whole snapshot, so whatever it holds per
/// record grows with everything the snapshot stores; this holds what that is,
/// over a hundred thousand small files, one record each. A tree snapshot holds
/// each file it captured until it publishes, and this holds what that costs
/// per segment, over files of a thousand segments each, and per file, over
/// twenty thousand files of one record each; and what its walk holds for each
/// file while it runs, over the same files, and for each folder, over as
/// many folders of a file each; and what a run told what changed holds for
/// each entry of the folders it takes unwalked, over the same files. A file's archive holds
/// its references until its manifest is written, and this holds what that
/// costs per segment over a file of a quarter of a million (FR-ARCH-002).
/// </summary>
/// <remarks>
/// The measurement is the heap after a compacting collection, less what the
/// collector reports as fragmentation, net of one taken once the session has
/// warmed up. A collection that only sweeps leaves free space between live
/// objects, and how much depends on the platform and the moment, so reading
/// without compacting measured the collector as much as the session. It is
/// process-wide, so the class runs alone.
/// </remarks>
[DoNotParallelize]
[TestClass]
public sealed class SessionRetentionTests : ArchiveTestHarness
{
    private const int WarmUpFiles = 1_000;
    private const int MeasuredFiles = 100_000;
    private const int FileBytes = 512;

    /// <summary>
    /// What a session may keep per record it has stored. Once a record's blob
    /// is uploaded, its entry in the blob's record table and its claim in the
    /// session's written set both wait in the session's spool (ADR-0201), so
    /// what stays is the blob's own identity, shared by every record in it.
    /// </summary>
    private const double BytesPerStoredRecord = 16;

    private const int TreeFiles = 8;
    private const int SegmentsPerFile = 1_024;
    private const int SegmentBytes = 64 * 1024;

    /// <summary>
    /// What a tree snapshot may keep per segment its files reference. Once a
    /// file's manifest is written, its references and content identifiers wait
    /// in the session's spool (ADR-0201), so what stays is the file's own
    /// result, shared by every segment in it. A reference kept in memory is 48
    /// bytes and a content identifier 32, so either alone exceeds this.
    /// </summary>
    private const double BytesPerReferencedSegment = 16;

    /// <summary>
    /// How many times the tree's result may be released before the least
    /// figure stands. Whatever else the process lets go of between a
    /// release's two readings is counted as the result's: a pooled array
    /// trimmed, say, or a retiring thread's caches. That only ever raises a
    /// release's figure, and it comes when it comes, while what the result
    /// keeps it keeps in every release; so the least of them is what it kept.
    /// </summary>
    private const int TreeReleases = 3;

    /// <summary>
    /// A file of four times as many segments as a session holds of one file
    /// at once, and a hundred more, so that what stays in memory while it
    /// is archived is a small part of a chunk however the file falls.
    /// </summary>
    private const int ArchivedSegments = (4 * ArchiveSession.ReferencesHeldPerFile) + 100;

    /// <summary>
    /// What a session may keep per segment of a file it has archived, before
    /// its manifest is written. A reference kept in memory is 48 bytes, a
    /// content identifier 32 and a hole 16, and the file has a hole after each
    /// segment, so any of the three kept for each reaches this: past the chunk
    /// a session holds, a file's references, identifiers and holes wait in its
    /// spool (ADR-0201 Amendments 3 and 6).
    /// </summary>
    private const double BytesPerArchivedSegment = 16;

    /// <summary>
    /// A tree of many small files, each a record of its own, in folders of a
    /// hundred: what a snapshot keeps for each file it captures is measured,
    /// not what each segment or record costs.
    /// </summary>
    private const int CapturedFiles = 20_000;

    private const int CapturedFileBytes = 64;

    /// <summary>
    /// What a tree snapshot may keep per file it captured, once it has
    /// published. A file's path alone, kept as a string, is more than this,
    /// and so is its manifest's entry in a metadata blob's record table.
    /// </summary>
    private const double BytesPerCapturedFile = 16;

    /// <summary>
    /// What a tree snapshot's walk may hold per file it walks, while it runs:
    /// how its heap grows from one point in the walk to a later one, so that
    /// what the walk holds once, whatever its size, is not counted. A file's
    /// path alone, kept as a string, is more than this.
    /// </summary>
    private const double BytesPerWalkedFile = 16;

    /// <summary>
    /// What a tree snapshot's walk may hold per folder it walks, while it
    /// runs, read as <see cref="BytesPerWalkedFile"/> is over a walk of a file
    /// a folder. A folder's tree identifier alone, kept in memory, is twice
    /// this, and its access time with its tree's identifier more again.
    /// </summary>
    private const double BytesPerWalkedFolder = 16;

    /// <summary>
    /// What a run told what changed may hold for each entry of the folders it
    /// takes as the snapshot before held them, between deciding so and the walk
    /// taking them. An entry's name alone, kept as a string, is more than this.
    /// </summary>
    private const double BytesPerReusedEntry = 16;

    /// <summary>The files walked before the walk's first reading, and before its second.</summary>
    private const int WalkedBeforeFirstReading = CapturedFiles / 4;

    private const int WalkedBeforeSecondReading = CapturedFiles * 3 / 4;

    /// <summary>The large object heap's place in <see cref="GCMemoryInfo.GenerationInfo"/>.</summary>
    private const int LargeObjectHeap = 3;

    [TestMethod]
    public async Task ASession_KeepsLittleInMemoryForEachRecordItHasStored()
    {
        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        var template = new byte[FileBytes];
        new Random(20261128).NextBytes(template);

        var session = archiver.OpenSession();
        await using (session)
        {
            await ArchiveFilesAsync(session, template, 0, WarmUpFiles);
            var baseline = Settled();

            await ArchiveFilesAsync(session, template, WarmUpFiles, WarmUpFiles + MeasuredFiles);
            var after = Settled();
            var perRecord = (after.Live - baseline.Live) / (double)MeasuredFiles;

            Assert.IsLessThan(
                BytesPerStoredRecord,
                perRecord,
                string.Create(CultureInfo.InvariantCulture,
                    $"the session kept {perRecord:f1} bytes for each of {MeasuredFiles} stored records (heap {baseline.Heap} then {after.Heap} bytes, fragmented {baseline.Fragmented} then {after.Fragmented})"));
        }
    }

    [TestMethod]
    public async Task ATreeSnapshot_KeepsLittleInMemoryForEachSegmentItsFilesReference()
    {
        // Every segment of every file is the same, so the snapshot stores one
        // and references it eight thousand times: the references are what is
        // measured, not what storing costs.
        var content = new byte[SegmentsPerFile * SegmentBytes];
        var source = new FakeFileSystemSource();
        for (var file = 0; file < TreeFiles; file++)
        {
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"data/{file:d2}.bin"), content);
        }

        const int segments = TreeFiles * SegmentsPerFile;
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        List<string> releases = [];
        var perSegment = double.PositiveInfinity;
        for (var release = 0; release < TreeReleases && perSegment >= BytesPerReferencedSegment; release++)
        {
            // Each release publishes the same tree afresh, into a store and a
            // catalogue of its own, so none reuses what one before it stored.
            var store = new LocalFileSystemObjectStore(
                Path.Combine(StoreRoot, release.ToString(CultureInfo.InvariantCulture)));
            using var catalogue = CatalogueDb.Open(
                Path.Combine(SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"catalogue-{release}.db")), Repo);
            var (held, result) = await PublishTreeAsync(
                source, store, keys, credential, catalogue,
                release.ToString(CultureInfo.InvariantCulture), TreeFiles, (long)TreeFiles * SegmentsPerFile * SegmentBytes);
            for (var attempt = 0; result.IsAlive && attempt < 50; attempt++)
            {
                await Task.Delay(20);
                _ = Settled();
            }

            var after = Settled();
            Assert.IsFalse(result.IsAlive, "the measurement needs the published result to be gone");

            var released = (held.Live - after.Live) / (double)segments;
            perSegment = Math.Min(perSegment, released);
            releases.Add(string.Create(CultureInfo.InvariantCulture,
                $"{released:f1} (heap {held.Heap} then {after.Heap} bytes, large objects {held.LargeObjects} then {after.LargeObjects}, fragmented {held.Fragmented} then {after.Fragmented})"));
        }

        // The files' content is the source's, not the snapshot's, and is in
        // every reading.
        GC.KeepAlive(source);

        Assert.IsLessThan(
            BytesPerReferencedSegment,
            perSegment,
            string.Create(CultureInfo.InvariantCulture,
                $"the snapshot kept at least {perSegment:f1} bytes for each of {segments} segments its files reference, in every release: {string.Join("; ", releases)}"));
    }

    [TestMethod]
    public async Task ATreeSnapshot_KeepsLittleInMemoryForEachFileItCaptured()
    {
        // Each file differs from every other in its first four bytes, so each
        // is a record and a manifest of its own.
        var source = new FakeFileSystemSource();
        for (var file = 0; file < CapturedFiles; file++)
        {
            var content = new byte[CapturedFileBytes];
            BinaryPrimitives.WriteInt32LittleEndian(content, file);
            source.AddFile(
                string.Create(CultureInfo.InvariantCulture, $"tree/{file / 100:d3}/{file:d5}.bin"), content);
        }

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        List<string> releases = [];
        var perFile = double.PositiveInfinity;
        for (var release = 0; release < TreeReleases && perFile >= BytesPerCapturedFile; release++)
        {
            var store = new LocalFileSystemObjectStore(
                Path.Combine(StoreRoot, string.Create(CultureInfo.InvariantCulture, $"files-{release}")));
            using var catalogue = CatalogueDb.Open(
                Path.Combine(SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"files-catalogue-{release}.db")), Repo);
            var (held, result) = await PublishTreeAsync(
                source, store, keys, credential, catalogue,
                string.Create(CultureInfo.InvariantCulture, $"files-{release}"), CapturedFiles, (long)CapturedFiles * CapturedFileBytes);
            for (var attempt = 0; result.IsAlive && attempt < 50; attempt++)
            {
                await Task.Delay(20);
                _ = Settled();
            }

            var after = Settled();
            Assert.IsFalse(result.IsAlive, "the measurement needs the published result to be gone");

            var released = (held.Live - after.Live) / (double)CapturedFiles;
            perFile = Math.Min(perFile, released);
            releases.Add(string.Create(CultureInfo.InvariantCulture,
                $"{released:f1} (heap {held.Heap} then {after.Heap} bytes, large objects {held.LargeObjects} then {after.LargeObjects}, fragmented {held.Fragmented} then {after.Fragmented})"));
        }

        GC.KeepAlive(source);

        Assert.IsLessThan(
            BytesPerCapturedFile,
            perFile,
            string.Create(CultureInfo.InvariantCulture,
                $"the snapshot kept at least {perFile:f1} bytes for each of {CapturedFiles} files it captured, in every release: {string.Join("; ", releases)}"));
    }

    [TestMethod]
    public async Task ATreeSnapshotsWalk_HoldsLittleInMemoryForEachFileItHasWalked()
    {
        // The same tree of small files, each a record, a manifest and a hint
        // of its own. The fake source keeps no record of what it opens, which
        // would be a path a file.
        var source = new FakeFileSystemSource { RecordsOpenedPaths = false };
        for (var file = 0; file < CapturedFiles; file++)
        {
            var content = new byte[CapturedFileBytes];
            BinaryPrimitives.WriteInt32LittleEndian(content, file);
            source.AddFile(
                string.Create(CultureInfo.InvariantCulture, $"tree/{file / 100:d3}/{file:d5}.bin"), content);
        }

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        List<string> readings = [];
        var perFile = double.PositiveInfinity;
        for (var release = 0; release < TreeReleases && perFile >= BytesPerWalkedFile; release++)
        {
            var store = new LocalFileSystemObjectStore(
                Path.Combine(StoreRoot, string.Create(CultureInfo.InvariantCulture, $"walk-{release}")));
            using var catalogue = CatalogueDb.Open(
                Path.Combine(SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"walk-catalogue-{release}.db")), Repo);
            var walk = new WalkReadings(source);
            var published = await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(
                    SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"sequence-walk-{release}.txt")))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
                .PublishAsync(TreeJob(source) with { PauseGate = walk }, CancellationToken.None);
            Assert.AreEqual(CapturedFiles, published.FileCount);
            Assert.IsTrue(walk.LaterFiles > walk.EarlierFiles, "the walk was read twice, files apart");

            var held = (walk.Later.Live - walk.Earlier.Live) / (double)(walk.LaterFiles - walk.EarlierFiles);
            perFile = Math.Min(perFile, held);
            readings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{held:f1} (heap {walk.Earlier.Heap} at {walk.EarlierFiles} files then {walk.Later.Heap} at {walk.LaterFiles}, large objects {walk.Earlier.LargeObjects} then {walk.Later.LargeObjects})"));
        }

        GC.KeepAlive(source);

        Assert.IsLessThan(
            BytesPerWalkedFile,
            perFile,
            string.Create(CultureInfo.InvariantCulture,
                $"the walk held at least {perFile:f1} bytes for each file it walked, from a quarter to three quarters of its {CapturedFiles}, in every release: {string.Join("; ", readings)}"));
    }

    [TestMethod]
    public async Task ATreeSnapshotsWalk_HoldsLittleInMemoryForEachFolderItHasWalked()
    {
        // As many folders as the walk above has files, a file in each, in
        // folders of a hundred, and each folder stating the time it was last
        // read, which its tree carries and the catalogue records (ADR-0153).
        // The gate counts the files the walk opens, so here it counts folders
        // too, give or take one in a hundred. The fake source keeps no record
        // of what it opens or lists, which would be a path a file or folder.
        var source = new FakeFileSystemSource { RecordsOpenedPaths = false, RecordsListedFolders = false };
        source.Folders[string.Empty] = new EntryMetadata { ModifiedAt = 1_722_000_000_000, AccessedAt = 1_722_000_000_000 };
        source.Folders["tree"] = new EntryMetadata { ModifiedAt = 1_722_000_000_000, PosixMode = 0x1ED, AccessedAt = 1_722_000_000_000 };
        for (var folder = 0; folder < CapturedFiles; folder++)
        {
            var parent = string.Create(CultureInfo.InvariantCulture, $"tree/{folder / 100:d3}");
            source.Folders.TryAdd(parent, new EntryMetadata
            {
                ModifiedAt = 1_722_000_000_000, PosixMode = 0x1ED, AccessedAt = 1_722_000_000_000,
            });

            var path = string.Create(CultureInfo.InvariantCulture, $"{parent}/{folder:d5}");
            source.Folders[path] = new EntryMetadata
            {
                ModifiedAt = 1_722_000_000_000, PosixMode = 0x1ED, AccessedAt = 1_722_000_000_000 + (ulong)folder,
            };

            var content = new byte[CapturedFileBytes];
            BinaryPrimitives.WriteInt32LittleEndian(content, folder);
            source.AddFile(path + "/file.bin", content);
        }

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        List<string> readings = [];
        var perFolder = double.PositiveInfinity;
        for (var release = 0; release < TreeReleases && perFolder >= BytesPerWalkedFolder; release++)
        {
            var store = new LocalFileSystemObjectStore(
                Path.Combine(StoreRoot, string.Create(CultureInfo.InvariantCulture, $"folders-{release}")));
            using var catalogue = CatalogueDb.Open(
                Path.Combine(SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"folders-catalogue-{release}.db")), Repo);
            var walk = new WalkReadings(source);
            var published = await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(
                    SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"sequence-folders-{release}.txt")))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
                .PublishAsync(TreeJob(source) with { PauseGate = walk }, CancellationToken.None);
            Assert.AreEqual(CapturedFiles, published.FileCount);
            Assert.IsTrue(walk.LaterFiles > walk.EarlierFiles, "the walk was read twice, folders apart");

            var held = (walk.Later.Live - walk.Earlier.Live) / (double)(walk.LaterFiles - walk.EarlierFiles);
            perFolder = Math.Min(perFolder, held);
            readings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{held:f1} (heap {walk.Earlier.Heap} at {walk.EarlierFiles} folders then {walk.Later.Heap} at {walk.LaterFiles}, large objects {walk.Earlier.LargeObjects} then {walk.Later.LargeObjects})"));
        }

        GC.KeepAlive(source);

        Assert.IsLessThan(
            BytesPerWalkedFolder,
            perFolder,
            string.Create(CultureInfo.InvariantCulture,
                $"the walk held at least {perFolder:f1} bytes for each folder it walked, from a quarter to three quarters of its {CapturedFiles}, in every release: {string.Join("; ", readings)}"));
    }

    [TestMethod]
    public async Task ARunToldWhatChanged_HoldsLittleInMemoryForEachEntryOfTheFoldersItTakesUnwalked()
    {
        // The same tree of small files in folders of a hundred, and a folder
        // beside it the second run is told changed. Everything else that run
        // takes as the first snapshot held it, which the counting pass
        // decides before the walk takes it (ADR-0186).
        var source = new FakeFileSystemSource { RecordsOpenedPaths = false, RecordsListedFolders = false };
        for (var file = 0; file < CapturedFiles; file++)
        {
            var content = new byte[CapturedFileBytes];
            BinaryPrimitives.WriteInt32LittleEndian(content, file);
            source.AddFile(
                string.Create(CultureInfo.InvariantCulture, $"tree/{file / 100:d3}/{file:d5}.bin"), content);
        }

        source.AddFile("changed/now.bin", [1, 2, 3]);

        // A folder's entries and its own entry in the folder above.
        const int ReusedEntries = CapturedFiles + (CapturedFiles / 100);

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        List<string> readings = [];
        var perEntry = double.PositiveInfinity;
        for (var release = 0; release < TreeReleases && perEntry >= BytesPerReusedEntry; release++)
        {
            var store = new LocalFileSystemObjectStore(
                Path.Combine(StoreRoot, string.Create(CultureInfo.InvariantCulture, $"reuse-{release}")));
            using var catalogue = CatalogueDb.Open(
                Path.Combine(SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"reuse-catalogue-{release}.db")), Repo);
            PublicationOrchestrator Orchestrator() => new(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(
                    SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"sequence-reuse-{release}.txt")))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue);

            var first = TreeJob(source);
            await Orchestrator().PublishAsync(first, CancellationToken.None);

            // The second run counts, then walks: the heap as each starts. What
            // grows between is what deciding the reuse keeps until the walk.
            // The fake counts its walks over its life, so these are counted
            // here, from the second run's first.
            (long Live, long Heap, long LargeObjects, long Fragmented) counting = default, walking = default;
            var walked = 0;
            source.WhenWalked = _ =>
            {
                if (walked++ == 0)
                {
                    counting = Settled();
                }
                else if (walked == 2)
                {
                    walking = Settled();
                }
            };

            var second = await Orchestrator().PublishAsync(
                TreeJob(source) with
                {
                    SnapshotId = Enumerable.Repeat((byte)0xD7, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_700_000_000,
                    PriorSnapshotId = first.SnapshotId,
                    ParentSnapshots = [first.SnapshotId],
                    ChangedFolders = ["changed"],
                },
                CancellationToken.None);
            source.WhenWalked = null;
            Assert.AreEqual(2, walked, "the second run counted, then walked");
            Assert.AreEqual(1, second.FileCount, "the second run walked only the changed folder's file");
            Assert.AreEqual(1, second.FoldersReused, "the second run took the whole tree as the first held it");

            var held = (walking.Live - counting.Live) / (double)ReusedEntries;
            perEntry = Math.Min(perEntry, held);
            readings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{held:f1} (heap {counting.Heap} as the count began then {walking.Heap} as the walk did, large objects {counting.LargeObjects} then {walking.LargeObjects})"));
        }

        GC.KeepAlive(source);

        Assert.IsLessThan(
            BytesPerReusedEntry,
            perEntry,
            string.Create(CultureInfo.InvariantCulture,
                $"the run held at least {perEntry:f1} bytes for each of the {ReusedEntries} entries it took unwalked, from deciding to the walk, in every release: {string.Join("; ", readings)}"));
    }

    /// <summary>
    /// The heap a quarter of the way through the walk's files and again three
    /// quarters of the way. The walk asks its job's pause gate between scan
    /// events, so the gate reads it where the walk stands; what grows between
    /// the two is what the walk holds for the files walked between them.
    /// </summary>
    private sealed class WalkReadings(FakeFileSystemSource source) : IPauseGate
    {
        // The source is walked once a release, and counts every walk's opens.
        private readonly int _before = source.OpenCount;

        public (long Live, long Heap, long LargeObjects, long Fragmented) Earlier { get; private set; }

        public (long Live, long Heap, long LargeObjects, long Fragmented) Later { get; private set; }

        public int EarlierFiles { get; private set; }

        public int LaterFiles { get; private set; }

        public ValueTask WaitWhilePausedAsync(CancellationToken cancellationToken)
        {
            var walked = source.OpenCount - _before;
            if (EarlierFiles == 0 && walked >= WalkedBeforeFirstReading)
            {
                EarlierFiles = walked;
                Earlier = Settled();
            }
            else if (LaterFiles == 0 && walked >= WalkedBeforeSecondReading)
            {
                LaterFiles = walked;
                Later = Settled();
            }

            return ValueTask.CompletedTask;
        }
    }

    private static SnapshotJob TreeJob(FakeFileSystemSource source) => new()
    {
        Source = source,
        Roots = [new ScanRoot("/")],
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = Enumerable.Repeat((byte)0xD6, 16).ToArray(),
        NowUnixMilliseconds = 1_722_600_000_000,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "fallbackplan-tests/1.0",
    };

    [TestMethod]
    public async Task ASession_KeepsLittleInMemoryForEachSegmentOfAFileItHasArchived()
    {
        // One-byte stretches of data with a hole after each: a file of a
        // quarter of a million segments from half a megabyte. The data
        // repeats every 251 bytes, so its records are few and what is
        // measured is the file's references, not what storing costs.
        var content = new byte[ArchivedSegments * 2];
        for (var stretch = 0; stretch < ArchivedSegments; stretch++)
        {
            content[stretch * 2] = (byte)(1 + (stretch % 251));
        }

        SparseExtent[] holes = [.. Enumerable.Range(0, ArchivedSegments).Select(hole => new SparseExtent((ulong)((hole * 2) + 1), 1))];

        using var keys = CreateKeys();
        var archiver = new FileArchiver(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

        var session = archiver.OpenSession();
        await using (session)
        {
            List<string> releases = [];
            var perSegment = double.PositiveInfinity;
            for (var release = 0; release < TreeReleases && perSegment >= BytesPerArchivedSegment; release++)
            {
                var (held, result) = await ArchiveHeldAsync(session, content, holes);
                for (var attempt = 0; result.IsAlive && attempt < 50; attempt++)
                {
                    await Task.Delay(20);
                    _ = Settled();
                }

                var after = Settled();
                Assert.IsFalse(result.IsAlive, "the measurement needs the archive's result to be gone");

                var released = (held.Live - after.Live) / (double)ArchivedSegments;
                perSegment = Math.Min(perSegment, released);
                releases.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{released:f1} (heap {held.Heap} then {after.Heap} bytes, large objects {held.LargeObjects} then {after.LargeObjects}, fragmented {held.Fragmented} then {after.Fragmented})"));
            }

            // The file's content and holes are the caller's, and are in every
            // reading.
            GC.KeepAlive(content);
            GC.KeepAlive(holes);

            Assert.IsLessThan(
                BytesPerArchivedSegment,
                perSegment,
                string.Create(CultureInfo.InvariantCulture,
                    $"the session kept at least {perSegment:f1} bytes for each of {ArchivedSegments} segments of a file it archived, in every release: {string.Join("; ", releases)}"));
        }
    }

    /// <summary>
    /// Archives the file and reads the heap while its result is held, in a
    /// method of its own, so that once it returns nothing of the caller's
    /// refers to the result.
    /// </summary>
    private static async Task<((long Live, long Heap, long LargeObjects, long Fragmented) Held, WeakReference Result)> ArchiveHeldAsync(
        ArchiveSession session, byte[] content, IReadOnlyList<SparseExtent> holes)
    {
        using var stream = new MemoryStream(content, writable: false);
        var archived = await session.ArchiveSparseFileAsync(stream, holes, content.Length, CancellationToken.None)
            .AsTask().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await Task.Delay(100);

        Assert.HasCount(ArchivedSegments, archived.SegmentReferences);
        return (Settled(), new WeakReference(archived));
    }

    /// <summary>
    /// Publishes the tree and reads the heap while its result is held, in a
    /// method of its own, so that once it returns nothing of the caller's
    /// refers to the result. What the result holds is what the snapshot held
    /// for its files until it published: the same list, handed on.
    /// </summary>
    /// <remarks>
    /// Left to itself, the publication's last step runs the awaiting code on
    /// as part of its own frames, which still refer to what the publication
    /// used (its index entries and source-identity hints among them), so a
    /// reading taken there counts them as the result's. The await yields
    /// instead, and the reading waits for the thread that finished the
    /// publication to unwind.
    /// </remarks>
    private async Task<((long Live, long Heap, long LargeObjects, long Fragmented) Held, WeakReference Result)> PublishTreeAsync(
        FakeFileSystemSource source, LocalFileSystemObjectStore store, RepositoryKeySet keys,
        RepositoryWriteCredential credential, CatalogueDb catalogue, string run, int files, long bytes)
    {
        var sequence = Path.Combine(
            SpoolDirectory, string.Create(CultureInfo.InvariantCulture, $"sequence-{run}.txt"));
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(sequence)),
            SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue);

        var publishing = orchestrator.PublishAsync(new SnapshotJob
        {
            Source = source,
            Roots = [new ScanRoot("/")],
            DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
            BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
            SnapshotId = Enumerable.Repeat((byte)0xD5, 16).ToArray(),
            NowUnixMilliseconds = 1_722_600_000_000,
            DeclaredMaxDurationMs = 3_600_000,
            ExpiryGeneration = 5,
            ClientVersion = "fallbackplan-tests/1.0",
        }, CancellationToken.None);
        var published = await publishing.AsTask().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await Task.Delay(100);

        // Every file archived whole.
        Assert.AreEqual(files, published.FileCount);
        Assert.AreEqual(bytes, published.BytesArchived);
        return (Settled(), new WeakReference(published));
    }

    private static async Task ArchiveFilesAsync(ArchiveSession session, byte[] template, int from, int to)
    {
        for (var index = from; index < to; index++)
        {
            // Each file differs from every other in its first four bytes, so
            // each is a record of its own rather than a reuse of the last.
            var content = template.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(content, index);
            using var stream = new MemoryStream(content, writable: false);
            _ = await session.ArchiveFileAsync(stream, priorVersion: null, CancellationToken.None);
        }
    }

    private static (long Live, long Heap, long LargeObjects, long Fragmented) Settled()
    {
        for (var pass = 0; pass < 2; pass++)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return (
            info.HeapSizeBytes - info.FragmentedBytes,
            info.HeapSizeBytes,
            info.GenerationInfo[LargeObjectHeap].SizeAfterBytes,
            info.FragmentedBytes);
    }
}
