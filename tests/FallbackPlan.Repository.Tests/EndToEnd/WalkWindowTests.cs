using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A tree snapshot's walk archives small files several at a time, up to the
/// concurrency setting, and records them in walk order (ADR-0229 §1–§3;
/// NFR-PERF-002). While one small file is read, archived and its manifest
/// appended, the next is already being read. Each file is recorded as the
/// scanner gave it, so what a snapshot holds is what one file at a time
/// gives: the same trees, the same failures in the same order, and the same
/// versions when the next snapshot finds them unchanged. A small file with
/// alternate streams is captured alone, and a pause asked while files are in
/// flight records them before the run parks (ADR-0229 §8).
/// </summary>
[TestClass]
public sealed class WalkWindowTests : ArchiveTestHarness
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [TestMethod]
    public async Task SmallFilesInAFolder_AreReadSeveralAtATime()
    {
        // Each open waits, a moment at most, for another to be open beside it.
        // One file at a time never has one, so each first open waits out the
        // moment and the most open at once is one; files in flight together
        // meet, and the wait ends at once.
        var source = new FakeFileSystemSource();
        var opening = 0;
        var most = 0;
        for (var at = 0; at < 12; at++)
        {
            var node = source.AddFile($"docs/file-{at:d3}.bin", Incompressible(4_096, at));
            node.OnOpened = _ =>
            {
                var now = Interlocked.Increment(ref opening);
                InterlockedMax(ref most, now);
                SpinWait.SpinUntil(() => Volatile.Read(ref opening) >= 2, TimeSpan.FromMilliseconds(300));
                Interlocked.Decrement(ref opening);
            };
        }

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var published = await PublishAsync(
            source, CreateStore(), keys, credential, concurrency: 4, Path.Combine(SpoolDirectory, "window"), seed: 0x31);

        Assert.AreEqual(12, published.FileCount);
        Assert.IsGreaterThanOrEqualTo(2, Volatile.Read(ref most), "a second small file is read while the first is");
    }

    [TestMethod]
    public async Task SmallFilesWithAlternateStreams_AreEachReadAlone()
    {
        // A file's alternate streams are archived as it is captured, and a
        // stream that cannot be archived is recorded as it is met, so such a
        // file is captured alone, as a large one is. Each open waits, as
        // above, for another beside it, and none ever comes.
        var source = new FakeFileSystemSource();
        var opening = 0;
        var most = 0;
        for (var at = 0; at < 6; at++)
        {
            var node = source.AddFile($"docs/file-{at:d3}.bin", Incompressible(4_096, at));
            node.AlternateStreams["meta"] = Incompressible(100, 50 + at);
            node.OnOpened = _ =>
            {
                var now = Interlocked.Increment(ref opening);
                InterlockedMax(ref most, now);
                SpinWait.SpinUntil(() => Volatile.Read(ref opening) >= 2, TimeSpan.FromMilliseconds(150));
                Interlocked.Decrement(ref opening);
            };
        }

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var published = await PublishAsync(
            source, CreateStore(), keys, credential, concurrency: 4, Path.Combine(SpoolDirectory, "streams"), seed: 0x32);

        Assert.AreEqual(6, published.FileCount);
        Assert.AreEqual(1, Volatile.Read(ref most), "no file with alternate streams is read beside another");
    }

    [TestMethod]
    public async Task APauseAskedWhileFilesAreInFlight_RecordsThemBeforeTheRunParks()
    {
        // The pause is asked once a few files have been opened, while the
        // walk has others in flight. The run parks at a file boundary: every
        // file opened by then has been recorded.
        var source = new FakeFileSystemSource();
        var opened = 0;
        for (var at = 0; at < 24; at++)
        {
            source.AddFile($"docs/file-{at:d3}.bin", Incompressible(4_096, 300 + at)).OnOpened =
                _ => Interlocked.Increment(ref opened);
        }

        var logger = new RecordingLogger();
        var gate = new PausesOnce(
            () => Volatile.Read(ref opened) >= 5,
            () => Volatile.Read(ref opened),
            () => logger.Records.Count(record => record.EventId == FileCapturedEvent));

        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var published = await PublishAsync(
            source, CreateStore(), keys, credential, concurrency: 4, Path.Combine(SpoolDirectory, "pause"), seed: 0x33,
            pauseGate: gate, logger: logger);

        Assert.AreEqual(24, published.FileCount);
        Assert.IsTrue(gate.Parked, "the premise: the run parked");
        Assert.IsGreaterThanOrEqualTo(5, gate.OpenedAtPark);
        Assert.AreEqual(gate.OpenedAtPark, gate.RecordedAtPark, "every file opened before the park was recorded before it");
    }

    [TestMethod]
    public async Task ASnapshotArchivedSeveralAtATime_HoldsWhatOneAtATimeHolds_AndSoDoesTheNext()
    {
        // Small files beside a large one in each folder, two copies of one
        // content in flight together, and files that fail: the trees, the
        // failures in their order, and the next snapshot, which finds most of
        // them unchanged, are the same whichever way the walk took them.
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var one = await PublishTwiceAsync(keys, credential, concurrency: 1);
        var four = await PublishTwiceAsync(keys, credential, concurrency: 4);

        for (var snapshot = 0; snapshot < 2; snapshot++)
        {
            Assert.AreEqual(one[snapshot].RootTreeObjectId, four[snapshot].RootTreeObjectId, $"snapshot {snapshot}'s trees");
            Assert.AreEqual(one[snapshot].ErrorManifestObjectId, four[snapshot].ErrorManifestObjectId, $"snapshot {snapshot}'s error manifest");
            CollectionAssert.AreEqual(
                one[snapshot].Failures.Select(Described).ToList(),
                four[snapshot].Failures.Select(Described).ToList(),
                $"snapshot {snapshot}'s failures, in walk order");
            Assert.AreEqual(one[snapshot].FileCount, four[snapshot].FileCount);
            Assert.AreEqual(one[snapshot].FilesReused, four[snapshot].FilesReused);
        }

        Assert.IsNotEmpty(one[0].Failures, "the premise: some files fail");
        Assert.IsGreaterThan(0, one[1].FilesReused, "the premise: the next snapshot finds files unchanged");
    }

    private async Task<PublishedTreeSnapshot[]> PublishTwiceAsync(
        RepositoryKeySet keys, RepositoryWriteCredential credential, int concurrency)
    {
        var source = new FakeFileSystemSource();
        for (var folder = 0; folder < 3; folder++)
        {
            for (var at = 0; at < 20; at++)
            {
                source.AddFile($"docs/f{folder}/small-{at:d2}.bin", Incompressible(500 + (at * 1_301), (folder * 100) + at));
            }

            source.AddFile($"docs/f{folder}/large.bin", Incompressible(200_000, 900 + folder));
            source.AddFile($"docs/f{folder}/same-a.bin", Incompressible(3_000, 777));
            source.AddFile($"docs/f{folder}/same-b.bin", Incompressible(3_000, 777));
            source.AddFile($"docs/f{folder}/refused.bin", Incompressible(700, 800 + folder)).OpenFailure =
                new UnauthorizedAccessException("refused");
        }

        var root = Path.Combine(StoreRoot, $"c{concurrency}");
        var store = new LocalFileSystemObjectStore(root);
        var spool = Path.Combine(SpoolDirectory, $"c{concurrency}");
        Directory.CreateDirectory(spool);
        using var catalogue = CatalogueDb.Open(Path.Combine(spool, "catalogue.db"), Repo);
        var first = await PublishAsync(source, store, keys, credential, concurrency, spool, seed: 0x41, catalogue);

        for (var folder = 0; folder < 3; folder++)
        {
            var changed = source.AddFile($"docs/f{folder}/small-0{folder}.bin", Incompressible(2_222, 5_000 + folder));
            changed.Metadata = changed.Metadata with { ModifiedAt = 1_722_700_000_000 };
        }

        var second = await PublishAsync(
            source, store, keys, credential, concurrency, spool, seed: 0x42, catalogue, prior: true, now: 1_722_700_000_001);
        return [first, second];
    }

    private static string Described(CaptureFailure failure) =>
        $"{string.Join('/', failure.PathComponents.Select(part => System.Text.Encoding.UTF8.GetString(part.Span)))}: {failure.Reason}";

    private static async Task<PublishedTreeSnapshot> PublishAsync(
        FakeFileSystemSource source,
        IObjectStore store,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        int concurrency,
        string spool,
        byte seed,
        CatalogueDb? catalogue = null,
        bool prior = false,
        ulong now = 1_722_600_000_000,
        IPauseGate? pauseGate = null,
        RecordingLogger? logger = null)
    {
        Directory.CreateDirectory(spool);
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy with { Concurrency = concurrency },
            Repo,
            Writer,
            KeyGeneration.Zero,
            keys,
            credential,
            store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
            spool,
            FormatVersions.SealedDataPlane,
            observer: null,
            catalogue,
            logger: logger);

        using var timeout = new CancellationTokenSource(Patience);
        var job = new SnapshotJob
        {
            Source = source,
            Roots = [new ScanRoot("/")],
            DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
            BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
            SnapshotId = Enumerable.Repeat(seed, 16).ToArray(),
            NowUnixMilliseconds = now,
            DeclaredMaxDurationMs = 3_600_000,
            ExpiryGeneration = 5,
            ClientVersion = "fallbackplan-tests/1.0",
            PauseGate = pauseGate,
        };
        if (prior)
        {
            job = job with
            {
                PriorSnapshotId = Enumerable.Repeat((byte)(seed - 1), 16).ToArray(),
                ParentSnapshots = [Enumerable.Repeat((byte)(seed - 1), 16).ToArray()],
            };
        }

        return await orchestrator.PublishAsync(job, timeout.Token);
    }

    /// <summary>The event a captured file is logged under ("Captured …").</summary>
    private const int FileCapturedEvent = 2010;

    /// <summary>
    /// Asks for a pause once, when <paramref name="when"/> first holds, and
    /// notes what was opened and recorded as the run parks. The run is let go
    /// at once. A pause the walk did not see asked is not parked on, so the
    /// walk's look and its park answer the same question.
    /// </summary>
    private sealed class PausesOnce(Func<bool> when, Func<int> opened, Func<int> recorded) : IPauseGate
    {
        private bool _asked;

        public bool Parked { get; private set; }

        public int OpenedAtPark { get; private set; }

        public int RecordedAtPark { get; private set; }

        public bool IsPaused => !Parked && (_asked = _asked || when());

        public ValueTask WaitWhilePausedAsync(CancellationToken cancellationToken)
        {
            if (_asked && !Parked)
            {
                Parked = true;
                OpenedAtPark = opened();
                RecordedAtPark = recorded();
            }

            return ValueTask.CompletedTask;
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var seen = Volatile.Read(ref target);
        while (value > seen && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
            seen = Volatile.Read(ref target);
        }
    }

    /// <summary>Bytes no compressor shrinks.</summary>
    private static byte[] Incompressible(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }
}
