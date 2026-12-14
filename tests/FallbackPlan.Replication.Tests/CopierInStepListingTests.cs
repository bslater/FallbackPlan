using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// What a pass holds while it compares the two stores (NFR-PERF-016,
/// FR-REP-005). Both stores list in ordinal key order, so a phase can be
/// answered by reading the destination's listing in step with the source's
/// rather than gathering one side's keys first. Gathered, the largest phase's
/// keys are held for the length of it, and at scale M that phase is nearly
/// the whole archive (phase-0 benchmarks §9).
/// </summary>
/// <remarks>
/// Memory is not measured here; how far a listing has been read is. A pass
/// that gathers a side's keys before it acts has read the whole phase from
/// that side by the time it writes the first object, and one that reads in
/// step has read barely past the key it writes.
/// </remarks>
[TestClass]
public sealed class CopierInStepListingTests
{
    private const int Blobs = 100;
    private const string Missing = "blobs/data/0000/k010";

    private string _root = null!;
    private LocalFileSystemObjectStore _source = null!;
    private LocalFileSystemObjectStore _destination = null!;

    [TestInitialize]
    public async Task SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"fbp-copier-in-step-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_root, "source"));
        Directory.CreateDirectory(Path.Combine(_root, "destination"));
        _source = new LocalFileSystemObjectStore(Path.Combine(_root, "source"));
        _destination = new LocalFileSystemObjectStore(Path.Combine(_root, "destination"));

        foreach (var key in Keys())
        {
            await PutAsync(_source, key);
        }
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
    public async Task Copy_APhase_IsAnsweredInStepWithTheDestinationsListing()
    {
        await SeedDestinationAsync(except: Missing);
        var listed = new CountingObjectStore(_destination);
        var destination = new FirstWriteObserver(listed, () => listed.EntriesYielded);

        var outcome = await StoreToStoreCopier.CopyAsync(
            _source, destination, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Copied);
        Assert.AreEqual((long)Blobs, outcome.AlreadyHeld, "the descriptor and every blob but one were held");

        // The descriptor, then the blobs up to the one the destination lacks
        // and at most one past it.
        Assert.IsLessThanOrEqualTo(
            13L,
            destination.ReadingAtFirstPut!.Value,
            $"the destination had listed {destination.ReadingAtFirstPut} entries before the pass put {Missing}");
    }

    [TestMethod]
    public async Task Converge_ThePushHalf_IsAnsweredInStepWithTheDestinationsListing()
    {
        await SeedDestinationAsync(except: Missing);
        var listed = new CountingObjectStore(_destination);
        var destination = new FirstWriteObserver(listed, () => listed.EntriesYielded);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, destination, KeepsEverything, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Copied);
        Assert.IsLessThanOrEqualTo(
            13L,
            destination.ReadingAtFirstPut!.Value,
            $"the destination had listed {destination.ReadingAtFirstPut} entries before the pass put {Missing}");
    }

    [TestMethod]
    public async Task Converge_TheDropHalf_ConfirmsEachKeyAtTheSourceInStep()
    {
        await SeedDestinationAsync(except: null);
        var listed = new CountingObjectStore(_source);
        var destination = new FirstWriteObserver(_destination, () => listed.EntriesYielded);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            listed, destination, key => !string.Equals(key, Missing, StringComparison.Ordinal),
            CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Deleted);
        Assert.IsFalse(
            (await _destination.GetMetadataAsync(ObjectKey.Parse(Missing), CancellationToken.None)).Found,
            "the one key the policy drops is gone");

        // The push half lists every object the source holds once, the
        // descriptor and the blobs. The drop half then reads the source's
        // blobs up to the one it drops and at most one past it.
        Assert.IsLessThanOrEqualTo(
            (long)(Blobs + 1 + 12),
            destination.ReadingAtFirstDelete!.Value,
            $"the source had listed {destination.ReadingAtFirstDelete} entries before the pass deleted {Missing}");
    }

    [TestMethod]
    public async Task Converge_ADropHalfWithNothingToDrop_DoesNotListTheSource()
    {
        // The source is asked only to confirm a key the policy would drop,
        // so a phase in which the destination holds nothing to drop never
        // opens the source's listing at all.
        await SeedDestinationAsync(except: null);
        var listed = new CountingObjectStore(_source);

        await StoreToStoreCopier.ConvergeAsync(
            listed, _destination, KeepsEverything, CancellationToken.None, scope: CopyScope.Incremental);

        var pushed = await CountedListingsAsync(scope: CopyScope.Incremental);
        Assert.HasCount(
            pushed,
            listed.Listings,
            $"the source was listed under [{string.Join(", ", listed.Listings.Select(prefix => $"'{prefix}'"))}]");
    }

    [TestMethod]
    public async Task Converge_TheDropHalf_KeepsWhatTheSourceDoesNotList()
    {
        // In step, a key the destination holds and the source does not is
        // met between two the source does list. It is kept, as it was when
        // the source's keys were gathered first: it may be an object's last
        // copy.
        await SeedDestinationAsync(except: null);
        await PutAsync(_destination, "blobs/data/0000/k010a");

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, _destination, key => key.StartsWith("repository-format", StringComparison.Ordinal),
            CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual((long)Blobs, outcome.Deleted, "every blob the source lists and the policy drops goes");
        Assert.IsTrue(
            (await _destination.GetMetadataAsync(ObjectKey.Parse("blobs/data/0000/k010a"), CancellationToken.None)).Found,
            "a key the source does not list stays");
    }

    private static bool KeepsEverything(string key) => true;

    /// <summary>How many listings a copy of the same scope opens at the source: one for each phase it carries.</summary>
    private async Task<int> CountedListingsAsync(CopyScope scope)
    {
        var listed = new CountingObjectStore(_source);
        await StoreToStoreCopier.CopyAsync(listed, _destination, CancellationToken.None, scope: scope);
        return listed.Listings.Count;
    }

    private static IEnumerable<string> Keys()
    {
        yield return "repository-format";
        for (var blob = 0; blob < Blobs; blob++)
        {
            yield return $"blobs/data/0000/k{blob:D3}";
        }
    }

    private async Task SeedDestinationAsync(string? except)
    {
        foreach (var key in Keys().Where(key => !string.Equals(key, except, StringComparison.Ordinal)))
        {
            await PutAsync(_destination, key);
        }
    }

    private static async Task PutAsync(LocalFileSystemObjectStore store, string key)
    {
        var payload = new byte[16];
        Random.Shared.NextBytes(payload);
        await store.PutAsync(
            ObjectKey.Parse(key),
            _ => ValueTask.FromResult<Stream>(new MemoryStream(payload, writable: false)),
            PutConditions.None,
            CancellationToken.None);
    }

    /// <summary>A store that takes a reading the first time it is written to, and the first time it is asked to delete.</summary>
    private sealed class FirstWriteObserver(IObjectStore inner, Func<long> reading) : IObjectStore
    {
        public long? ReadingAtFirstPut { get; private set; }

        public long? ReadingAtFirstDelete { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            ReadingAtFirstPut ??= reading();
            return inner.PutAsync(key, openContent, conditions, cancellationToken);
        }

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            ReadingAtFirstDelete ??= reading();
            return inner.DeleteAsync(key, conditions, cancellationToken);
        }
    }
}
