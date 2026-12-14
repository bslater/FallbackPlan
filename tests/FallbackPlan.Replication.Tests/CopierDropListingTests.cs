using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Replication.Tests;

/// <summary>
/// What a convergence lists at the destination for its drop half
/// (NFR-PERF-016, FR-GC-010). The drop half lets go only a key the destination
/// holds, the source lists and the policy drops. The push half reads the
/// destination's listing of each phase in step with the source's, so it meets
/// every such key on its way. A phase in which it met none has nothing for the
/// drop half, and is not listed again.
/// </summary>
/// <remarks>
/// The listings are counted by prefix at the destination. A phase listed twice
/// is the cost ADR-0056 Amendment 2 measured, a listing of each side again
/// after the push, and at scale M the data blobs' phase is nearly the whole
/// archive.
/// </remarks>
[TestClass]
public sealed class CopierDropListingTests
{
    private const int Blobs = 20;
    private const string OldSnapshot = "snapshots/device-a/set-a/s1";
    private const string LastBlob = "blobs/data/0000/k019";
    private const int StoppedShort = 3007;

    private string _root = null!;
    private LocalFileSystemObjectStore _source = null!;
    private LocalFileSystemObjectStore _destination = null!;

    [TestInitialize]
    public async Task SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), $"fbp-copier-drop-listing-{Guid.NewGuid():N}");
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
    public async Task Converge_WithWorkAndNothingToDrop_ListsEachDestinationPhaseOnce()
    {
        await SeedDestinationAsync(except: "blobs/data/0000/k005");
        var destination = new CountingObjectStore(_destination);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, destination, KeepsEverything, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Copied, "the pass had work");
        Assert.AreEqual(0L, outcome.Deleted);
        AssertListedOnce(destination);
    }

    [TestMethod]
    public async Task Converge_Reconciling_WithNothingToDrop_DoesNotSweepTheDestinationsNamespace()
    {
        // The catch-all's push half asks about each key one at a time and
        // lists nothing at the destination; its drop half sweeps the whole
        // namespace there, resuming past each named range.
        await SeedDestinationAsync(except: null);
        var destination = new CountingObjectStore(_destination);

        await StoreToStoreCopier.ConvergeAsync(
            _source, destination, KeepsEverything, CancellationToken.None, scope: CopyScope.Reconcile);

        Assert.DoesNotContain(string.Empty, destination.Listings, Shown(destination));
        AssertListedOnce(destination);
    }

    [TestMethod]
    public async Task Converge_DroppingOneSnapshot_ListsOnlyTheSnapshotsAgain()
    {
        await SeedDestinationAsync(except: null);
        var destination = new CountingObjectStore(_destination);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, destination, key => key != OldSnapshot, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Deleted);
        Assert.IsFalse(await HeldAsync(OldSnapshot), "the snapshot the policy drops is gone");
        Assert.AreEqual(2, destination.Listings.Count(prefix => prefix == "snapshots/"), Shown(destination));
        Assert.AreEqual(1, destination.Listings.Count(prefix => prefix == "blobs/"), Shown(destination));
    }

    [TestMethod]
    public async Task Converge_AKeyThePolicyDropsAfterEveryKeyItKeeps_IsStillLetGo()
    {
        // The push half asks the destination about the dropped key itself:
        // no kept key after it would have read the destination's listing as
        // far.
        await SeedDestinationAsync(except: null);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, _destination, key => key != LastBlob, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Deleted);
        Assert.IsFalse(await HeldAsync(LastBlob));
    }

    [TestMethod]
    public async Task Converge_AKeyThePolicyDropsThatTheDestinationLacks_IsNothingToDrop()
    {
        await SeedDestinationAsync(except: LastBlob);
        var destination = new CountingObjectStore(_destination);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, destination, key => key != LastBlob, CancellationToken.None, scope: CopyScope.Incremental);

        Assert.AreEqual(0L, outcome.Copied, "a key the policy drops is not sent");
        Assert.AreEqual(0L, outcome.Deleted);
        AssertListedOnce(destination);
    }

    [TestMethod]
    public async Task Converge_AKeyToDropFollowedByOneTheDestinationLacks_IsStillLetGo()
    {
        await SeedDestinationAsync(except: LastBlob);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, _destination, key => key is not ("blobs/data/0000/k000" or LastBlob), CancellationToken.None,
            scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Deleted);
        Assert.IsFalse(await HeldAsync("blobs/data/0000/k000"));
    }

    [TestMethod]
    public async Task Converge_AnUnclaimedKeyThePolicyDrops_IsStillLetGo()
    {
        // The catch-all's push half has no listing of the destination to read
        // in step, and asks about the key alone.
        const string Unclaimed = "something-else/object-c";
        await PutAsync(_source, Unclaimed);
        await SeedDestinationAsync(except: null);
        await PutAsync(_destination, Unclaimed);

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, _destination, key => key != Unclaimed, CancellationToken.None, scope: CopyScope.Reconcile);

        Assert.AreEqual(1L, outcome.Deleted);
        Assert.IsFalse(await HeldAsync(Unclaimed));
    }

    [TestMethod]
    public async Task Converge_ARefusal_NamesThePhaseBeneathIt_ThoughThatPhaseHasNothingToDrop()
    {
        // The phase beneath the snapshots is the audit records', which hold
        // nothing the policy drops. The pass still left it as it was, and says
        // so from there.
        await SeedDestinationAsync(except: null);
        var refusing = new DeleteFaultingObjectStore(_destination);
        refusing.ArmThrow(key => key.StartsWith("snapshots/", StringComparison.Ordinal));
        var log = new RecordingLogger();

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            _source, refusing, key => key is not (OldSnapshot or LastBlob), CancellationToken.None,
            logger: log, scope: CopyScope.Incremental);

        Assert.AreEqual(1L, outcome.Refused);
        Assert.AreEqual(1L, outcome.HeldBack, "the blob the policy drops is held back beneath the refusal");
        Assert.IsTrue(await HeldAsync(LastBlob));
        var stopped = Assert.ContainsSingle(log.Records.Where(record => record.EventId == StoppedShort));
        Assert.AreEqual(LogLabel.Of("audit/"), stopped.Values.First(value => value.Key == "Phase").Value);
    }

    private static bool KeepsEverything(string key) => true;

    private static void AssertListedOnce(CountingObjectStore destination) =>
        Assert.HasCount(destination.Listings.Distinct(StringComparer.Ordinal).Count(), destination.Listings, Shown(destination));

    private static string Shown(CountingObjectStore store) =>
        $"the destination was listed under [{string.Join(", ", store.Listings.Select(prefix => $"'{prefix}'"))}]";

    private static IEnumerable<string> Keys()
    {
        yield return "repository-format";
        for (var blob = 0; blob < Blobs; blob++)
        {
            yield return $"blobs/data/0000/k{blob:D3}";
        }

        yield return "index/delta/00000001/delta-a";
        yield return "audit/record-a";
        yield return OldSnapshot;
        yield return "snapshots/device-a/set-a/s2";
    }

    private async Task<bool> HeldAsync(string key) =>
        (await _destination.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found;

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
}
