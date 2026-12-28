using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore plan reads the manifests of a batch that lie together in one
/// metadata blob in one ranged read, within the bounds the run coalesces
/// under, and checks each record from it as it checks one read alone. So it
/// names the same files missing and archived, the same blobs and the same
/// read bytes as a plan that reads each manifest alone (FR-RST-003;
/// NFR-PERF-001).
/// </summary>
/// <remarks>
/// A plan reads every manifest it names, and a snapshot's manifests lie end
/// to end in the few metadata blobs its backups wrote. Read one ranged read
/// each, eight at a time, a plan of a whole snapshot through an object store
/// sent a request for every file and folder in it. This does not establish
/// NFR-PERF-009, which holds the run to its requests and not the plan.
/// </remarks>
[TestClass]
public sealed class PlanManifestRunTests : ArchiveTestHarness
{
    private static readonly byte[] FirstSnapshot = Enumerable.Repeat((byte)0xB1, 16).ToArray();
    private static readonly byte[] SecondSnapshot = Enumerable.Repeat((byte)0xB2, 16).ToArray();

    [TestMethod]
    public async Task TheManifestsLyingTogetherInABlob_AreReadInOneRead_AndThePlanSaysWhatOneReadingEachAloneSays()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(64));
        using (keys)
        using (catalogue)
        {
            var blobs = plan.Items.Select(item => catalogue.ResolveLocation(item.ObjectId)!.BlobId).Distinct().ToList();
            Assert.ContainsSingle(blobs, "the premise: every manifest the plan reads lies in one metadata blob");

            var alone = new RecordingStore(store);
            var eachAlone = await ResolveAsync(catalogue, plan, alone, keys, runBytes: 0);
            var together = new RecordingStore(store);
            var inRuns = await RestoreBlobSet.ResolveAsync(catalogue, plan, together, Repo, keys, CancellationToken.None);

            Assert.AreEqual(plan.Items.Count, ReadsAtRecords(alone, catalogue, plan).Count, "the premise: each manifest read alone");
            Assert.ContainsSingle(ReadsAtRecords(together, catalogue, plan), "the plan's manifests are one read");
            AssertSays(eachAlone, inRuns);
            Assert.HasCount(plan.Items.Count, inRuns.Facts, "every manifest was read from the run");
        }
    }

    [TestMethod]
    public async Task ARunReadsNoMoreThanItsWindow_AndAManifestLargerThanItIsReadAlone()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var window = 3 * Largest(catalogue, plan);
            var three = new RecordingStore(store);
            var withinThree = await ResolveAsync(catalogue, plan, three, keys, runBytes: window);
            var none = new RecordingStore(store);
            var withinNone = await ResolveAsync(catalogue, plan, none, keys, runBytes: 1);

            var runs = ReadsAtRecords(three, catalogue, plan);
            Assert.IsLessThan(plan.Items.Count, runs.Count, "the premise: manifests were read together");
            Assert.IsTrue(
                runs.All(read => read.Length <= window),
                $"no run is longer than its window of {window} bytes: {string.Join(", ", runs.Select(read => read.Length))}");
            Assert.HasCount(plan.Items.Count, ReadsAtRecords(none, catalogue, plan), "a window smaller than any manifest reads each alone");
            AssertSays(withinNone, withinThree);
            Assert.HasCount(plan.Items.Count, withinThree.Facts);
        }
    }

    [TestMethod]
    public async Task ABatchsRuns_HoldNoMoreBytesThanItsBudget()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var budget = 3 * Largest(catalogue, plan);
            var recording = new RecordingStore(store);
            var within = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, recording, Repo, keys, held: null, manifestsInFlight: ListingReadAhead.DefaultInFlight,
                manifestBytesInFlight: budget, manifestRunBytes: PrefetchPolicy.Default.CoalesceWindowBytes,
                manifestBridgeBytes: PrefetchPolicy.Default.MaximumBridgeBytes,
                blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);
            var eachAlone = await ResolveAsync(catalogue, plan, store, keys, runBytes: 0);

            var runs = ReadsAtRecords(recording, catalogue, plan);
            Assert.IsLessThan(plan.Items.Count, runs.Count, "the premise: manifests were read together");
            Assert.IsTrue(
                runs.All(read => read.Length <= budget),
                $"no run holds more than the batch's {budget} bytes: {string.Join(", ", runs.Select(read => read.Length))}");
            AssertSays(eachAlone, within);
        }
    }

    [TestMethod]
    public async Task AGapWiderThanTheBridge_IsNotReadAcross_AndOneNarrowerIs()
    {
        // The second backup rewrites every file but the first and the last,
        // so the plan of it reads those two from the first backup's blob,
        // with the manifests it no longer names lying between them.
        var (plan, catalogue, store, keys) = await PublishTwiceAsync();
        using (keys)
        using (catalogue)
        {
            var files = plan.Items.Where(item => item.Kind == EntryKind.File).OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
            var first = catalogue.ResolveLocation(files[0].ObjectId)!;
            var last = catalogue.ResolveLocation(files[^1].ObjectId)!;
            Assert.AreEqual(first.BlobId, last.BlobId, "the premise: the first and last files lie in the first backup's blob");
            Assert.IsTrue(
                files.Skip(1).SkipLast(1).All(item => catalogue.ResolveLocation(item.ObjectId)!.BlobId != first.BlobId),
                "the premise: the files between them lie in the second backup's blob");
            var gap = (long)last.PhysicalOffset - ((long)first.PhysicalOffset + RecordFraming.MaxRecordLength(first.StoredLength));
            Assert.IsGreaterThan(0L, gap, "the premise: the first backup's other manifests lie between them");

            var narrow = new RecordingStore(store);
            var bridgedNot = await ResolveAsync(catalogue, plan, narrow, keys, runBytes: PrefetchPolicy.Default.CoalesceWindowBytes, bridgeBytes: gap - 1);
            var wide = new RecordingStore(store);
            var bridged = await ResolveAsync(catalogue, plan, wide, keys, runBytes: PrefetchPolicy.Default.CoalesceWindowBytes, bridgeBytes: gap);

            var offsets = new HashSet<long> { (long)first.PhysicalOffset, (long)last.PhysicalOffset };
            var key = BlobKey(keys, first);
            Assert.HasCount(2, narrow.Reads.Where(read => read.Key == key && offsets.Contains(read.Offset)).ToList(), "a gap wider than the bridge is not read across");
            var across = Assert.ContainsSingle(wide.Reads.Where(read => read.Key == key && offsets.Contains(read.Offset)).ToList(), "a gap the bridge reaches is read across");
            Assert.AreEqual((long)first.PhysicalOffset, across.Offset);
            AssertSays(bridgedNot, bridged);
            Assert.HasCount(plan.Items.Count, bridged.Facts);
        }
    }

    [TestMethod]
    public async Task ADamagedManifestAmongItsNeighbours_IsTheOnlyOneTheRunDoesNotRead()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var damaged = plan.Items.Where(item => item.Kind == EntryKind.File).OrderBy(item => item.Path, StringComparer.Ordinal).ElementAt(10);
            RotRecord(keys, catalogue.ResolveLocation(damaged.ObjectId)!);

            var eachAlone = await ResolveAsync(catalogue, plan, store, keys, runBytes: 0);
            var recording = new RecordingStore(store);
            var inRuns = await RestoreBlobSet.ResolveAsync(catalogue, plan, recording, Repo, keys, CancellationToken.None);

            Assert.IsLessThan(plan.Items.Count, ReadsAtRecords(recording, catalogue, plan).Count, "the premise: manifests were read together");
            Assert.IsFalse(inRuns.Facts.ContainsKey(damaged.ObjectId), "the damaged manifest is not read from the run");
            Assert.HasCount(plan.Items.Count - 1, inRuns.Facts, "every other manifest is");
            AssertSays(eachAlone, inRuns);
        }
    }

    [TestMethod]
    public async Task ARunTheStoreRefuses_LeavesEachOfItsManifestsToBeReadAlone()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(Files(24));
        using (keys)
        using (catalogue)
        {
            var largest = Largest(catalogue, plan);
            var refusing = new RecordingStore(store, refuseLongerThan: largest, at: Offsets(catalogue, plan));
            var inRuns = await RestoreBlobSet.ResolveAsync(catalogue, plan, refusing, Repo, keys, CancellationToken.None);
            var eachAlone = await ResolveAsync(catalogue, plan, store, keys, runBytes: 0);

            Assert.IsGreaterThan(0, refusing.Refused, "the premise: a run was asked for and refused");
            Assert.HasCount(
                plan.Items.Count,
                ReadsAtRecords(refusing, catalogue, plan).Where(read => read.Length <= largest).ToList(),
                "each manifest of a refused run is read alone");
            AssertSays(eachAlone, inRuns);
            Assert.HasCount(plan.Items.Count, inRuns.Facts);
        }
    }

    private static ValueTask<RestoreBlobSetResult> ResolveAsync(
        CatalogueDb catalogue, RestorePlan plan, IObjectStore store, RepositoryKeySet keys, long runBytes, long? bridgeBytes = null) =>
        RestoreBlobSet.ResolveAsync(
            catalogue, plan, store, Repo, keys, held: null, manifestsInFlight: ListingReadAhead.DefaultInFlight,
            manifestBytesInFlight: ListingReadAhead.DefaultBytesInFlight, manifestRunBytes: runBytes,
            manifestBridgeBytes: bridgeBytes ?? PrefetchPolicy.Default.MaximumBridgeBytes,
            blobsInFlight: ListingReadAhead.DefaultInFlight, CancellationToken.None);

    private static void AssertSays(RestoreBlobSetResult expected, RestoreBlobSetResult actual)
    {
        CollectionAssert.AreEqual(expected.Missing.ToArray(), actual.Missing.ToArray());
        CollectionAssert.AreEqual(expected.Archived.ToArray(), actual.Archived.ToArray());
        CollectionAssert.AreEquivalent(expected.Blobs.ToArray(), actual.Blobs.ToArray());
        CollectionAssert.AreEquivalent(expected.Facts.Keys.ToArray(), actual.Facts.Keys.ToArray());
        Assert.AreEqual(expected.ReadBytes, actual.ReadBytes);
    }

    /// <summary>The largest of the plan's manifests, at the length a read of it fetches at most.</summary>
    private static long Largest(CatalogueDb catalogue, RestorePlan plan) =>
        plan.Items.Max(item => RecordFraming.MaxRecordLength(catalogue.ResolveLocation(item.ObjectId)!.StoredLength));

    private static HashSet<long> Offsets(CatalogueDb catalogue, RestorePlan plan) =>
        [.. plan.Items.Select(item => (long)catalogue.ResolveLocation(item.ObjectId)!.PhysicalOffset)];

    /// <summary>
    /// The ranged reads of a metadata blob that start where one of the plan's
    /// manifests does: a manifest read alone, or a run that starts with one.
    /// A blob's envelope and footer are read from elsewhere.
    /// </summary>
    private static List<(string Key, long Offset, long Length)> ReadsAtRecords(
        RecordingStore store, CatalogueDb catalogue, RestorePlan plan)
    {
        var offsets = Offsets(catalogue, plan);
        return [.. store.Reads.Where(read => offsets.Contains(read.Offset))];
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
        await PublishOnceAsync(store, keys, catalogue, source, FirstSnapshot);
        var plan = RestorePlanner.Plan(catalogue, FirstSnapshot, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, IObjectStore Store, RepositoryKeySet Keys)> PublishTwiceAsync()
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "plan.db"), Repo);
        await PublishOnceAsync(store, keys, catalogue, Files(10), FirstSnapshot);
        var rewritten = new FakeFileSystemSource();
        for (var i = 0; i < 10; i++)
        {
            var content = i is 0 or 9 ? $"file {i} " + new string('x', 200 + i) : $"file {i} rewritten " + new string('y', 300 + i);
            rewritten.AddFile($"docs/f{i:D3}.txt", System.Text.Encoding.UTF8.GetBytes(content));
        }

        await PublishOnceAsync(store, keys, catalogue, rewritten, SecondSnapshot);
        var plan = RestorePlanner.Plan(catalogue, SecondSnapshot, string.Empty, RestoreTargetProfile.ForLocalPlatform());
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
                    ClientVersion = "plan-manifest-run-tests/1.0",
                },
                CancellationToken.None);
    }

    private static string BlobKey(RepositoryKeySet keys, Repository.Catalogue.ResolvedLocation location)
    {
        using var deriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        return BlobStoreKeys.ForBlob(BlobClass.Metadata, location.StoreBlobKey ?? deriver.Derive(location.BlobId)).Value;
    }

    /// <summary>Flips one byte inside a manifest's ciphertext, where its tag will catch it.</summary>
    private void RotRecord(RepositoryKeySet keys, Repository.Catalogue.ResolvedLocation location)
    {
        var path = Path.Combine(StoreRoot, BlobKey(keys, location).Replace('/', Path.DirectorySeparatorChar));
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        file.Seek((long)location.PhysicalOffset + RecordHeader.Length + 4, SeekOrigin.Begin);
        var original = file.ReadByte();
        file.Seek(-1, SeekOrigin.Current);
        file.WriteByte((byte)(original ^ 0xFF));
    }

    /// <summary>
    /// Writes down each ranged read of a metadata blob, and refuses those
    /// longer than <c>refuseLongerThan</c> that start at one of
    /// <c>at</c>'s offsets.
    /// </summary>
    private sealed class RecordingStore(IObjectStore inner, long refuseLongerThan = long.MaxValue, HashSet<long>? at = null)
        : IObjectStore
    {
        private readonly Lock _gate = new();
        private readonly List<(string Key, long Offset, long Length)> _reads = [];
        private int _refused;

        public IReadOnlyList<(string Key, long Offset, long Length)> Reads
        {
            get
            {
                lock (_gate)
                {
                    return [.. _reads];
                }
            }
        }

        public int Refused => Volatile.Read(ref _refused);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (range is { } read && key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                if (read.Length > refuseLongerThan && at is not null && at.Contains(read.Offset))
                {
                    Interlocked.Increment(ref _refused);
                    throw new IOException("Injected fault: a run of manifests was refused.");
                }

                lock (_gate)
                {
                    _reads.Add((key.Value, read.Offset, read.Length));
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
