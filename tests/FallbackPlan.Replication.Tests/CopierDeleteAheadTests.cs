using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// A convergence sends eight of a phase's deletes at a time, and a phase ends
/// only once every delete in it is answered (ADR-0244 Amendment 1; FR-GC-010).
/// So the destination still loses its phases in reverse order and is a
/// lagging but valid replica wherever a pass stops, and a refusal in one phase
/// still holds back every phase beneath it (FR-GC-006). Each delete's answer
/// is counted and logged in listing order.
/// </summary>
/// <remarks>
/// A convergence deleted each object its policy released and waited for the
/// answer before it looked at the next, so a destination with a round trip
/// cost one round trip for every object a pass let go: a retention change
/// that released a year of snapshots waited out each in turn.
/// </remarks>
[TestClass]
public sealed class CopierDeleteAheadTests
{
    private const int RefusedByStore = 3006;

    private string _root = null!;

    [TestInitialize]
    public void SetUp() => _root = Path.Combine(Path.GetTempPath(), $"fbp-copier-delete-ahead-{Guid.NewGuid():N}");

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
    public async Task AConvergence_DeletesEightOfAPhaseAtOnce_ThroughAStoreWithARoundTrip()
    {
        var (source, replica) = await BothHoldAsync([.. Snapshots(4), .. Blobs(20)]);
        var latent = new LatentObjectStore(replica, TimeSpan.FromMilliseconds(100));

        var outcome = await StoreToStoreCopier.ConvergeAsync(source, latent, keeps: _ => false, CancellationToken.None);

        Assert.AreEqual(24L, outcome.Deleted);
        Assert.AreEqual(8, latent.PeakDeletesHeld);
    }

    [TestMethod]
    public async Task NoDeleteOfAnEarlierPhase_IsSent_UntilEveryDeleteOfTheLaterPhasesIsAnswered()
    {
        var snapshots = Snapshots(10);
        var blobs = Blobs(10);
        var (source, replica) = await BothHoldAsync([.. blobs, .. snapshots]);
        var watched = new DeleteWatchingStore(replica, _ => TimeSpan.FromMilliseconds(50));

        var outcome = await StoreToStoreCopier.ConvergeAsync(source, watched, keeps: _ => false, CancellationToken.None);

        Assert.AreEqual(20L, outcome.Deleted);
        foreach (var (key, answeredBefore) in watched.Sent.Where(sent => sent.Key.StartsWith("blobs/", StringComparison.Ordinal)))
        {
            Assert.IsTrue(answeredBefore.IsSupersetOf(snapshots), $"{key} was sent before every snapshot's delete was answered");
        }

        Assert.AreEqual(8, watched.Peak, "and within a phase, eight at a time");
    }

    [TestMethod]
    public async Task ARefusalAnsweredLast_StillHoldsBackEveryPhaseBeneathIt()
    {
        var snapshots = Snapshots(10);
        var blobs = Blobs(6);
        var (source, replica) = await BothHoldAsync([.. blobs, .. snapshots]);
        var watched = new DeleteWatchingStore(
            replica,
            key => key == snapshots[0] ? TimeSpan.FromMilliseconds(400) : TimeSpan.Zero,
            failing: key => key == snapshots[0] ? new IOException("The store keeps what it was given.") : null);

        var outcome = await StoreToStoreCopier.ConvergeAsync(source, watched, keeps: _ => false, CancellationToken.None);

        Assert.AreEqual(1L, outcome.Refused);
        Assert.AreEqual(9L, outcome.Deleted, "the rest of the refused phase goes");
        Assert.AreEqual(6L, outcome.HeldBack, "and nothing beneath it, though the refusal was the last answer in its phase");
        Assert.IsFalse(watched.Sent.Any(sent => sent.Key.StartsWith("blobs/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task RefusalsAnsweredOutOfOrder_AreLoggedInListingOrder()
    {
        var snapshots = Snapshots(6);
        var (source, replica) = await BothHoldAsync(snapshots);
        var watched = new DeleteWatchingStore(
            replica,
            key => key == snapshots[0] ? TimeSpan.FromMilliseconds(300) : TimeSpan.Zero,
            failing: key => new IOException($"The store keeps '{key}'."));
        var log = new RecordingLogger();

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            source, watched, keeps: _ => false, CancellationToken.None, logger: log);

        Assert.AreEqual(6L, outcome.Refused);
        CollectionAssert.AreEqual(
            snapshots.Select(ObjectKey.Parse).ToArray(),
            log.Records.Where(record => record.EventId == RefusedByStore)
                .Select(record => record.Values.First(value => value.Key == "Key").Value).ToArray(),
            "the first listed is logged first, though its refusal is answered last");
    }

    [TestMethod]
    public async Task ADeleteThatFails_LeavesNoDeleteRunning_AndDropsNothingBeneath()
    {
        var snapshots = Snapshots(20);
        var (source, replica) = await BothHoldAsync([.. Blobs(4), .. snapshots]);
        var watched = new DeleteWatchingStore(
            replica,
            _ => TimeSpan.FromMilliseconds(200),
            failing: key => key == snapshots[2] ? new StoreUnavailableException("The store did not answer.") : null);

        _ = await Assert.ThrowsExactlyAsync<StoreUnavailableException>(async () =>
            await StoreToStoreCopier.ConvergeAsync(source, watched, keeps: _ => false, CancellationToken.None));

        Assert.AreEqual(0, watched.Running, "a delete still running would land after the pass reported its failure");
        Assert.IsFalse(watched.Sent.Any(sent => sent.Key.StartsWith("blobs/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ACancelledConvergence_SendsNoFurtherDelete_AndLeavesNoneRunning()
    {
        var (source, replica) = await BothHoldAsync(Blobs(20));
        using var cancel = new CancellationTokenSource();
        var watched = new DeleteWatchingStore(replica, _ => TimeSpan.FromMilliseconds(200))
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
            await StoreToStoreCopier.ConvergeAsync(new ListedStore(source), watched, keeps: _ => false, cancel.Token));

        Assert.AreEqual(10, watched.Count, "a delete sent is not taken back, and none is sent once the pass is cancelled");
        Assert.AreEqual(0, watched.Running);
    }

    private static string[] Blobs(int count) =>
        [.. Enumerable.Range(0, count).Select(index => $"blobs/data/{index:D4}")];

    private static string[] Snapshots(int count) =>
        [.. Enumerable.Range(0, count).Select(index => $"snapshots/aa/{index:D4}")];

    private async Task<(LocalFileSystemObjectStore Source, LocalFileSystemObjectStore Replica)> BothHoldAsync(
        IEnumerable<string> keys)
    {
        var source = new LocalFileSystemObjectStore(Path.Combine(_root, "source"));
        var replica = new LocalFileSystemObjectStore(Path.Combine(_root, "replica"));
        foreach (var key in keys)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes($"object {key}");
            foreach (var store in new[] { source, replica })
            {
                _ = await store.PutAsync(
                    ObjectKey.Parse(key), _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.None,
                    CancellationToken.None);
            }
        }

        return (source, replica);
    }

    /// <summary>
    /// Goes on listing whatever the pass's token says, however its listing is
    /// enumerated, as a store does with a page of its listing already in hand.
    /// </summary>
    private sealed class ListedStore(IObjectStore inner) : IObjectStore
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
            Unheeding(inner.ListAsync(prefix, options, CancellationToken.None));

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        private static async IAsyncEnumerable<ObjectEntry> Unheeding(IAsyncEnumerable<ObjectEntry> listing)
        {
            await foreach (var entry in listing.ConfigureAwait(false))
            {
                yield return entry;
            }
        }
    }

    /// <summary>
    /// Holds each delete for what <c>hold</c> gives its key, as a request
    /// already sent is held, whatever the pass's token says; fails it with what
    /// <c>failing</c> gives its key, where that is not null; lists whatever the
    /// pass's token says; and records, for each delete sent, the keys whose
    /// deletes had been answered by then, the most running at once, and those
    /// running now.
    /// </summary>
    private sealed class DeleteWatchingStore(
        IObjectStore inner, Func<string, TimeSpan> hold, Func<string, Exception?>? failing = null) : IObjectStore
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

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, CancellationToken.None);

        public async ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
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

                try
                {
                    if (failing?.Invoke(key.Value) is { } failure)
                    {
                        throw failure;
                    }

                    return await inner.DeleteAsync(key, conditions, CancellationToken.None);
                }
                finally
                {
                    lock (_gate)
                    {
                        _answered.Add(key.Value);
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
