using System.Collections.Concurrent;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// A read-back compares several sampled ranges with the source at once, and
/// tallies each in the order the samples were named (ADR-0245 Amendment 1;
/// FR-VER-001, NFR-PERF-001), so it passes, fails and passes over the same
/// samples, in the same order, as a comparison one sample at a time.
/// </summary>
/// <remarks>
/// <para>
/// What the tag proof does not reach is compared byte for byte: the
/// metadata objects of the rotating sample, and the newest backup's own
/// record. Each is a read at the source and then one at the destination.
/// One sample after another, through an object store, that was two round
/// trips a sample.
/// </para>
/// <para>
/// What is read at once is bounded twice: eight samples, and the window's
/// budget of bytes, counting both copies of each range. A sample's replica
/// is still read only once its source has answered.
/// </para>
/// </remarks>
[TestClass]
public sealed class ReadBackComparisonAheadTests
{
    private string _root = null!;
    private string _sourcePath = null!;
    private string _replicaPath = null!;

    [TestInitialize]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"fbp-compare-ahead-{Guid.NewGuid():N}");
        _sourcePath = Path.Combine(_root, "source");
        _replicaPath = Path.Combine(_root, "replica");
        Directory.CreateDirectory(_sourcePath);
        Directory.CreateDirectory(_replicaPath);
    }

    [TestCleanup]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    [TestMethod]
    public async Task AComparison_HoldsEightSamplesInFlight_AtEachSide_ThroughStoresWithARoundTrip_AndPassesEveryOne()
    {
        var samples = await SeedAsync(count: 12, length: 512);
        var source = new GaugeStore(new LocalFileSystemObjectStore(_sourcePath), TimeSpan.FromMilliseconds(100));
        var replica = new GaugeStore(new LocalFileSystemObjectStore(_replicaPath), TimeSpan.FromMilliseconds(100));

        var outcome = await ReplicaVerifier.VerifyAsync(source, replica, samples, CancellationToken.None);

        Assert.AreEqual(12, outcome.Passed);
        Assert.IsEmpty(outcome.Failed);
        CollectionAssert.AreEqual(
            samples.Select(sample => sample.Key).ToList(), outcome.Proved.ToList(),
            "each sample is named proved in the order it was named");
        Assert.AreEqual(8, source.PeakReads, "eight samples' sources are read at once");
        Assert.AreEqual(8, replica.PeakReads, "eight samples' replicas are read at once");
    }

    [TestMethod]
    public async Task RangesOfThreeMebibytes_AreComparedTwoAtATime_WithinTheWindowsBudget()
    {
        // Each sample holds its range twice, once from each side: two of
        // these are twelve mebibytes, and a third would pass the sixteen the
        // window allows.
        var samples = await SeedAsync(count: 4, length: 3 * 1024 * 1024);
        var source = new GaugeStore(new LocalFileSystemObjectStore(_sourcePath), TimeSpan.FromMilliseconds(100));
        var replica = new GaugeStore(new LocalFileSystemObjectStore(_replicaPath), TimeSpan.FromMilliseconds(100));

        var outcome = await ReplicaVerifier.VerifyAsync(source, replica, samples, CancellationToken.None);

        Assert.AreEqual(4, outcome.Passed);
        Assert.AreEqual(2, source.PeakReads, "two samples' sources are read at once, within the budget");
        Assert.AreEqual(2, replica.PeakReads, "two samples' replicas are read at once, within the budget");
    }

    [TestMethod]
    public async Task FailuresAreNamedInTheOrderTheSamplesWereNamed_ThoughTheirReadsAnswerOutOfOrder()
    {
        var samples = await SeedAsync(count: 6, length: 512);
        Rot(samples[1]);
        Rot(samples[4]);

        // The first damaged sample's replica answers only once the second's
        // has answered, so the second is known first.
        var replica = new GaugeStore(
            new LocalFileSystemObjectStore(_replicaPath), TimeSpan.FromMilliseconds(20),
            held: ObjectKey.Parse(samples[1].Key), later: ObjectKey.Parse(samples[4].Key));

        var outcome = await ReplicaVerifier.VerifyAsync(
            new LocalFileSystemObjectStore(_sourcePath), replica, samples, CancellationToken.None);

        Assert.IsTrue(replica.LaterAnsweredFirst, "the later sample's replica answered while the earlier one's was held");
        CollectionAssert.AreEqual(new[] { samples[1].Key, samples[4].Key }, outcome.Failed.ToArray());
        CollectionAssert.AreEqual(
            new[] { samples[0].Key, samples[2].Key, samples[3].Key, samples[5].Key }, outcome.Proved.ToArray());
        Assert.AreEqual(4, outcome.Passed);
    }

    [TestMethod]
    public async Task ASampleTheSourceCannotRead_IsPassedOver_AndItsReplicaIsNeverAsked()
    {
        var samples = await SeedAsync(count: 6, length: 512);
        File.Delete(PathFor(_sourcePath, samples[2].Key));
        var replica = new GaugeStore(new LocalFileSystemObjectStore(_replicaPath), TimeSpan.FromMilliseconds(20));

        var outcome = await ReplicaVerifier.VerifyAsync(
            new LocalFileSystemObjectStore(_sourcePath), replica, samples, CancellationToken.None);

        Assert.AreEqual(5, outcome.Passed);
        Assert.IsEmpty(outcome.Failed);
        Assert.AreEqual(0, replica.ReadsOf(ObjectKey.Parse(samples[2].Key)), "a range with no ground truth costs the replica nothing");
    }

    [TestMethod]
    public async Task ACancelledComparison_LeavesNoReadRunning()
    {
        var samples = await SeedAsync(count: 12, length: 512);
        var source = new GaugeStore(new LocalFileSystemObjectStore(_sourcePath), TimeSpan.FromMilliseconds(50));
        var replica = new GaugeStore(new LocalFileSystemObjectStore(_replicaPath), TimeSpan.FromMilliseconds(400));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => ReplicaVerifier.VerifyAsync(source, replica, samples, cancellation.Token));

        Assert.IsGreaterThan(1, source.PeakReads, "the comparison read more than one sample at once");
        Assert.AreEqual(0, source.ReadsRunning, "no source read outlives the comparison");
        Assert.AreEqual(0, replica.ReadsRunning, "no replica read outlives the comparison");
    }

    private async Task<List<VerificationSample>> SeedAsync(int count, int length)
    {
        var source = new LocalFileSystemObjectStore(_sourcePath);
        var replica = new LocalFileSystemObjectStore(_replicaPath);
        var samples = new List<VerificationSample>();
        for (var index = 0; index < count; index++)
        {
            var key = $"index/deltas/{index:x2}/delta-{index:x4}";
            var payload = new byte[length + 64];
            Random.Shared.NextBytes(payload);
            await source.PutAsync(ObjectKey.Parse(key), Content(payload), PutConditions.None, CancellationToken.None);
            await replica.PutAsync(ObjectKey.Parse(key), Content(payload), PutConditions.None, CancellationToken.None);
            samples.Add(new VerificationSample(key, Offset: 32, Length: (uint)length));
        }

        return samples;
    }

    private void Rot(VerificationSample sample)
    {
        var path = PathFor(_replicaPath, sample.Key);
        var bytes = File.ReadAllBytes(path);
        bytes[(int)sample.Offset + 100] ^= 0xff;
        File.WriteAllBytes(path, bytes);
    }

    private static string PathFor(string root, string key) =>
        Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));

    private static Func<CancellationToken, ValueTask<Stream>> Content(byte[] bytes) =>
        _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));

    /// <summary>
    /// Holds each read a round trip, gauges how many are held at once, and
    /// can hold one key's read until another's has answered.
    /// </summary>
    /// <remarks>
    /// A sample's replica is asked only once its source has answered, so the
    /// order in which two replicas are asked is not the order named: what is
    /// held for is the later one's answer, however soon it was asked.
    /// </remarks>
    private sealed class GaugeStore(IObjectStore inner, TimeSpan hold, ObjectKey? held = null, ObjectKey? later = null)
        : IObjectStore
    {
        private readonly ConcurrentDictionary<ObjectKey, int> _readsOf = new();
        private readonly TaskCompletionSource _laterAnswered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reads;
        private int _peakReads;

        public int PeakReads => Volatile.Read(ref _peakReads);

        public int ReadsRunning => Volatile.Read(ref _reads);

        public bool LaterAnsweredFirst { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public int ReadsOf(ObjectKey key) => _readsOf.GetValueOrDefault(key);

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            _readsOf.AddOrUpdate(key, 1, (_, reads) => reads + 1);
            var running = Interlocked.Increment(ref _reads);
            int peak;
            while (running > (peak = Volatile.Read(ref _peakReads))
                && Interlocked.CompareExchange(ref _peakReads, running, peak) != peak)
            {
            }

            try
            {
                if (key == held)
                {
                    await Task.WhenAny(_laterAnswered.Task, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken));
                    LaterAnsweredFirst = _laterAnswered.Task.IsCompleted;
                }

                await Task.Delay(hold, cancellationToken);
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _reads);
                if (key == later)
                {
                    _laterAnswered.TrySetResult();
                }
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
}
