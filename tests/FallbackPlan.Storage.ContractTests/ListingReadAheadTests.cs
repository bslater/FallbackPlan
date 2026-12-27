using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Storage.ContractTests;

/// <summary>
/// What a reader lists and reads whole, it fetches several objects at a time
/// and takes back in the order the store listed them (ADR-0241 Amendment 1;
/// NFR-PERF-001), and whatever else a reader fetches for each listed object
/// it fetches the same way, releasing what it fetched and never took
/// (ADR-0242). Through an object store each fetch is a round trip, so a
/// reader that waited for each in turn waited on every round trip. What it
/// reads whole it holds to a budget of listed bytes, the largest metadata
/// object unless told otherwise, so it never holds more at once than the
/// largest single read did (ADR-0242 Amendment 5).
/// </summary>
/// <remarks>
/// How many are fetched at once is counted by the most reads a store with a
/// round trip holds together, which is the same on a loaded machine. A reader
/// that stops early, or whose fetch fails, is held to leaving no fetch
/// running behind it: a fetch outliving its read would hold the store's
/// stream open after the caller believes it is done.
/// </remarks>
[TestClass]
public sealed class ListingReadAheadTests : IDisposable
{
    private const int Objects = 20;

    private static readonly ObjectPrefix Prefix = ObjectPrefix.Parse("listed/");

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-listing-read-ahead", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public async Task EachListedObject_IsTakenBackInListingOrder_ThoughALaterFetchComesBackFirst()
    {
        var store = Fill();
        var holding = new FirstReadHeldStore(store, Key(0), Key(7));

        var read = new List<(string Key, string Content)>();
        await foreach (var listed in ListingReadAhead.ReadAsync(holding, Prefix, ListingReadAhead.DefaultInFlight, CancellationToken.None))
        {
            read.Add((listed.Entry.Key.Value, System.Text.Encoding.UTF8.GetString(listed.Content!)));
        }

        Assert.IsTrue(holding.LaterAskedWhileHeld, "the eighth object was asked for while the first was held");
        CollectionAssert.AreEqual(
            Enumerable.Range(0, Objects).Select(index => (Key(index), Body(index))).ToArray(),
            read.ToArray());
    }

    [TestMethod]
    public async Task AsManyFetchesAsItIsGiven_AreHeldAtOnce_AndEightUnlessToldOtherwise()
    {
        var store = Fill();

        // A fetch starts as its key is listed, so those it starts are all held
        // long before the first is let go.
        var three = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));
        Assert.AreEqual(Objects, await CountAsync(three, inFlight: 3));
        var eight = new LatentObjectStore(store, TimeSpan.FromMilliseconds(100));
        Assert.AreEqual(Objects, await CountAsync(eight, ListingReadAhead.DefaultInFlight));

        Assert.AreEqual(3, three.PeakReadsHeld);
        Assert.AreEqual(8, eight.PeakReadsHeld);
        Assert.AreEqual(8, ListingReadAhead.DefaultInFlight);
    }

    [TestMethod]
    public async Task AnObjectGoneBeforeItsFetch_ComesBackListed_WithNoContent()
    {
        var store = new GoneStore(Fill(), Key(4));

        var read = new List<ListedObject>();
        await foreach (var listed in ListingReadAhead.ReadAsync(store, Prefix, ListingReadAhead.DefaultInFlight, CancellationToken.None))
        {
            read.Add(listed);
        }

        Assert.HasCount(Objects, read);
        Assert.IsNull(read[4].Content);
        Assert.AreEqual(Key(4), read[4].Entry.Key.Value);
        Assert.AreEqual(Objects - 1, read.Count(listed => listed.Content is not null));
    }

    [TestMethod]
    public async Task AReaderThatStopsEarly_CancelsTheFetchesItDidNotTake_AndLeavesNoneRunning()
    {
        // The first read comes back at once; every other is held until it is
        // cancelled, so only a read that cancels them returns in time.
        var store = new InFlightStore(Fill(), key => key == Key(0) ? TimeSpan.Zero : TimeSpan.FromSeconds(30), failing: null);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await foreach (var _ in ListingReadAhead.ReadAsync(store, Prefix, ListingReadAhead.DefaultInFlight, CancellationToken.None))
        {
            break;
        }

        Assert.IsLessThan(TimeSpan.FromSeconds(20), clock.Elapsed, "the fetches the reader did not take were waited for, not cancelled");
        Assert.AreEqual(8, store.Started, "the read had eight fetches started when it was stopped");
        Assert.AreEqual(1, store.Finished, "a fetch the reader did not take ran to its end");
        Assert.AreEqual(0, store.Running, "a fetch outlived the read");
    }

    [TestMethod]
    public async Task AFetchThatFails_FailsTheRead_AndLeavesNoFetchRunning()
    {
        var store = new InFlightStore(Fill(), _ => TimeSpan.FromMilliseconds(50), failing: Key(2));

        await Assert.ThrowsExactlyAsync<IOException>(async () =>
        {
            await foreach (var _ in ListingReadAhead.ReadAsync(store, Prefix, ListingReadAhead.DefaultInFlight, CancellationToken.None))
            {
            }
        });

        Assert.AreEqual(0, store.Running, "a fetch outlived the read");
    }

    [TestMethod]
    public async Task AFetchedValueTheReaderDidNotTake_IsReleased_AndOneItTookIsNot()
    {
        var released = new List<int>();

        await foreach (var taken in ListingReadAhead.FetchAsync(
            Fill().ListAsync(Prefix, ListOptions.Default, CancellationToken.None),
            (entry, _) => Task.FromResult(int.Parse(entry.Key.Value["listed/".Length..], System.Globalization.CultureInfo.InvariantCulture)),
            ListingReadAhead.DefaultInFlight,
            value => released.Add(value),
            CancellationToken.None))
        {
            Assert.AreEqual(0, taken);
            break;
        }

        CollectionAssert.AreEqual(Enumerable.Range(1, 7).ToArray(), released.ToArray());
    }

    [TestMethod]
    public async Task AFetchThatFails_ReleasesTheValuesFetchedBehindIt()
    {
        var released = new List<int>();

        await Assert.ThrowsExactlyAsync<IOException>(async () =>
        {
            await foreach (var _ in ListingReadAhead.FetchAsync(
                Fill().ListAsync(Prefix, ListOptions.Default, CancellationToken.None),
                (entry, _) =>
                {
                    var index = int.Parse(entry.Key.Value["listed/".Length..], System.Globalization.CultureInfo.InvariantCulture);
                    return index == 0 ? Task.FromException<int>(new IOException("the first fetch failed")) : Task.FromResult(index);
                },
                ListingReadAhead.DefaultInFlight,
                value => released.Add(value),
                CancellationToken.None))
            {
            }
        });

        CollectionAssert.AreEqual(Enumerable.Range(1, 7).ToArray(), released.ToArray());
    }

    [TestMethod]
    public async Task WholeReads_HoldNoMoreListedBytesThanTheyAreGiven_AndOneLargerIsReadAlone()
    {
        var store = FillSized(count: 12, size: index => index == 5 ? 150 : 40);
        var watched = new RunningStore(store, SizedKey(5));

        var read = new List<string>();
        await foreach (var listed in ListingReadAhead.ReadAsync(
            watched, store.ListAsync(Sized, ListOptions.Default, CancellationToken.None),
            ListingReadAhead.DefaultInFlight, bytesInFlight: 100, CancellationToken.None))
        {
            Assert.HasCount(listed.Entry.Key.Value == SizedKey(5) ? 150 : 40, listed.Content!);
            read.Add(listed.Entry.Key.Value);
        }

        CollectionAssert.AreEqual(Enumerable.Range(0, 12).Select(SizedKey).ToArray(), read.ToArray());
        Assert.AreEqual(2, watched.PeakRunning, "two of 40 bytes fit in 100, and a third does not");
        Assert.IsTrue(watched.LargeReadAlone, "one larger than the budget is read with nothing beside it");
        Assert.AreEqual(2, watched.PeakRunningAfterLarge, "and once it is taken, two at a time again");
    }

    [TestMethod]
    public async Task WholeReads_HoldTheLargestMetadataObjectOfListedBytes_UnlessToldOtherwise()
    {
        var latent = new LatentObjectStore(Fill(), TimeSpan.FromMilliseconds(100));
        var claimed = new ClaimedLengthStore(latent, 6 * 1024 * 1024);

        Assert.AreEqual(Objects, await CountAsync(claimed, ListingReadAhead.DefaultInFlight));

        Assert.AreEqual(FallbackPlan.Domain.FormatLimits.MaxMetadataObjectSize, ListingReadAhead.DefaultBytesInFlight);
        Assert.AreEqual(2, latent.PeakReadsHeld, "two listed at 6 MiB fit in 16 MiB, and a third does not");
    }

    [TestMethod]
    public async Task AFetchOfLessThanTheWholeObject_IsNotHeldToItsListedBytes()
    {
        var latent = new LatentObjectStore(Fill(), TimeSpan.FromMilliseconds(100));
        var claimed = new ClaimedLengthStore(latent, 64 * 1024 * 1024);

        var count = 0;
        await foreach (var outcome in ListingReadAhead.FetchAsync(
            claimed.ListAsync(Prefix, ListOptions.Default, CancellationToken.None),
            async (entry, token) =>
            {
                using var read = await claimed.OpenReadAsync(entry.Key, new ObjectRange(0, 1), token);
                return read.Outcome;
            },
            ListingReadAhead.DefaultInFlight,
            release: null,
            CancellationToken.None))
        {
            Assert.AreEqual(OpenReadOutcome.Found, outcome);
            count++;
        }

        Assert.AreEqual(Objects, count);
        Assert.AreEqual(8, latent.PeakReadsHeld);
    }

    [TestMethod]
    public async Task AFetchGivenAByteBudget_IsHeldToItsListedBytes_AndOneLargerIsFetchedAlone()
    {
        var store = FillSized(count: 12, size: index => index == 5 ? 150 : 40);
        var watched = new RunningStore(store, SizedKey(5));

        var fetched = new List<string>();
        await foreach (var key in ListingReadAhead.FetchAsync(
            store.ListAsync(Sized, ListOptions.Default, CancellationToken.None),
            async (entry, token) =>
            {
                using var read = await watched.OpenReadAsync(entry.Key, range: null, token);
                return entry.Key.Value;
            },
            ListingReadAhead.DefaultInFlight,
            bytesInFlight: 100,
            release: null,
            CancellationToken.None))
        {
            fetched.Add(key);
        }

        CollectionAssert.AreEqual(Enumerable.Range(0, 12).Select(SizedKey).ToArray(), fetched.ToArray());
        Assert.AreEqual(2, watched.PeakRunning, "two of 40 bytes fit in 100, and a third does not");
        Assert.IsTrue(watched.LargeReadAlone, "one larger than the budget is fetched with nothing beside it");
    }

    [TestMethod]
    public void AFetchGivenABudgetBelowOneByte_IsRefused_AsItIsAskedFor() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => ListingReadAhead.FetchAsync(
                Fill().ListAsync(Prefix, ListOptions.Default, CancellationToken.None),
                (entry, _) => Task.FromResult(entry), ListingReadAhead.DefaultInFlight, bytesInFlight: 0,
                release: null, CancellationToken.None));

    [TestMethod]
    public void ABudgetBelowOneByte_IsRefused_AsTheReadIsAskedFor() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => ListingReadAhead.ReadAsync(
                Fill(), Fill().ListAsync(Prefix, ListOptions.Default, CancellationToken.None),
                ListingReadAhead.DefaultInFlight, bytesInFlight: 0, CancellationToken.None));

    [TestMethod]
    public void AWidthBelowOne_IsRefused_AsTheReadIsAskedFor() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => ListingReadAhead.ReadAsync(Fill(), Prefix, inFlight: 0, CancellationToken.None));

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

    private static readonly ObjectPrefix Sized = ObjectPrefix.Parse("sized/");

    private static string Key(int index) => $"listed/{index:D3}";

    private static string SizedKey(int index) => $"sized/{index:D3}";

    private static string Body(int index) => $"object {index}";

    private static async Task<int> CountAsync(IObjectStore store, int inFlight)
    {
        var count = 0;
        await foreach (var listed in ListingReadAhead.ReadAsync(store, Prefix, inFlight, CancellationToken.None))
        {
            Assert.IsNotNull(listed.Content);
            count++;
        }

        return count;
    }

    private LocalFileSystemObjectStore Fill()
    {
        var folder = Path.Combine(_root, "store", "listed");
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
            for (var index = 0; index < Objects; index++)
            {
                File.WriteAllText(Path.Combine(_root, "store", Key(index)), Body(index));
            }
        }

        return new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
    }

    private LocalFileSystemObjectStore FillSized(int count, Func<int, int> size)
    {
        Directory.CreateDirectory(Path.Combine(_root, "store", "sized"));
        for (var index = 0; index < count; index++)
        {
            File.WriteAllBytes(Path.Combine(_root, "store", SizedKey(index)), new byte[size(index)]);
        }

        return new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
    }

    /// <summary>Lists every object at the length it is given, whatever it holds.</summary>
    private sealed class ClaimedLengthStore(IObjectStore inner, long claimed) : IObjectStore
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
            inner.ListAsync(prefix, options, cancellationToken).Select(entry => entry with { Length = claimed });

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>
    /// Holds each read 100 ms, counts the most running at once, before and
    /// after the read of <c>large</c>, and whether that read ran with no other
    /// beside it.
    /// </summary>
    private sealed class RunningStore(IObjectStore inner, string large) : ReadingStore(inner)
    {
        private int _running;
        private int _peak;
        private int _peakAfterLarge;
        private volatile bool _largeSeen;
        private volatile bool _largeRunning;
        private volatile bool _besideLarge;
        private volatile bool _largeStartedAlone;

        public int PeakRunning => Volatile.Read(ref _peak);

        public int PeakRunningAfterLarge => Volatile.Read(ref _peakAfterLarge);

        public bool LargeReadAlone => _largeStartedAlone && !_besideLarge;

        public override async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var running = Interlocked.Increment(ref _running);
            InterlockedMax(ref _peak, running);
            if (key.Value == large)
            {
                _largeStartedAlone = running == 1;
                _largeRunning = true;
                _largeSeen = true;
            }
            else if (_largeRunning)
            {
                _besideLarge = true;
            }
            else if (_largeSeen)
            {
                InterlockedMax(ref _peakAfterLarge, running);
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
                return await Inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                if (key.Value == large)
                {
                    _largeRunning = false;
                }

                Interlocked.Decrement(ref _running);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            var seen = Volatile.Read(ref target);
            while (value > seen)
            {
                var previous = Interlocked.CompareExchange(ref target, value, seen);
                if (previous == seen)
                {
                    return;
                }

                seen = previous;
            }
        }
    }

    /// <summary>Passes everything on but reads, which a subclass answers.</summary>
    private abstract class ReadingStore(IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        protected IObjectStore Inner => inner;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public abstract ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken);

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
    /// Holds the read of one key until a later key's read is asked for, or
    /// two seconds have passed, so a later object's fetch comes back first
    /// wherever several are in flight.
    /// </summary>
    private sealed class FirstReadHeldStore(IObjectStore inner, string held, string later) : ReadingStore(inner)
    {
        private readonly TaskCompletionSource _laterAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _holding;

        public bool LaterAskedWhileHeld { get; private set; }

        public override async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key.Value == later)
            {
                LaterAskedWhileHeld = _holding;
                _laterAsked.TrySetResult();
            }

            if (key.Value == held)
            {
                _holding = true;
                await Task.WhenAny(_laterAsked.Task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
                _holding = false;
            }

            return await Inner.OpenReadAsync(key, range, cancellationToken);
        }
    }

    /// <summary>Answers one key as no longer held, as a store does for an object deleted since it was listed.</summary>
    private sealed class GoneStore(IObjectStore inner, string gone) : ReadingStore(inner)
    {
        public override ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            key.Value == gone ? ValueTask.FromResult(OpenReadResult.NotFound) : Inner.OpenReadAsync(key, range, cancellationToken);
    }

    /// <summary>
    /// Holds each read as long as <c>delay</c> says, or until it is
    /// cancelled, and counts the reads started, finished and still running;
    /// the read of <c>failing</c>, if named, fails once it has been held.
    /// </summary>
    private sealed class InFlightStore(IObjectStore inner, Func<string, TimeSpan> delay, string? failing) : ReadingStore(inner)
    {
        private int _started;
        private int _finished;
        private int _running;

        public int Started => Volatile.Read(ref _started);

        public int Finished => Volatile.Read(ref _finished);

        public int Running => Volatile.Read(ref _running);

        public override async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _started);
            Interlocked.Increment(ref _running);
            try
            {
                await Task.Delay(delay(key.Value), cancellationToken);
                if (key.Value == failing)
                {
                    throw new IOException("the store failed the read");
                }

                var read = await Inner.OpenReadAsync(key, range, cancellationToken);
                Interlocked.Increment(ref _finished);
                return read;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
