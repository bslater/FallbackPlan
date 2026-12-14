using System.Runtime.CompilerServices;
using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// The catch-all phase of a reconciling pass reads only what no named phase
/// claims (ADR-0056 Amendment 4). It is the one phase no prefix scopes, and it
/// listed the whole namespace on each side to find the keys a build this one
/// has never heard of wrote. A pass with work enumerates each object at most
/// once a side (NFR-PERF-016), and the keys the catch-all finds are still
/// carried (FR-REP-005).
/// </summary>
[TestClass]
public sealed class CopierCatchAllSweepTests : IDisposable
{
    /// <summary>
    /// Keys no named phase claims, placed beside the named ranges where an
    /// ordering fault would lose them: before the first, between two that
    /// share a folder, just past a range, beside the one phase that is a key,
    /// and after the last.
    /// </summary>
    private static readonly string[] Unclaimed =
    [
        "a0/x",
        "blobs-x/1",
        "hints0/x",
        "index/d/x",
        "index/z/x",
        "repository-format-x",
        "zz/1",
    ];

    /// <summary>
    /// Keys under the prefixes that never leave the archive, as many as the
    /// data blobs, so a sweep that read through them would show it.
    /// </summary>
    private static readonly string[] Staging =
    [
        .. Enumerable.Range(0, 25).Select(index => $"leases/l{index:D2}"),
        .. Enumerable.Range(0, 25).Select(index => $"tombstones/t{index:D2}"),
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fbp-catch-all-" + Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task Copy_Reconciling_CarriesEveryKeyNoPhaseClaims()
    {
        var source = await SourceAsync();
        var destination = Store("destination");

        await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: CopyScope.Reconcile);

        foreach (var key in Unclaimed)
        {
            Assert.IsTrue(
                (await destination.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found,
                $"'{key}' was not carried");
        }

        foreach (var key in Staging)
        {
            Assert.IsFalse(
                (await destination.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found,
                $"'{key}' never leaves the archive");
        }
    }

    [TestMethod]
    public async Task Copy_Reconciling_TheCatchAllReadsAtTheSourceOnlyWhatNoPhaseClaims()
    {
        var source = new ListingObserver(await SourceAsync());
        var destination = Store("destination");

        await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: CopyScope.Reconcile);

        AssertTheCatchAllRead(source);
    }

    [TestMethod]
    public async Task Converge_Reconciling_TheDropHalfReadsOnlyWhatNoPhaseClaims()
    {
        var source = await SourceAsync();
        var held = Store("destination");
        await StoreToStoreCopier.CopyAsync(source, held, CancellationToken.None, scope: CopyScope.Reconcile);
        var destination = new ListingObserver(held);

        // The last unclaimed key is the one the policy drops, so the drop
        // half has the catch-all to sweep, and to its end.
        var outcome = await StoreToStoreCopier.ConvergeAsync(
            source, destination, key => key != "zz/1", CancellationToken.None, scope: CopyScope.Reconcile);

        Assert.AreEqual(1L, outcome.Deleted);
        AssertTheCatchAllRead(destination);
    }

    [TestMethod]
    public async Task Converge_Reconciling_DropsAnUnclaimedKeyThePolicyLetsGo()
    {
        // Confirmed at the source through the catch-all's own listing there,
        // as every other phase's key is through its phase's.
        var source = await SourceAsync();
        var destination = Store("destination");
        await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: CopyScope.Reconcile);

        await StoreToStoreCopier.ConvergeAsync(
            source, destination, key => key != "index/d/x", CancellationToken.None, scope: CopyScope.Reconcile);

        Assert.IsFalse((await destination.GetMetadataAsync(ObjectKey.Parse("index/d/x"), CancellationToken.None)).Found);
        foreach (var key in Unclaimed.Where(key => key != "index/d/x"))
        {
            Assert.IsTrue((await destination.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found, key);
        }
    }

    [TestMethod]
    public async Task Copy_Reconciling_FromAStoreThatIgnoresWhereToResume_StillCarriesTheCatchAllAndEnds()
    {
        var source = new ResumeIgnoringStore(await SourceAsync());
        var destination = Store("destination");

        await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: CopyScope.Reconcile);

        foreach (var key in Unclaimed)
        {
            Assert.IsTrue((await destination.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found, key);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static bool KeepsEverything(string key) => true;

    /// <summary>
    /// What the catch-all read: its listings, those under no prefix, gave each
    /// unclaimed key and at most one key of each range a named phase or a
    /// staging prefix holds, the one that shows the range has begun. There are
    /// ten such ranges, holding more than a hundred keys.
    /// </summary>
    private static void AssertTheCatchAllRead(ListingObserver store)
    {
        var read = store.WholeNamespaceEntries;
        foreach (var key in Unclaimed)
        {
            Assert.Contains(key, read, StringComparer.Ordinal);
        }

        Assert.IsLessThanOrEqualTo(
            Unclaimed.Length + 10,
            read.Count,
            $"the catch-all read {read.Count} entries: [{string.Join(", ", read)}]");
    }

    private ListingBound Store(string name) => new(new LocalFileSystemObjectStore(Path.Combine(_root, name)));

    private async Task<ListingBound> SourceAsync()
    {
        var source = Store("source");
        // "journal/zz/1" is at the top of its range: a sweep that resumed at a
        // point inside the range would meet it again, and again.
        var claimed = new List<string>
        {
            "repository-format", "journal/w/0001", "journal/zz/1", "index/delta/0001/d", "index/checkpoint/0001/c",
        };
        for (var blob = 0; blob < 50; blob++)
        {
            claimed.Add($"blobs/data/{blob:D4}/k{blob:D3}");
        }

        claimed.Add("hints/placement/s1");
        claimed.Add("audit/0001/a");
        claimed.Add("snapshots/d/s/s1");
        claimed.Add("snapshots/d/s/s2");

        foreach (var key in claimed.Concat(Staging).Concat(Unclaimed))
        {
            await source.PutAsync(
                ObjectKey.Parse(key),
                _ => ValueTask.FromResult<Stream>(new MemoryStream([0x01], writable: false)),
                PutConditions.None,
                CancellationToken.None);
        }

        return source;
    }

    /// <summary>
    /// A store passed through that answers only so many listings, and refuses
    /// the next with the count it reached.
    /// </summary>
    /// <remarks>
    /// A sweep that never ended would list for ever, so this ends it in the
    /// test that started it, by a count of what it asked rather than by the
    /// clock: the stores here write to disk, and a slow disk under an honest
    /// pass outlasts any time a test could allow it.
    /// </remarks>
    private sealed class ListingBound(IObjectStore inner) : IObjectStore
    {
        /// <summary>
        /// The most listings one store here answers in a test: an honest test
        /// asks a store for fewer than fifty, and a sweep that never ended
        /// would ask past this in moments.
        /// </summary>
        private const int MostListings = 1_000;

        private int _listings;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            var listings = Interlocked.Increment(ref _listings);
            return listings > MostListings
                ? throw new InvalidOperationException(
                    $"The store was asked for listing {listings}, past the {MostListings} it answers in a test: a sweep that does not end.")
                : inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>A store passed through whose listings under no prefix are recorded entry by entry.</summary>
    private sealed class ListingObserver(IObjectStore inner) : IObjectStore
    {
        private readonly List<string> _wholeNamespace = [];

        public IReadOnlyList<string> WholeNamespaceEntries => _wholeNamespace;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                if (prefix.Value.Length == 0)
                {
                    _wholeNamespace.Add(entry.Key.Value);
                }

                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>A store that lists from the start whatever it is asked to resume after.</summary>
    private sealed class ResumeIgnoringStore(IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, ListOptions.Default, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
