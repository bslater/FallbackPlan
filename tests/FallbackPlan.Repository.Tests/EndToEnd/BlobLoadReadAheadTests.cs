using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A reader's full load opens several blobs through their recovery footers at
/// once and admits each in the order the store lists them, and its targeted
/// load does the same in the order it is given the blobs (ADR-0242 and its
/// Amendment 7; NFR-PERF-001), so either serves every record from the blob a
/// load one at a time serves it from, and names the same blobs skipped in the
/// same order (NFR-REL-004: corruption is local).
/// </summary>
/// <remarks>
/// <para>
/// Every retention pass, restore of a whole snapshot and check loads every
/// blob, and each open is three ranged reads, one after another, to the
/// store. Opened one blob at a time, a load through an object store waited
/// out three round trips for every blob in the repository.
/// </para>
/// <para>
/// Order is what the load must keep. A record two blobs hold is served by the
/// first admitted, so a load that admitted blobs as their opens came back
/// would serve it from whichever blob happened to answer first. A copy of a
/// blob under a key that lists before it, whose reads are held until the
/// original's have begun, is that case made certain.
/// </para>
/// <para>
/// The targeted load is given the blobs a restore source's catalogue, an
/// adoption or a replica's proof needs, and asks each for its metadata
/// before the three reads of its open: four round trips a blob, waited out
/// one blob at a time through an object store until it went through the
/// same window. The order it keeps is the order it was given, which need not
/// be the listing's.
/// </para>
/// </remarks>
[TestClass]
public sealed class BlobLoadReadAheadTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task AFullLoad_HoldsEightFootersInFlight_ThroughAStoreWithARoundTrip_AndOneWideOne()
    {
        var store = await PublishAsync();
        using var keys = CreateKeys();

        var oneWide = new LatentObjectStore(store, TimeSpan.FromMilliseconds(5));
        using (var reader = new RepositoryReader(Repo, keys, oneWide) { FootersInFlight = 1 })
        {
            Assert.IsGreaterThan(8, await reader.LoadBlobsAsync(CancellationToken.None), "the scenario needs more blobs than a batch");
        }

        var eightWide = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        using (var reader = new RepositoryReader(Repo, keys, eightWide))
        {
            await reader.LoadBlobsAsync(CancellationToken.None);
        }

        Assert.AreEqual(2, oneWide.PeakReadsHeld, "one open at a time, its footer and envelope asked for together");
        Assert.AreEqual(16, eightWide.PeakReadsHeld, "eight opens at once, each holding its footer and envelope");
    }

    [TestMethod]
    public async Task ARecordTwoBlobsHold_IsServedByTheOneListedFirst_ThoughItsOpenComesBackLast()
    {
        var store = await PublishAsync();
        var dataKeys = await KeysAsync(store, "blobs/data/");
        var original = dataKeys[1];
        var copy = EarlierKey(dataKeys[0]);
        File.Copy(Path.Combine(StoreRoot, original.Value), Path.Combine(StoreRoot, copy.Value));
        using var keys = CreateKeys();

        var expected = new Dictionary<ObjectId, ObjectKey>();
        using (var oneWide = new RepositoryReader(Repo, keys, store) { FootersInFlight = 1 })
        {
            await oneWide.LoadBlobsAsync(CancellationToken.None);
            foreach (var record in oneWide.AllRecords)
            {
                Assert.IsTrue(oneWide.TryLocateRecord(record.ObjectId, out var at, out _));
                expected[record.ObjectId] = at;
            }
        }

        var held = new HeldUntilAskedStore(store, held: copy, later: original);
        using var eightWide = new RepositoryReader(Repo, keys, held);
        await eightWide.LoadBlobsAsync(CancellationToken.None);

        Assert.IsTrue(held.LaterAskedWhileHeld, "the original was opened while the copy's reads were held");
        var originals = 0;
        foreach (var (objectId, at) in expected)
        {
            Assert.IsTrue(eightWide.TryLocateRecord(objectId, out var located, out _));
            Assert.AreEqual(at, located, $"{objectId} is served from another blob");
            originals += at == copy ? 1 : 0;
        }

        Assert.IsGreaterThan(0, originals, "the copy served none of the records it shares with the original");
    }

    [TestMethod]
    public async Task BlobsThatWillNotOpen_AreSkippedInListingOrder_AndTheRestLoadAsOneAtATimeLoadsThem()
    {
        var store = await PublishAsync();
        var dataKeys = await KeysAsync(store, "blobs/data/");
        File.WriteAllBytes(Path.Combine(StoreRoot, dataKeys[2].Value), [1, 2, 3]);
        var truncated = Path.Combine(StoreRoot, dataKeys[6].Value);
        var bytes = File.ReadAllBytes(truncated);
        File.WriteAllBytes(truncated, bytes[..^7]);
        using var keys = CreateKeys();

        int oneOpened;
        IReadOnlyList<SkippedBlob> oneSkipped;
        using (var oneWide = new RepositoryReader(Repo, keys, store) { FootersInFlight = 1 })
        {
            oneOpened = await oneWide.LoadBlobsAsync(CancellationToken.None);
            oneSkipped = oneWide.SkippedBlobs;
        }

        using var eightWide = new RepositoryReader(
            Repo, keys, new HeldUntilAskedStore(store, held: dataKeys[0], later: dataKeys[7]));
        Assert.AreEqual(oneOpened, await eightWide.LoadBlobsAsync(CancellationToken.None));

        CollectionAssert.AreEqual(new[] { dataKeys[2], dataKeys[6] }, oneSkipped.Select(skip => skip.Key).ToArray());
        CollectionAssert.AreEqual(oneSkipped.ToArray(), eightWide.SkippedBlobs.ToArray());
    }

    [TestMethod]
    public async Task ATargetedLoad_HoldsEightOpensInFlight_ThroughAStoreWithARoundTrip_AndOneWideOne()
    {
        var store = await PublishAsync();
        var named = await KeysAsync(store, "blobs/");
        Assert.IsGreaterThan(8, named.Count, "the scenario needs more blobs than a batch");
        using var keys = CreateKeys();

        var oneWide = new LatentObjectStore(store, TimeSpan.FromMilliseconds(5));
        using (var reader = new RepositoryReader(Repo, keys, oneWide) { FootersInFlight = 1 })
        {
            Assert.AreEqual(named.Count, await reader.LoadBlobsAsync(named, CancellationToken.None));
        }

        var eightWide = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        using (var reader = new RepositoryReader(Repo, keys, eightWide))
        {
            Assert.AreEqual(named.Count, await reader.LoadBlobsAsync(named, CancellationToken.None));
        }

        Assert.AreEqual(2, oneWide.PeakReadsHeld, "one open at a time, its footer and envelope asked for together");
        Assert.AreEqual(16, eightWide.PeakReadsHeld, "eight opens at once, each holding its footer and envelope");
    }

    [TestMethod]
    public async Task ARecordTwoNamedBlobsHold_IsServedByTheOneNamedFirst_ThoughItListsLater_AndItsOpenComesBackLast()
    {
        var store = await PublishAsync();
        var dataKeys = await KeysAsync(store, "blobs/data/");
        var original = dataKeys[1];
        var copy = EarlierKey(dataKeys[0]);
        File.Copy(Path.Combine(StoreRoot, original.Value), Path.Combine(StoreRoot, copy.Value));
        ObjectKey[] named = [original, dataKeys[2], copy, dataKeys[3]];
        using var keys = CreateKeys();

        var expected = new Dictionary<ObjectId, ObjectKey>();
        using (var oneWide = new RepositoryReader(Repo, keys, store) { FootersInFlight = 1 })
        {
            Assert.AreEqual(named.Length, await oneWide.LoadBlobsAsync(named, CancellationToken.None));
            foreach (var record in oneWide.AllRecords)
            {
                Assert.IsTrue(oneWide.TryLocateRecord(record.ObjectId, out var at, out _));
                expected[record.ObjectId] = at;
            }
        }

        var held = new HeldUntilAskedStore(store, held: original, later: copy);
        using var eightWide = new RepositoryReader(Repo, keys, held);
        Assert.AreEqual(named.Length, await eightWide.LoadBlobsAsync(named, CancellationToken.None));

        Assert.IsTrue(held.LaterAskedWhileHeld, "the copy was opened while the original's reads were held");
        var originals = 0;
        foreach (var (objectId, at) in expected)
        {
            Assert.IsTrue(eightWide.TryLocateRecord(objectId, out var located, out _));
            Assert.AreEqual(at, located, $"{objectId} is served from another blob");
            originals += at == original ? 1 : 0;
        }

        Assert.IsGreaterThan(0, originals, "the original served none of the records it shares with the copy");
    }

    [TestMethod]
    public async Task NamedBlobsThatWillNotOpen_OrAreNotHeld_AreSkippedInTheOrderNamed_AndTheRestLoadAsOneAtATimeLoadsThem()
    {
        var store = await PublishAsync();
        var dataKeys = await KeysAsync(store, "blobs/data/");
        File.WriteAllBytes(Path.Combine(StoreRoot, dataKeys[2].Value), [1, 2, 3]);
        var truncated = Path.Combine(StoreRoot, dataKeys[6].Value);
        var bytes = File.ReadAllBytes(truncated);
        File.WriteAllBytes(truncated, bytes[..^7]);
        var absent = EarlierKey(dataKeys[0]);
        var named = Enumerable.Reverse(dataKeys).ToList();
        named.Insert(1, absent);
        using var keys = CreateKeys();

        int oneOpened;
        IReadOnlyList<SkippedBlob> oneSkipped;
        using (var oneWide = new RepositoryReader(Repo, keys, store) { FootersInFlight = 1 })
        {
            oneOpened = await oneWide.LoadBlobsAsync(named, CancellationToken.None);
            oneSkipped = oneWide.SkippedBlobs;
        }

        using var eightWide = new RepositoryReader(
            Repo, keys, new HeldUntilAskedStore(store, held: named[0], later: named[7]));
        Assert.AreEqual(oneOpened, await eightWide.LoadBlobsAsync(named, CancellationToken.None));

        CollectionAssert.AreEqual(new[] { absent, dataKeys[6], dataKeys[2] }, oneSkipped.Select(skip => skip.Key).ToArray());
        CollectionAssert.AreEqual(oneSkipped.ToArray(), eightWide.SkippedBlobs.ToArray());
    }

    [TestMethod]
    public async Task ANamedBlobWhoseReadFails_FailsTheTargetedLoad_AndLeavesNoReadRunning()
    {
        var store = await PublishAsync();
        var named = await KeysAsync(store, "blobs/");
        var failing = new FailingReadStore(store, failsAt: named[2]);
        using var keys = CreateKeys();
        using var reader = new RepositoryReader(Repo, keys, failing);

        await Assert.ThrowsExactlyAsync<IOException>(async () => await reader.LoadBlobsAsync(named, CancellationToken.None));

        Assert.IsGreaterThan(1, failing.PeakReadsRunning, "the failing read was not one of several in flight");
        Assert.AreEqual(0, failing.ReadsRunning);
    }

    [TestMethod]
    public void AReader_OpensEightFootersAtOnce_UnlessToldOtherwise_AndRefusesFewerThanOne()
    {
        using var keys = CreateKeys();
        using var reader = new RepositoryReader(Repo, keys, CreateStore());

        Assert.AreEqual(8, reader.FootersInFlight);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RepositoryReader(Repo, keys, CreateStore()) { FootersInFlight = 0 });
    }

    /// <summary>
    /// Publishes a 3 MiB file of incompressible bytes, which small blobs cut
    /// into a dozen data blobs, and a small one beside it.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishAsync()
    {
        var bytes = new byte[3 * 1024 * 1024];
        new Random(20261227).NextBytes(bytes);
        var source = new FakeFileSystemSource();
        source.AddFile("big.bin", bytes);
        source.AddFile("small.bin", [1, 2, 3]);

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x5D, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "blob-load-read-ahead-tests/1.0",
            },
            CancellationToken.None);

        return store;
    }

    private static async Task<List<ObjectKey>> KeysAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    /// <summary>
    /// A key that sorts just before <paramref name="key"/>: its last hex digit
    /// that can be lowered, lowered by one.
    /// </summary>
    private static ObjectKey EarlierKey(ObjectKey key)
    {
        var characters = key.Value.ToCharArray();
        for (var index = characters.Length - 1; index >= 0; index--)
        {
            if (characters[index] is >= '1' and <= '9' or >= 'b' and <= 'f')
            {
                characters[index]--;
                return ObjectKey.Parse(new string(characters));
            }

            if (characters[index] == 'a')
            {
                characters[index] = '9';
                return ObjectKey.Parse(new string(characters));
            }
        }

        throw new InvalidOperationException($"no digit of {key} can be lowered");
    }

    /// <summary>
    /// Fails every read of one blob after a short wait, and holds every other
    /// read longer, counting the reads still running.
    /// </summary>
    private sealed class FailingReadStore(IObjectStore inner, ObjectKey failsAt) : IObjectStore
    {
        private int _running;
        private int _peak;

        public int ReadsRunning => Volatile.Read(ref _running);

        public int PeakReadsRunning => Volatile.Read(ref _peak);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var running = Interlocked.Increment(ref _running);
            int peak;
            while (running > (peak = Volatile.Read(ref _peak))
                && Interlocked.CompareExchange(ref _peak, running, peak) != peak)
            {
            }

            try
            {
                if (key == failsAt)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
                    throw new IOException($"the read of {key} failed");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200), CancellationToken.None);
                return await inner.OpenReadAsync(key, range, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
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
    /// Holds every read of one blob until a read of a later blob is asked
    /// for, or two seconds have passed, so the later blob's open comes back
    /// first wherever several are in flight.
    /// </summary>
    private sealed class HeldUntilAskedStore(IObjectStore inner, ObjectKey held, ObjectKey later) : IObjectStore
    {
        private readonly TaskCompletionSource _laterAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _holding;

        public bool LaterAskedWhileHeld { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key == later && !_laterAsked.Task.IsCompleted)
            {
                LaterAskedWhileHeld = Volatile.Read(ref _holding) > 0;
                _laterAsked.TrySetResult();
            }

            if (key == held)
            {
                Interlocked.Increment(ref _holding);
                try
                {
                    await Task.WhenAny(_laterAsked.Task, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
                    await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _holding);
                }
            }

            return await inner.OpenReadAsync(key, range, cancellationToken);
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
