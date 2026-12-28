using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A restore plan probes up to eight of the blobs a batch's files name that
/// it has not found yet at once, and judges each file in plan order once they
/// have answered, so it names the same files missing, in the same order, as a
/// plan probing one blob at a time (FR-RST-003), and finds at another copy
/// what its own store does not hold (FR-RST-007; NFR-PERF-001).
/// </summary>
/// <remarks>
/// <para>
/// A plan asks for each blob a file's segments sit in before it moves a byte,
/// because a segment no copy holds makes the file missing. It asked for each
/// new one as it measured each file, in turn. A large file's segments span
/// many blobs, and a snapshot of large files many more, so a plan of one
/// through an object store waited a round trip for every blob it would read.
/// </para>
/// <para>
/// Only the asking is moved ahead. What a probe found is remembered, and each
/// file is then measured, and its reads counted, in plan order as before.
/// </para>
/// </remarks>
[TestClass]
public sealed class PlanProbeAheadTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xC3, 16).ToArray();

    [TestMethod]
    public async Task APlan_ProbesEightNewBlobsAtOnce_AndNoMore_AndSaysWhatAPlanProbingOneAtATimeSays()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(LargeFiles(8));
        using (keys)
        using (catalogue)
        {
            var oneWide = new ProbeGauge(store, TimeSpan.FromMilliseconds(5), lastFirst: false);
            var one = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, oneWide, Repo, keys, held: null, manifestsInFlight: 8,
                manifestBytesInFlight: ListingReadAhead.DefaultBytesInFlight, blobsInFlight: 1, CancellationToken.None);

            var eightWide = new ProbeGauge(store, TimeSpan.FromMilliseconds(30), lastFirst: false);
            var eight = await RestoreBlobSet.ResolveAsync(catalogue, plan, eightWide, Repo, keys, CancellationToken.None);

            Assert.IsGreaterThanOrEqualTo(16, eightWide.Probed, "premise: the files' segments sit in more blobs than a window holds");
            Assert.AreEqual(1, oneWide.PeakHeld);
            Assert.AreEqual(8, eightWide.PeakHeld, "a plan probes eight new blobs at once, and no more");
            Assert.AreEqual(eightWide.Probed, eightWide.Distinct, "each blob is probed once");
            AssertSays(one, eight);
            Assert.IsEmpty(eight.Missing);
        }
    }

    [TestMethod]
    public async Task TheFilesWhoseBlobsAreGone_AreNamedMissing_InPlanOrder_ThoughTheProbesAnswerLastFirst()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(LargeFiles(8));
        using (keys)
        using (catalogue)
        {
            var dataBlobs = await KeysUnderAsync(store, "blobs/data/");
            foreach (var gone in dataBlobs.Where((_, index) => index % 3 == 0))
            {
                await store.DeleteAsync(gone, DeleteConditions.None, CancellationToken.None);
            }

            var one = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, store, Repo, keys, held: null, manifestsInFlight: 1,
                manifestBytesInFlight: ListingReadAhead.DefaultBytesInFlight, blobsInFlight: 1, CancellationToken.None);

            var lastFirst = new ProbeGauge(store, TimeSpan.FromMilliseconds(30), lastFirst: true);
            var eight = await RestoreBlobSet.ResolveAsync(catalogue, plan, lastFirst, Repo, keys, CancellationToken.None);

            Assert.IsGreaterThan(1, lastFirst.PeakHeld, "premise: the probes overlapped");
            Assert.IsNotEmpty(one.Missing, "premise: some files lost a blob");
            Assert.IsLessThan(plan.Items.Count(item => item.Kind == EntryKind.File), one.Missing.Count, "premise: not every file did");
            AssertSays(one, eight);
        }
    }

    [TestMethod]
    public async Task BlobsOnlyAnotherCopyHolds_AreFoundThere_WhileProbedAtOnce_AndTheCopyIsOpenedOnce()
    {
        var (plan, catalogue, store, keys) = await PublishAsync(LargeFiles(8));
        using (keys)
        using (catalogue)
        {
            var spare = new LocalFileSystemObjectStore(Path.Combine(SpoolDirectory, "spare"));
            var dataBlobs = await KeysUnderAsync(store, "blobs/data/");
            var moved = dataBlobs.Where((_, index) => index % 2 == 0).ToList();
            foreach (var key in moved)
            {
                var bytes = await ReadAllAsync(store, key);
                await spare.PutAsync(key, _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.IfNotExists, CancellationToken.None);
                await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
            }

            var own = new ProbeGauge(store, TimeSpan.FromMilliseconds(30), lastFirst: false, pairMisses: true);
            var opened = 0;
            var resolved = await RestoreBlobSet.ResolveAsync(
                catalogue, plan, own,
                [new CopySource("destination 'spare'", async token =>
                {
                    // An open that works before it first yields: a probe
                    // that reaches the copy meanwhile waits on this open
                    // rather than starting its own.
                    Interlocked.Increment(ref opened);
                    Thread.Sleep(TimeSpan.FromMilliseconds(20));
                    await Task.Delay(TimeSpan.FromMilliseconds(10), token);
                    return spare;
                })],
                Repo, keys, CancellationToken.None);

            Assert.IsGreaterThan(1, own.PeakHeld, "premise: the probes overlapped");
            Assert.IsEmpty(resolved.Missing, "every blob is held by one copy or the other");
            var serving = Assert.ContainsSingle(resolved.ReadFrom);
            Assert.AreEqual("destination 'spare'", serving.Copy);
            Assert.AreEqual(moved.Count, serving.Blobs, "the copy serves each blob moved to it");
            Assert.AreEqual(1, opened, "the copy is opened once, however many probes reach it at once");
        }
    }

    private static void AssertSays(RestoreBlobSetResult expected, RestoreBlobSetResult actual)
    {
        CollectionAssert.AreEqual(expected.Missing.ToArray(), actual.Missing.ToArray());
        CollectionAssert.AreEqual(expected.Archived.ToArray(), actual.Archived.ToArray());
        CollectionAssert.AreEquivalent(expected.Blobs.ToArray(), actual.Blobs.ToArray());
        CollectionAssert.AreEquivalent(expected.Facts.Keys.ToArray(), actual.Facts.Keys.ToArray());
        Assert.AreEqual(expected.ReadBytes, actual.ReadBytes);
    }

    /// <summary>Files whose segments each span several blobs: incompressible, and larger than a blob.</summary>
    private static FakeFileSystemSource LargeFiles(int count)
    {
        var source = new FakeFileSystemSource();
        var random = new Random(11);
        for (var i = 0; i < count; i++)
        {
            var bytes = new byte[768 * 1024];
            random.NextBytes(bytes);
            source.AddFile($"big/f{i:D2}.bin", bytes);
        }

        return source;
    }

    private static async Task<List<ObjectKey>> KeysUnderAsync(IObjectStore store, string prefix)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        return [.. keys.OrderBy(key => key.Value, StringComparer.Ordinal)];
    }

    private static async Task<byte[]> ReadAllAsync(IObjectStore store, ObjectKey key)
    {
        using var read = await store.OpenReadAsync(key, range: null, CancellationToken.None);
        Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);
        using var buffer = new MemoryStream();
        await read.Content!.CopyToAsync(buffer, CancellationToken.None);
        return buffer.ToArray();
    }

    private async Task<(RestorePlan Plan, CatalogueDb Catalogue, IObjectStore Store, RepositoryKeySet Keys)> PublishAsync(
        FakeFileSystemSource source)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "probe-ahead.db"), Repo);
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
                    SnapshotId = SnapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "plan-probe-ahead-tests/1.0",
                },
                CancellationToken.None);
        var plan = RestorePlanner.Plan(catalogue, SnapshotId, string.Empty, RestoreTargetProfile.ForLocalPlatform());
        return (plan, catalogue, store, keys);
    }

    /// <summary>
    /// Holds each length asked of a data blob before answering it, counting
    /// those held at once and how many blobs were asked. Held last first, the
    /// first of each run of eight is held longest and the eighth shortest.
    /// Pairing misses, the first blob it does not hold is answered only with
    /// the second, so both reach the next copy together.
    /// </summary>
    private sealed class ProbeGauge(IObjectStore inner, TimeSpan hold, bool lastFirst, bool pairMisses = false) : IObjectStore
    {
        private readonly HashSet<string> _distinct = [];
        private readonly TaskCompletionSource _paired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _misses;
        private int _sent;
        private int _held;
        private int _peak;
        private int _probed;

        public int PeakHeld => Volatile.Read(ref _peak);

        public int Probed => Volatile.Read(ref _probed);

        public int Distinct
        {
            get
            {
                lock (_distinct)
                {
                    return _distinct.Count;
                }
            }
        }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            if (!key.Value.StartsWith("blobs/data/", StringComparison.Ordinal))
            {
                return await inner.GetMetadataAsync(key, cancellationToken);
            }

            Interlocked.Increment(ref _probed);
            lock (_distinct)
            {
                _distinct.Add(key.Value);
            }

            var place = (Interlocked.Increment(ref _sent) - 1) % 8;
            var held = Interlocked.Increment(ref _held);
            InterlockedMax(ref _peak, held);
            try
            {
                await Task.Delay(lastFirst ? hold * (8 - place) : hold, cancellationToken);
                var answer = await inner.GetMetadataAsync(key, cancellationToken);
                if (pairMisses && !answer.Found)
                {
                    switch (Interlocked.Increment(ref _misses))
                    {
                        case 1:
                            await Task.WhenAny(_paired.Task, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken));
                            break;
                        case 2:
                            _paired.TrySetResult();
                            break;
                    }
                }

                return answer;
            }
            finally
            {
                Interlocked.Decrement(ref _held);
            }
        }

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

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

        private static void InterlockedMax(ref int target, int value)
        {
            var current = Volatile.Read(ref target);
            while (value > current)
            {
                var seen = Interlocked.CompareExchange(ref target, value, current);
                if (seen == current)
                {
                    return;
                }

                current = seen;
            }
        }
    }
}
