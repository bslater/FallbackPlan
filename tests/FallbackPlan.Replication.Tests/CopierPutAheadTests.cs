using FallbackPlan.Domain;
using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// A sync sends eight of a phase's puts at a time, and a phase ends only once
/// every put in it is answered, so the destination still receives the phases
/// in their order and is a lagging but valid replica wherever a pass stops
/// (ADR-0244; FR-REP-003). Each put's answer is counted and told in listing
/// order, and the puts hold no more listed bytes at once than the largest blob
/// (NFR-PERF-001).
/// </summary>
/// <remarks>
/// A pass put each object it carried and waited for the answer before it
/// read the next, so a destination with a round trip cost one round trip an
/// object: a first sync of a repository's thousands of objects, and a catch
/// up of a day's, waited out each one in turn.
/// </remarks>
[TestClass]
public sealed class CopierPutAheadTests
{
    private string _root = null!;

    [TestInitialize]
    public void SetUp() => _root = Path.Combine(Path.GetTempPath(), $"fbp-copier-put-ahead-{Guid.NewGuid():N}");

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
    public async Task ACopy_PutsEightOfAPhaseAtOnce_ThroughAStoreWithARoundTrip()
    {
        var source = await SourceAsync(Blobs(20));
        var latent = new LatentObjectStore(Replica(), TimeSpan.FromMilliseconds(100));

        var outcome = await StoreToStoreCopier.CopyAsync(source, latent, CancellationToken.None);

        Assert.AreEqual(20L, outcome.Copied);
        Assert.AreEqual(8, latent.PeakPutsHeld);
    }

    [TestMethod]
    public async Task AConvergence_PutsEightOfAPhaseAtOnce_ThroughAStoreWithARoundTrip()
    {
        var source = await SourceAsync(Blobs(20));
        var latent = new LatentObjectStore(Replica(), TimeSpan.FromMilliseconds(100));

        var outcome = await StoreToStoreCopier.ConvergeAsync(source, latent, keeps: _ => true, CancellationToken.None);

        Assert.AreEqual(20L, outcome.Copied);
        Assert.AreEqual(8, latent.PeakPutsHeld);
    }

    [TestMethod]
    public async Task NoPutOfALaterPhase_IsSent_UntilEveryPutOfTheEarlierPhasesIsAnswered()
    {
        string[] journal = [.. Enumerable.Range(0, 10).Select(index => $"journal/w1/{index:D16}")];
        string[] snapshots = ["snapshots/s1", "snapshots/s2"];
        var blobs = Blobs(10);
        var source = await SourceAsync([.. blobs, .. journal, .. snapshots]);
        var watched = new PutWatchingStore(Replica(), _ => TimeSpan.FromMilliseconds(50));

        _ = await StoreToStoreCopier.CopyAsync(source, watched, CancellationToken.None);

        foreach (var (key, answeredBefore) in watched.Sent)
        {
            if (!key.StartsWith("blobs/", StringComparison.Ordinal))
            {
                Assert.IsTrue(answeredBefore.IsSupersetOf(blobs), $"{key} was sent before every blob was answered");
            }

            if (key.StartsWith("snapshots/", StringComparison.Ordinal))
            {
                Assert.IsTrue(answeredBefore.IsSupersetOf(journal), $"{key} was sent before every journal record was answered");
            }
        }

        Assert.AreEqual(8, watched.Peak, "and within a phase, eight at a time");
    }

    [TestMethod]
    public async Task APutAnsweredLast_IsToldInItsPlace()
    {
        var blobs = Blobs(12);
        var source = await SourceAsync(blobs);
        var watched = new PutWatchingStore(Replica(), key => key == blobs[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero);
        var told = new List<string>();

        var outcome = await StoreToStoreCopier.CopyAsync(source, watched, CancellationToken.None, holds: told.Add);

        Assert.AreEqual(12L, outcome.Copied);
        CollectionAssert.AreEqual(blobs, told, "the first listed is told first, though its put is answered last");
    }

    [TestMethod]
    public async Task Puts_HoldNoMoreListedBytesThanTheLargestBlob_AndOneLargerIsSentAlone()
    {
        var source = await SourceAsync(Blobs(6));
        var watched = new PutWatchingStore(Replica(), _ => TimeSpan.FromMilliseconds(100));

        _ = await StoreToStoreCopier.CopyAsync(
            new ListedStore(source, (FormatLimits.MaxBlobSize / 2) - 1), watched, CancellationToken.None);
        var halves = watched.Peak;

        var alone = new PutWatchingStore(Replica("alone"), _ => TimeSpan.FromMilliseconds(100));
        _ = await StoreToStoreCopier.CopyAsync(
            new ListedStore(source, FormatLimits.MaxBlobSize + 1), alone, CancellationToken.None);

        Assert.AreEqual(2, halves, "two listed at just under half a blob's limit fit beside each other, and a third does not");
        Assert.AreEqual(1, alone.Peak, "one listed above the limit is sent with nothing beside it");
    }

    [TestMethod]
    public async Task APutThatFails_LeavesNoPutRunning_OnceThePassHasThrown()
    {
        var blobs = Blobs(20);
        var source = await SourceAsync(blobs);
        var watched = new PutWatchingStore(Replica(), _ => TimeSpan.FromMilliseconds(200), failing: blobs[2]);

        _ = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await StoreToStoreCopier.CopyAsync(source, watched, CancellationToken.None));

        Assert.AreEqual(0, watched.Running, "a put still running would land after the pass reported its failure");
    }

    [TestMethod]
    [DataRow(false, DisplayName = "a copy")]
    [DataRow(true, DisplayName = "a convergence")]
    public async Task ACancelledPass_SendsNoFurtherPut_AndLeavesNoneRunning(bool converging)
    {
        var source = await SourceAsync(Blobs(20));
        using var cancel = new CancellationTokenSource();
        var watched = new PutWatchingStore(Replica(), _ => TimeSpan.FromMilliseconds(200))
        {
            Started = count =>
            {
                if (count == 10)
                {
                    cancel.Cancel();
                }
            },
        };

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            if (converging)
            {
                _ = await StoreToStoreCopier.ConvergeAsync(new ListedStore(source), watched, keeps: _ => true, cancel.Token);
            }
            else
            {
                _ = await StoreToStoreCopier.CopyAsync(new ListedStore(source), watched, cancel.Token);
            }
        });

        Assert.AreEqual(10, watched.Count, "a put sent is not taken back, and none is sent once the pass is cancelled");
        Assert.AreEqual(0, watched.Running);
    }

    private static string[] Blobs(int count) =>
        [.. Enumerable.Range(0, count).Select(index => $"blobs/data/{index:D4}")];

    private LocalFileSystemObjectStore Replica(string name = "replica") => new(Path.Combine(_root, name));

    private async Task<LocalFileSystemObjectStore> SourceAsync(IEnumerable<string> keys)
    {
        var source = new LocalFileSystemObjectStore(Path.Combine(_root, "source"));
        foreach (var key in keys)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes($"object {key}");
            _ = await source.PutAsync(
                ObjectKey.Parse(key), _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.None,
                CancellationToken.None);
        }

        return source;
    }

    /// <summary>
    /// Lists every object at <c>claimed</c> bytes where that is given, whatever
    /// it holds, and goes on listing whatever the pass's token says, as a store
    /// does with a page of its listing already in hand.
    /// </summary>
    private sealed class ListedStore(IObjectStore inner, long? claimed = null) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, CancellationToken.None)
                .Select(entry => claimed is { } length ? entry with { Length = length } : entry);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>
    /// Holds each put for what <c>hold</c> gives its key, as a request already
    /// sent is held, whatever the pass's token says; fails the put of
    /// <c>failing</c>; and records, for each put sent, the keys whose puts had
    /// been answered by then, the most running at once, and those running now.
    /// </summary>
    private sealed class PutWatchingStore(IObjectStore inner, Func<string, TimeSpan> hold, string? failing = null) : IObjectStore
    {
        private readonly Lock _gate = new();
        private readonly HashSet<string> _answered = new(StringComparer.Ordinal);
        private readonly List<(string Key, HashSet<string> AnsweredBefore)> _sent = [];
        private int _count;
        private int _running;
        private int _peak;

        public Action<int>? Started { get; init; }

        public IReadOnlyList<(string Key, HashSet<string> AnsweredBefore)> Sent
        {
            get
            {
                lock (_gate)
                {
                    return [.. _sent];
                }
            }
        }

        public int Count => Volatile.Read(ref _count);

        public int Running => Volatile.Read(ref _running);

        public int Peak => Volatile.Read(ref _peak);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public async ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            var running = Interlocked.Increment(ref _running);
            int peak;
            while (running > (peak = Volatile.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, running, peak) != peak)
            {
            }

            try
            {
                lock (_gate)
                {
                    _sent.Add((key.Value, new HashSet<string>(_answered, StringComparer.Ordinal)));
                }

                Started?.Invoke(Interlocked.Increment(ref _count));
                if (hold(key.Value) is { } wait && wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, CancellationToken.None);
                }

                if (key.Value == failing)
                {
                    throw new IOException("The destination refused the put.");
                }

                var put = await inner.PutAsync(key, openContent, conditions, CancellationToken.None);
                lock (_gate)
                {
                    _answered.Add(key.Value);
                }

                return put;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
