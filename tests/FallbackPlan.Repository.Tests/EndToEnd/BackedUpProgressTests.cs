using FallbackPlan.Domain;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using Counting = FallbackPlan.TestSupport.CountingObjectStore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a backup says it has backed up (FR-SVC-006, ADR-0088): the plan's
/// bytes and files count only once the store has acknowledged their content,
/// an unchanged file counts at once because its content is already stored, a
/// file that failed is never counted, and the work a publication does after
/// the last byte — the source-identity hints of its new file versions, one
/// pack put before the snapshot record (ADR-0090) — is counted as it lands.
/// </summary>
/// <remarks>
/// The store under the publication holds each data blob's put until the
/// test lets it through, so "read but not yet stored" is a state the test
/// can stand in rather than a race it hopes to catch.
/// </remarks>
[TestClass]
public sealed class BackedUpProgressTests : ArchiveTestHarness
{
    private const int FileBytes = 4096;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private CatalogueDb OpenCatalogue() =>
        CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue.db"), Repo);

    private PublicationOrchestrator CreateOrchestrator(
        IObjectStore store,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        IJobProgressReporter? progress,
        CatalogueDb? catalogue = null) =>
        new(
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
            catalogue,
            progress: progress);

    private static SnapshotJob Job(FakeFileSystemSource source, byte snapshotSeed, ulong now = 1_722_600_000_000) => new()
    {
        Source = source,
        Roots = [new ScanRoot("/")],
        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
        SnapshotId = Enumerable.Repeat(snapshotSeed, 16).ToArray(),
        NowUnixMilliseconds = now,
        DeclaredMaxDurationMs = 3_600_000,
        ExpiryGeneration = 5,
        ClientVersion = "fallbackplan-tests/1.0",
    };

    /// <summary>Bytes no compressor shrinks, so blobs fill at the rate the test counts on.</summary>
    private static byte[] Incompressible(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    [TestMethod]
    public async Task TreePublication_ContentCountsAsBackedUp_OnlyOnceTheStoreHasAcknowledgedIt()
    {
        // A hundred 4 KiB files against 256 KiB blob targets: the first blob
        // seals partway through the walk, the rest ride the blob the flush
        // seals. Both are held at the store.
        var source = new FakeFileSystemSource();
        for (var i = 0; i < 100; i++)
        {
            source.AddFile($"docs/file-{i:d3}.bin", Incompressible(FileBytes, i));
        }

        // The first blob's put reaches the store after the second's, as it
        // may while its upload worker is still forcing it to disk.
        var store = new HeldUploadStore(CreateStore(), laterPutFirst: true);
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var reporter = new RecordingReporter();
        using var timeout = new CancellationTokenSource(Patience);

        var run = CreateOrchestrator(store, keys, credential, reporter)
            .PublishAsync(Job(source, 0x11), CancellationToken.None).AsTask();

        // Every file has been read and the run is flushing — and nothing is
        // backed up, because no blob has been acknowledged.
        var read = await reporter.WaitForAsync(report => report.State == JobState.Uploading, timeout.Token);
        Assert.AreEqual(100L, read.FilesDone);
        Assert.AreEqual(100L * FileBytes, read.TotalBytes);
        Assert.AreEqual(0L, read.BytesBackedUp, "content read but not acknowledged by the store is not backed up");
        Assert.AreEqual(0L, read.FilesBackedUp, "a file read but not acknowledged by the store is not backed up");

        // The first blob lands; the second is still held. What it carried
        // counts, and nothing past it: whole files here, since each 4 KiB
        // file is one segment and segments never straddle a blob.
        await store.WaitForHeldAsync(2, timeout.Token);
        store.ReleaseOldest();
        var partly = await reporter.WaitForAsync(report => report.BytesBackedUp > 0, timeout.Token);
        Assert.IsLessThan(100L * FileBytes, partly.BytesBackedUp!.Value, "the held blob's files must not count");
        Assert.AreEqual(0L, partly.BytesBackedUp.Value % FileBytes, "a one-segment file is counted whole or not at all");
        Assert.AreEqual(JobState.Uploading, partly.State);

        // The files the landed blob carried, and only those: each is one
        // segment of 4 KiB, so the two measures name the same files.
        Assert.AreEqual(partly.BytesBackedUp.Value / FileBytes, partly.FilesBackedUp, "the same files, counted twice over");

        store.ReleaseAll();
        await run;
        Assert.AreEqual(100L * FileBytes, reporter.Reports[^1].BytesBackedUp, "a published run has backed up its whole plan");
        Assert.AreEqual(100L, reporter.Reports[^1].FilesBackedUp, "a published run has backed up every file it planned");
    }

    [TestMethod]
    public async Task IncrementalPublication_AnUnchangedFile_CountsAsBackedUpBeforeAnyUpload()
    {
        // Its content is already at the store, so an unchanged file is
        // backed up the moment the run decides to reuse it — while the one
        // changed file's blob is still held. The changed file is walked
        // first, so its blob is open before the unchanged files are reached:
        // counted in archive order, they would wait behind it.
        var source = new FakeFileSystemSource();
        source.AddFile("docs/a-changed.txt", Incompressible(2_000, 7));
        source.AddFile("docs/big.bin", Incompressible(300_000, 3));
        source.AddFile("docs/small.txt", Incompressible(500, 5));

        var plain = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = OpenCatalogue();
        using var timeout = new CancellationTokenSource(Patience);

        await CreateOrchestrator(plain, keys, credential, progress: null, catalogue)
            .PublishAsync(Job(source, 0xA1), CancellationToken.None);

        var changed = source.AddFile("docs/a-changed.txt", Incompressible(2_500, 9));
        changed.Metadata = changed.Metadata with { ModifiedAt = 1_722_700_000_000 };

        var store = new HeldUploadStore(plain);
        var reporter = new RecordingReporter();
        var run = CreateOrchestrator(store, keys, credential, reporter, catalogue)
            .PublishAsync(
                Job(source, 0xB2, now: 1_722_700_000_001) with
                {
                    PriorSnapshotId = Enumerable.Repeat((byte)0xA1, 16).ToArray(),
                    ParentSnapshots = [Enumerable.Repeat((byte)0xA1, 16).ToArray()],
                },
                CancellationToken.None).AsTask();

        var flushing = await reporter.WaitForAsync(report => report.State == JobState.Uploading, timeout.Token);
        Assert.AreEqual(2L, flushing.FilesReused);
        Assert.AreEqual(303_000L, flushing.TotalBytes);
        Assert.AreEqual(300_500L, flushing.BytesBackedUp, "the two unchanged files, and not the changed one");
        Assert.AreEqual(2L, flushing.FilesBackedUp, "the two unchanged files, and not the changed one");

        store.ReleaseAll();
        await run;
        Assert.AreEqual(303_000L, reporter.Reports[^1].BytesBackedUp);
        Assert.AreEqual(3L, reporter.Reports[^1].FilesBackedUp);
    }

    [TestMethod]
    public async Task TreePublication_AFileThatFailed_IsNeverCountedAsBackedUp()
    {
        // Nothing of it reached the store, so it is not backed up — and
        // its planned bytes still count where it ended, which is what keeps
        // the bytes measure, and the estimate run on it, reaching the plan.
        var source = new FakeFileSystemSource();
        for (var i = 0; i < 5; i++)
        {
            source.AddFile($"docs/file-{i}.bin", Incompressible(FileBytes, i));
        }

        source.AddFile("docs/locked.bin", Incompressible(FileBytes, 99)).OpenFailure =
            new IOException("Injected fault: the file is locked.");

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var reporter = new RecordingReporter();

        await CreateOrchestrator(store, keys, credential, reporter)
            .PublishAsync(Job(source, 0x41), CancellationToken.None);

        var last = reporter.Reports[^1];
        Assert.AreEqual(6L, last.TotalFiles);
        Assert.AreEqual(1L, last.FilesFailed);
        Assert.AreEqual(5L, last.FilesBackedUp, "a file that could not be read is not backed up");
        Assert.AreEqual(6L * FileBytes, last.BytesBackedUp);
    }

    [TestMethod]
    public async Task TreePublication_ItsProgress_NamesTheLastFileItPublished_AndStoresLessThanItReads()
    {
        // Three files of one byte repeated, each its own, which compress to
        // almost nothing: what the run stores is far less than what it reads.
        var source = new FakeFileSystemSource();
        foreach (var (name, fill) in new[] { ("docs/a.bin", (byte)1), ("docs/b.bin", (byte)2), ("docs/c.bin", (byte)3) })
        {
            source.AddFile(name, Enumerable.Repeat(fill, 64 * 1024).ToArray());
        }

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var reporter = new RecordingReporter();

        await CreateOrchestrator(store, keys, credential, reporter)
            .PublishAsync(Job(source, 0x31), CancellationToken.None);

        var last = reporter.Reports[^1];
        Assert.AreEqual("docs/c.bin", last.CurrentFile, "the file the run is on is the last it published");
        Assert.AreEqual(3L * 64 * 1024, last.BytesSeen);
        Assert.IsLessThan(last.BytesSeen, last.BytesStored, "what storing took is not what was read");
    }

    [TestMethod]
    public async Task TreePublication_TheFinishingWork_IsCountedAsItLands()
    {
        // The source-identity hints are written after the last data byte
        // and before the snapshot record: the run's finishing work. Their
        // count appears once there is one, and the run's last report says
        // they all landed.
        var source = new FakeFileSystemSource();
        for (var i = 0; i < 20; i++)
        {
            source.AddFile($"docs/file-{i:d2}.bin", Incompressible(1_000, i));
        }

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var reporter = new RecordingReporter();

        await CreateOrchestrator(store, keys, credential, reporter)
            .PublishAsync(Job(source, 0x21), CancellationToken.None);

        var reports = reporter.Reports;
        Assert.IsTrue(
            reports.TakeWhile(report => report.State != JobState.Publishing).All(report => report.HintsTotal is null),
            "nothing is owed to the finishing count before the run is finishing");
        Assert.Contains(report => report.State == JobState.Publishing && report.HintsTotal == 20L, reports);
        Assert.IsTrue(
            reports.All(report => report.HintsWritten is null || report.HintsWritten <= report.HintsTotal),
            "never more written than owed");

        var last = reports[^1];
        Assert.AreEqual(20L, last.HintsTotal);
        Assert.AreEqual(20L, last.HintsWritten);
    }

    [TestMethod]
    public async Task TreePublication_IdentityHints_AreOnePack_PutBeforeTheSnapshotRecord()
    {
        // A hint per file cost a store round trip per file — minutes on a
        // first backup of a few thousand files, and a request each on a store
        // that charges by the request. One pack names them all (ADR-0090),
        // and the snapshot record still waits for it (06 §11).
        var source = new FakeFileSystemSource();
        for (var i = 0; i < 48; i++)
        {
            source.AddFile($"docs/file-{i:d2}.bin", Incompressible(500, i));
        }

        var store = new Counting(CreateStore());
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        await CreateOrchestrator(store, keys, credential, progress: null)
            .PublishAsync(Job(source, 0x31), CancellationToken.None);

        // The placement hint beside it is no identity hint (ADR-0240).
        var puts = store.PutKeys.ToList();
        var pack = Assert.ContainsSingle(puts.Where(key =>
            key.StartsWith("hints/", StringComparison.Ordinal) && !key.StartsWith("hints/placement/", StringComparison.Ordinal)));
        Assert.IsTrue(pack.StartsWith("hints/identity-pack/", StringComparison.Ordinal), pack);
        Assert.IsLessThan(
            puts.FindIndex(key => key.StartsWith("snapshots/", StringComparison.Ordinal)),
            puts.IndexOf(pack),
            "the snapshot record went out before the hints");
    }

    /// <summary>Keeps every report, in order, and lets a test wait for one.</summary>
    private sealed class RecordingReporter : IJobProgressReporter
    {
        private readonly List<JobProgress> _reports = [];
        private readonly List<(Func<JobProgress, bool> Predicate, TaskCompletionSource<JobProgress> Seen)> _waiters = [];

        public IReadOnlyList<JobProgress> Reports
        {
            get
            {
                lock (_reports)
                {
                    return [.. _reports];
                }
            }
        }

        public void Report(JobProgress progress)
        {
            lock (_reports)
            {
                _reports.Add(progress);
                foreach (var waiter in _waiters.Where(waiter => waiter.Predicate(progress)).ToList())
                {
                    _waiters.Remove(waiter);
                    waiter.Seen.TrySetResult(progress);
                }
            }
        }

        /// <summary>The first report, past or future, that satisfies <paramref name="predicate"/>.</summary>
        public Task<JobProgress> WaitForAsync(Func<JobProgress, bool> predicate, CancellationToken cancellationToken)
        {
            lock (_reports)
            {
                var seen = _reports.FirstOrDefault(predicate);
                if (seen is not null)
                {
                    return Task.FromResult(seen);
                }

                var waiter = new TaskCompletionSource<JobProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((predicate, waiter));
                return waiter.Task.WaitAsync(cancellationToken);
            }
        }
    }

    /// <summary>
    /// Holds every data blob's put until the test lets it through. Every other
    /// object passes straight through. Asked to, it lets the first data blob's
    /// put arrive only after another has.
    /// </summary>
    /// <remarks>
    /// Puts arrive in whatever order the upload workers reach the store, and
    /// what is backed up is counted only up to the oldest blob still
    /// unacknowledged, so the blob let through first is the one sealed first,
    /// by the counter its envelope carries, not the one that arrived first.
    /// </remarks>
    private sealed class HeldUploadStore(IObjectStore inner, bool laterPutFirst = false) : IObjectStore
    {
        private readonly List<(ulong Counter, TaskCompletionSource Hold)> _held = [];
        private bool _open;
        private int _arrived;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public async Task WaitForHeldAsync(int count, CancellationToken cancellationToken)
        {
            while (true)
            {
                lock (_held)
                {
                    if (_held.Count >= count)
                    {
                        return;
                    }
                }

                await Task.Delay(10, cancellationToken);
            }
        }

        public void ReleaseOldest()
        {
            lock (_held)
            {
                _held.Where(held => !held.Hold.Task.IsCompleted).MinBy(held => held.Counter).Hold.TrySetResult();
            }
        }

        public void ReleaseAll()
        {
            lock (_held)
            {
                _open = true;
                foreach (var (_, hold) in _held)
                {
                    hold.TrySetResult();
                }
            }
        }

        public async ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("blobs/data/", StringComparison.Ordinal))
            {
                if (laterPutFirst && Interlocked.Exchange(ref _arrived, 1) == 0)
                {
                    await WaitForHeldAsync(1, cancellationToken);
                }

                var head = new byte[BlobEnvelope.MaxLength];
                await using (var content = await openContent(cancellationToken))
                {
                    await content.ReadExactlyAsync(head, cancellationToken);
                }

                var counter = BlobEnvelope.Parse(head).BlobCounter;
                TaskCompletionSource? hold = null;
                lock (_held)
                {
                    if (!_open)
                    {
                        hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        _held.Add((counter, hold));
                    }
                }

                if (hold is not null)
                {
                    await hold.Task.WaitAsync(cancellationToken);
                }
            }

            return await inner.PutAsync(key, openContent, conditions, cancellationToken);
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(
            ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(
            ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
