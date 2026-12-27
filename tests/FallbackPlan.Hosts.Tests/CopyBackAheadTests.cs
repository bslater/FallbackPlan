using FallbackPlan.Agent;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A copy-back, which heals a set's metadata store from a destination, adopts
/// an archive, and migrates staging, puts eight objects of a phase at a time
/// (ADR-0244 Amendment 2). A phase ends only once every put in it is answered,
/// so the metadata store still receives the phases in publication order and
/// lists no snapshot whose objects have not all arrived (FR-GC-009,
/// FR-DEST-018). The puts hold no more listed bytes at once than the largest
/// blob (NFR-PERF-001).
/// </summary>
/// <remarks>
/// A copy-back put each object and waited for the answer before it read the
/// next. Through a destination with a round trip, healing a set's metadata
/// store or adopting an archive waited out one round trip for every journal
/// record, index object and snapshot the destination held.
/// </remarks>
[TestClass]
public sealed class CopyBackAheadTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fbp-copy-back-ahead-{Guid.NewGuid():N}");

    [TestMethod]
    public async Task ACopyBack_PutsEightOfAPhaseAtOnce_ThroughAStoreWithARoundTrip()
    {
        var from = await SourceAsync(Keys("journal/w/", 20));
        var to = new PutGauge(Store("to"), TimeSpan.FromMilliseconds(100));

        var copied = await ServiceRuntime.CopyBackAsync(from, to, admitBlob: null, CancellationToken.None);

        Assert.AreEqual(20L, copied.Objects);
        Assert.AreEqual(8, to.Peak);
    }

    [TestMethod]
    public async Task NoPutOfALaterPhase_IsSent_UntilEveryPutOfTheEarlierPhasesIsAnswered()
    {
        var keys = new[] { "repository-format" }
            .Concat(Keys("blobs/meta/", 6))
            .Concat(Keys("journal/w/", 6))
            .Concat(Keys("index/delta/", 6))
            .Concat(Keys("hints/", 3))
            .Concat(Keys("snapshots/", 3))
            .ToArray();
        var from = await SourceAsync(keys);
        var to = new PutGauge(Store("to"), TimeSpan.FromMilliseconds(50));

        var copied = await ServiceRuntime.CopyBackAsync(from, to, admitBlob: _ => true, CancellationToken.None);

        Assert.AreEqual(keys.Length, (int)copied.Objects);
        var order = new[] { "repository-format", "blobs/", "journal/", "index/", "hints/", "snapshots/" };
        int PhaseOf(string key) => Array.FindIndex(order, prefix => key.StartsWith(prefix, StringComparison.Ordinal));
        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, isAnswer) in to.Events)
        {
            if (isAnswer)
            {
                answered.Add(key);
                continue;
            }

            var earlier = keys.Where(other => PhaseOf(other) < PhaseOf(key)).ToArray();
            Assert.IsTrue(
                earlier.All(answered.Contains),
                $"{key} was sent while {string.Join(", ", earlier.Where(other => !answered.Contains(other)))} had not been answered");
        }
    }

    [TestMethod]
    public async Task ThePutsHoldNoMoreListedBytesThanTheLargestBlob_AtOnce()
    {
        var from = new ListedAs(await SourceAsync(Keys("journal/w/", 6)), 200L * 1024 * 1024);
        var to = new PutGauge(Store("to"), TimeSpan.FromMilliseconds(100));

        var copied = await ServiceRuntime.CopyBackAsync(from, to, admitBlob: null, CancellationToken.None);

        Assert.AreEqual(6L, copied.Objects);
        Assert.AreEqual(2, to.Peak, "two of 200 MiB fit the 512 MiB a blob may be, and a third does not");
    }

    [TestMethod]
    public async Task WhatTheMetadataStoreHolds_IsNotCounted_AndTheRestIsCountedOnce()
    {
        var keys = Keys("journal/w/", 12).ToArray();
        var from = await SourceAsync(keys);
        var store = Store("to");
        foreach (var key in keys.Take(5))
        {
            _ = await PutAsync(store, key);
        }

        var copied = await ServiceRuntime.CopyBackAsync(
            from, new PutGauge(store, TimeSpan.FromMilliseconds(20)), admitBlob: null, CancellationToken.None);

        Assert.AreEqual(7L, copied.Objects);
        Assert.AreEqual(keys.Skip(5).Sum(key => (long)ContentOf(key).Length), copied.Bytes);
    }

    [TestMethod]
    public async Task AnObjectGoneWhenRead_FailsTheCopy_LeavingNoPutRunning_AndNoLaterPhaseSent()
    {
        var keys = Keys("journal/w/", 12).Concat(Keys("snapshots/", 3)).ToArray();
        var from = new Vanished(await SourceAsync(keys), ObjectKey.Parse(keys[4]));
        var to = new PutGauge(Store("to"), TimeSpan.FromMilliseconds(100));

        _ = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await ServiceRuntime.CopyBackAsync(from, to, admitBlob: null, CancellationToken.None));

        Assert.AreEqual(0, to.Held, "every put sent is answered before the copy fails");
        Assert.IsFalse(to.Events.Any(item => item.Key.StartsWith("snapshots/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ACancelledCopyBack_LeavesNoPutRunning_AndSendsNoLaterPhase()
    {
        var from = await SourceAsync(Keys("journal/w/", 40).Concat(Keys("snapshots/", 3)));
        var to = new PutGauge(Store("to"), TimeSpan.FromMilliseconds(100));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        _ = await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await ServiceRuntime.CopyBackAsync(from, to, admitBlob: null, cancellation.Token));

        Assert.AreEqual(0, to.Held, "every put sent is answered before the copy returns");
        Assert.IsFalse(to.Events.Any(item => item.Key.StartsWith("snapshots/", StringComparison.Ordinal)));
    }

    public void Dispose()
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

    private static IEnumerable<string> Keys(string prefix, int count) =>
        Enumerable.Range(0, count).Select(index => $"{prefix}{index:D4}");

    private static byte[] ContentOf(string key) => System.Text.Encoding.UTF8.GetBytes($"the object at {key}");

    private static ValueTask<PutResult> PutAsync(LocalFileSystemObjectStore store, string key) =>
        store.PutAsync(
            ObjectKey.Parse(key),
            _ => ValueTask.FromResult<Stream>(new MemoryStream(ContentOf(key))),
            PutConditions.None,
            CancellationToken.None);

    private LocalFileSystemObjectStore Store(string name) => new(Path.Combine(_root, name));

    private async Task<LocalFileSystemObjectStore> SourceAsync(IEnumerable<string> keys)
    {
        var store = Store("from");
        foreach (var key in keys)
        {
            _ = await PutAsync(store, key);
        }

        return store;
    }

    /// <summary>
    /// Holds each put a fixed time before passing it on, and records when each
    /// is sent and answered, and how many are held at once.
    /// </summary>
    private sealed class PutGauge(IObjectStore inner, TimeSpan hold) : IObjectStore
    {
        private readonly Lock _gate = new();
        private readonly List<(string Key, bool IsAnswer)> _events = [];
        private int _held;
        private int _peak;

        public int Peak
        {
            get
            {
                lock (_gate)
                {
                    return _peak;
                }
            }
        }

        public int Held
        {
            get
            {
                lock (_gate)
                {
                    return _held;
                }
            }
        }

        public IReadOnlyList<(string Key, bool IsAnswer)> Events
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events];
                }
            }
        }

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
            lock (_gate)
            {
                _events.Add((key.Value, false));
                _peak = Math.Max(_peak, ++_held);
            }

            try
            {
                await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
                return await inner.PutAsync(key, openContent, conditions, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _held--;
                    _events.Add((key.Value, true));
                }
            }
        }

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>Lists every object at one length, as a store holding large ones would.</summary>
    private sealed class ListedAs(IObjectStore inner, long length) : IObjectStore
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

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix,
            ListOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                yield return entry with { Length = length };
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>Lists an object it then answers is not there, as a store losing what it listed would.</summary>
    private sealed class Vanished(IObjectStore inner, ObjectKey gone) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            key == gone
                ? await inner.OpenReadAsync(ObjectKey.Parse("never-written"), range, cancellationToken).ConfigureAwait(false)
                : await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);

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
