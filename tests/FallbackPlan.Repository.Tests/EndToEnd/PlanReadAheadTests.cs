using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore plan reads up to eight of its manifests at once, within the
/// largest metadata object's bytes, and judges each in plan order, so it names
/// the same files missing and archived, in the same order, as a plan that
/// reads one manifest at a time (FR-RST-003; NFR-PERF-001).
/// </summary>
/// <remarks>
/// <para>
/// A plan decodes every manifest it names to find the segments it needs, and
/// each manifest is a ranged read of its own. Read one after another, a plan
/// of a whole snapshot through an object store waited out a round trip for
/// every file and folder in it before a person saw what the restore would do.
/// The run itself reads its manifests coalesced and ahead of itself
/// (ADR-0231); its plan did not.
/// </para>
/// <para>
/// A batch's readers are kept open until its reads are done. The plan keeps
/// a bounded number of metadata blobs open, and one a batch is reading from
/// may be the one the batch's next blob pushes out; read through a reader
/// already closed, a manifest does not decrypt, and its file would drop out
/// of the plan without being named missing.
/// </para>
/// </remarks>
[TestClass]
public sealed class PlanReadAheadTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xA1, 16).ToArray();

    [TestMethod]
    public async Task APlan_ReadsEightManifestsAtOnce_AndNoMore_AndSaysWhatAPlanReadingOneAtATimeSays()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(64));
        using (keys)
        using (catalogue)
        {
            var oneWide = new ManifestReadGauge(new LatentObjectStore(store, TimeSpan.FromMilliseconds(5)));
            var one = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, oneWide, Repo, keys, held: null, manifestsInFlight: 1,
                manifestBytesInFlight: ListingReadAhead.DefaultBytesInFlight,
                manifestRunBytes: 0, manifestBridgeBytes: 0,
                blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);

            var eightWide = new ManifestReadGauge(new LatentObjectStore(store, TimeSpan.FromMilliseconds(30)));
            var eight = await EachAloneAsync(catalogue, plan, eightWide, keys);

            Assert.AreEqual(1, oneWide.PeakHeld);
            Assert.AreEqual(8, eightWide.PeakHeld, "a plan reads eight manifests at once, and no more");
            AssertSays(one, eight);
            Assert.HasCount(plan.Items.Count, eight.Facts, "every manifest was read");
        }
    }

    [TestMethod]
    public async Task APlan_HoldsNoMoreManifestBytesThanItsBudget_AndReadsOneLargerThanItAlone()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            // Each file's manifest is a few bytes longer than the one before,
            // so three of the largest fit where four of the smallest do not.
            var largest = plan.Items
                .Where(item => item.Kind == EntryKind.File)
                .Max(item => RecordFraming.MaxRecordLength(catalogue.ResolveLocation(item.ObjectId)!.StoredLength));
            var three = new ManifestReadGauge(new LatentObjectStore(store, TimeSpan.FromMilliseconds(30)));
            var withinThree = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, three, Repo, keys, held: null, manifestsInFlight: 8,
                manifestBytesInFlight: 3 * largest,
                manifestRunBytes: 0, manifestBridgeBytes: 0,
                blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);

            var single = new ManifestReadGauge(new LatentObjectStore(store, TimeSpan.FromMilliseconds(5)));
            var withinOne = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, single, Repo, keys, held: null, manifestsInFlight: 8,
                manifestBytesInFlight: 1,
                manifestRunBytes: 0, manifestBridgeBytes: 0,
                blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);

            Assert.AreEqual(3, three.PeakHeld, "three manifests fit the budget; a fourth does not");
            Assert.AreEqual(1, single.PeakHeld, "a manifest larger than the budget is read alone");
            AssertSays(withinThree, withinOne);
            Assert.HasCount(plan.Items.Count, withinOne.Facts, "a manifest larger than the budget is still read");
        }
    }

    [TestMethod]
    public async Task TheFilesAPlanNamesMissing_AreInPlanOrder_ThoughItsReadsAnswerLastFirst()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(20));
        using (keys)
        using (catalogue)
        {
            // Every file's content gone: each is named missing as its
            // manifest is judged, so the order they are named in is the
            // order they were judged in.
            Directory.Delete(Path.Combine(StoreRoot, "blobs", "data"), recursive: true);
            var reversing = new LastFirstStore(store);
            var probed = await EachAloneAsync(catalogue, plan, reversing, keys);

            Assert.IsGreaterThan(1, reversing.PeakHeld, "the premise: a batch's reads were held together");
            CollectionAssert.AreEqual(
                plan.Items.Where(item => item.Kind == EntryKind.File).Select(item => item.Path).ToArray(),
                probed.Missing.ToArray());
        }
    }

    [TestMethod]
    public async Task AReaderPushedOutWhileItsBatchReads_StillServesTheBatch()
    {
        // Each backup adds one file, so each file's manifest sits in a
        // metadata blob of its own, and the first backup's two files share
        // one: more blobs than the plan keeps open.
        var (plan, catalogue, store, keys) = await PublishInTurnsAsync(34);
        using (keys)
        using (catalogue)
        {
            var files = plan.Items.Where(item => item.Kind == EntryKind.File).ToList();
            var blobOf = files.ToDictionary(item => item.Path, item => catalogue.ResolveLocation(item.ObjectId)!.BlobId);
            Assert.HasCount(34, blobOf.Values.Distinct(), "the premise: 34 metadata blobs among 35 files");

            // The first backup's first file, then one file from each of the
            // next 31 blobs: 32 blobs open, the first the oldest. The next
            // batch asks the first blob again for its second file, then a
            // blob not yet open, which pushes the first out.
            var first = files.Where(item => item.Path.StartsWith("docs/f000", StringComparison.Ordinal)).ToList();
            Assert.HasCount(2, first, "the premise: the first backup's two files");
            var others = files.Except(first).OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
            var order = new List<RestorePlanItem> { first[0] };
            order.AddRange(others.Take(31));
            order.Add(first[1]);
            order.AddRange(others.Skip(31));
            order.AddRange(plan.Items.Where(item => item.Kind != EntryKind.File));
            var reordered = plan with { Items = order };

            var probed = await RestoreBlobSet.ResolveAsync(catalogue, reordered, store, Repo, keys, CancellationToken.None);

            Assert.IsEmpty(probed.Missing);
            Assert.IsTrue(
                probed.Facts.ContainsKey(first[1].ObjectId),
                "the file whose blob was pushed out while its batch read it is still read");
            Assert.HasCount(reordered.Items.Count, probed.Facts);
        }
    }

    [TestMethod]
    public async Task AFailedManifestRead_IsThrownOnlyOnceEveryReadOfItsBatchHasAnswered()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(8));
        using (keys)
        using (catalogue)
        {
            // The first file's manifest read is refused from the call; every
            // other manifest read is held before it is answered.
            var offsets = plan.Items
                .Select(item => (long)catalogue.ResolveLocation(item.ObjectId)!.PhysicalOffset)
                .ToList();
            var refused = (long)catalogue.ResolveLocation(plan.Items.First(item => item.Kind == EntryKind.File).ObjectId)!
                .PhysicalOffset;
            var failing = new FailingStore(
                store, refused, [.. offsets.Where(offset => offset != refused)], TimeSpan.FromMilliseconds(400));

            await Assert.ThrowsExactlyAsync<IOException>(async () =>
                await EachAloneAsync(catalogue, plan, failing, keys));

            Assert.IsGreaterThan(0, failing.Answered, "the premise: the batch's other reads were sent");
            Assert.AreEqual(0, failing.Held, "no read the plan sent was still running once it had thrown");
        }
    }

    /// <summary>
    /// The plan with each manifest read alone, as these tests count the reads
    /// a batch holds at once: a run of several in one read is
    /// <see cref="PlanManifestRunTests"/>'s.
    /// </summary>
    private static ValueTask<RestoreBlobSetResult> EachAloneAsync(
        CatalogueDb catalogue, RestorePlan plan, IObjectStore store, RepositoryKeySet keys) =>
        RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, Repo, keys, held: null, manifestsInFlight: ListingReadAhead.DefaultInFlight,
            manifestBytesInFlight: ListingReadAhead.DefaultBytesInFlight, manifestRunBytes: 0, manifestBridgeBytes: 0,
            blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);

    private static void AssertSays(RestoreBlobSetResult expected, RestoreBlobSetResult actual)
    {
        CollectionAssert.AreEqual(expected.Missing.ToArray(), actual.Missing.ToArray());
        CollectionAssert.AreEqual(expected.Archived.ToArray(), actual.Archived.ToArray());
        CollectionAssert.AreEquivalent(expected.Blobs.ToArray(), actual.Blobs.ToArray());
        CollectionAssert.AreEquivalent(expected.Facts.Keys.ToArray(), actual.Facts.Keys.ToArray());
        Assert.AreEqual(expected.ReadBytes, actual.ReadBytes);
    }

    private static FakeFileSystemSource Files(int count)
    {
        var source = new FakeFileSystemSource();
        for (var i = 0; i < count; i++)
        {
            source.AddFile($"docs/f{i:D3}.txt", System.Text.Encoding.UTF8.GetBytes($"file {i} " + new string('x', 200 + i)));
        }

        return source;
    }

    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, IObjectStore Store, RepositoryKeySet Keys)> PublishAsync(
        FakeFileSystemSource source)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "plan.db"), Repo);
        await PublishOnceAsync(store, keys, catalogue, source, SnapshotId);
        var plan = RestorePlanner.Plan(catalogue, SnapshotId, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, IObjectStore Store, RepositoryKeySet Keys)> PublishInTurnsAsync(
        int backups)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "plan.db"), Repo);
        var source = new FakeFileSystemSource();
        source.AddFile("docs/f000a.txt", System.Text.Encoding.UTF8.GetBytes("the first backup's first file"));
        source.AddFile("docs/f000b.txt", System.Text.Encoding.UTF8.GetBytes("the first backup's second file"));
        byte[] snapshot = [];
        for (var turn = 0; turn < backups; turn++)
        {
            if (turn > 0)
            {
                source.AddFile($"docs/f{turn:D3}.txt", System.Text.Encoding.UTF8.GetBytes($"added by backup {turn}"));
            }

            snapshot = Enumerable.Repeat((byte)(0x10 + turn), 16).ToArray();
            await PublishOnceAsync(store, keys, catalogue, source, snapshot);
        }

        var plan = RestorePlanner.Plan(catalogue, snapshot, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    private async Task PublishOnceAsync(
        IObjectStore store, RepositoryKeySet keys, CatalogueDb catalogue, FakeFileSystemSource source, byte[] snapshotId)
    {
        using var credential = CreateCredential();
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
            .PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = snapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "plan-read-ahead-tests/1.0",
                },
                CancellationToken.None);
    }

    /// <summary>
    /// Answers each run of eight ranged reads of a metadata blob last first:
    /// the first of a run is held longest, the eighth shortest.
    /// </summary>
    private sealed class LastFirstStore(IObjectStore inner) : IObjectStore
    {
        private int _sent;
        private int _held;
        private int _peak;

        public int PeakHeld => Volatile.Read(ref _peak);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is null || !key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }

            var place = (Interlocked.Increment(ref _sent) - 1) % 8;
            var held = Interlocked.Increment(ref _held);
            InterlockedMax(ref _peak, held);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(30 * (8 - place)), cancellationToken);
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _held);
            }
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

    /// <summary>
    /// Counts the reads held at once through the store it wraps, all but a
    /// blob's envelope, which an open asks for beside its footer (ADR-0257).
    /// No manifest is at offset 0, so what it counts is a plan's manifests and
    /// its opens' other reads, each of which an open asks for alone.
    /// </summary>
    private sealed class ManifestReadGauge(IObjectStore inner) : IObjectStore
    {
        private int _held;
        private int _peak;

        public int PeakHeld => Volatile.Read(ref _peak);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is { Offset: 0 })
            {
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }

            InterlockedMax(ref _peak, Interlocked.Increment(ref _held));
            try
            {
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _held);
            }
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

    /// <summary>
    /// Refuses the manifest read at one offset from the call itself, and
    /// holds those at the others before answering them, counting the reads
    /// held and answered.
    /// </summary>
    private sealed class FailingStore(IObjectStore inner, long refused, HashSet<long> heldAt, TimeSpan hold) : IObjectStore
    {
        private int _held;
        private int _answered;

        public int Held => Volatile.Read(ref _held);

        public int Answered => Volatile.Read(ref _answered);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is not { } read || !key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                return inner.OpenReadAsync(key, range, cancellationToken);
            }

            if (read.Offset == refused)
            {
                throw new IOException("Injected fault: a manifest read failed.");
            }

            return heldAt.Contains(read.Offset) ? HeldAsync(key, range, cancellationToken) : inner.OpenReadAsync(key, range, cancellationToken);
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

        private async ValueTask<OpenReadResult> HeldAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _held);
            try
            {
                await Task.Delay(hold, CancellationToken.None);
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _held);
                Interlocked.Increment(ref _answered);
            }
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var seen = Volatile.Read(ref target);
        while (value > seen)
        {
            var was = Interlocked.CompareExchange(ref target, value, seen);
            if (was == seen)
            {
                return;
            }

            seen = was;
        }
    }
}
