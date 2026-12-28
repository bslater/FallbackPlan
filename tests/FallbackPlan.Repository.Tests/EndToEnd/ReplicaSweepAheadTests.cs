using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A segment of a replica sweep checks up to eight of its blobs at once and
/// says what a segment checking one at a time says: the same blobs read, the
/// same findings in key order, the same cursor and the same stall, so the
/// circuit covers the replica as it did (FR-VER-002). What it holds at once
/// is bounded by stated numbers (NFR-PERF-001).
/// </summary>
/// <remarks>
/// <para>
/// A segment opens each blob, reads it whole and asks the source for its
/// length. It did that for one blob, then the next, holding the process's one
/// transfer worker while it waited out every round trip of every blob in turn.
/// </para>
/// <para>
/// The byte budget is judged as before. A blob passed over as archived spends
/// none of it, and the first blob read is read whatever its size, including
/// where the blob before it is still being checked when the next is weighed.
/// </para>
/// </remarks>
[TestClass]
public sealed class ReplicaSweepAheadTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xE7, 16).ToArray();

    [TestMethod]
    public async Task ASegment_ChecksEightBlobsAtOnce_AndNoMore_AndSaysWhatASegmentOfOneAtATimeSays()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var listed = await ListedAsync(store);
            var damaged = listed.Where((_, index) => index % 3 == 1).ToArray();
            foreach (var key in damaged)
            {
                await FlipAByteAsync(store, ObjectKey.Parse(key));
            }

            var oneWide = new BlobReadGauge(TimeSpan.FromMilliseconds(5));
            var one = await SweepAsync(keys, oneWide.Wrap(store), store, inFlight: 1);
            var eightWide = new BlobReadGauge(TimeSpan.FromMilliseconds(20));
            var eight = await SweepAsync(keys, eightWide.Wrap(store), store);

            Assert.IsGreaterThanOrEqualTo(16, listed.Length, "premise: the segment holds more blobs than a window does");
            Assert.AreEqual(1, oneWide.PeakHeld);
            Assert.AreEqual(8, eightWide.PeakHeld, "a segment checks eight blobs at once, and no more");
            Assert.AreEqual(Said(one), Said(eight));
            Assert.AreEqual(listed.Length, eight.Examined);
            Assert.IsTrue(eight.CompletedCircuit);
            CollectionAssert.AreEqual(damaged, eight.DamagedKeys.ToArray(), "the damaged blobs, and only they, in key order");
        }
    }

    [TestMethod]
    public async Task TheFindings_ComeInKeyOrder_ThoughTheAnswersComeBackLastFirst()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var listed = await ListedAsync(store);
            foreach (var key in listed.Where((_, index) => index % 3 == 1))
            {
                await FlipAByteAsync(store, ObjectKey.Parse(key));
            }

            var one = await SweepAsync(keys, store, store, inFlight: 1);
            var lastFirst = new BlobReadGauge(TimeSpan.FromMilliseconds(10)) { LastFirst = true };
            var eight = await SweepAsync(keys, lastFirst.Wrap(store), store);

            Assert.IsGreaterThan(1, lastFirst.PeakHeld, "premise: the blobs were checked together");
            Assert.IsNotEmpty(eight.Findings, "premise: there is something to say");
            Assert.AreEqual(Said(one), Said(eight));
        }
    }

    [TestMethod]
    public async Task ABlobThatWillNotRead_StopsTheSegmentAtIt_AndNothingReadAfterIt_IsSaid()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var listed = await ListedAsync(store);
            await FlipAByteAsync(store, ObjectKey.Parse(listed[6]));

            var oneWide = new BlobReadGauge(TimeSpan.FromMilliseconds(1)) { Refusing = listed[4] };
            var one = await SweepAsync(keys, oneWide.Wrap(store), store, inFlight: 1);
            var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(20)) { Refusing = listed[4] };
            var eight = await SweepAsync(keys, gauge.Wrap(store), store);

            Assert.IsGreaterThan(1, gauge.PeakHeld, "premise: the blobs were checked together");
            Assert.AreEqual(listed[4], eight.StalledOn);
            Assert.AreEqual(4, eight.Examined, "the blobs before it were read, and stand");
            CollectionAssert.AreEqual(listed.Take(4).ToArray(), eight.ExaminedKeys.ToArray());
            Assert.AreEqual(listed[3], eight.NextCursor, "the next attempt begins at the blob that would not read");
            Assert.IsEmpty(eight.Findings, "a damaged blob after the stall was not reached, whatever was read of it");
            Assert.AreEqual(0, gauge.Held, "no read is left running once the segment has stopped");
            Assert.AreEqual(Said(one), Said(eight));
        }
    }

    [TestMethod]
    public async Task AnArchivedBlobStillBeingChecked_WhenTheBudgetWeighsTheNext_SpendsNoneOfIt()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            // The blob passed over is the sixth, still in the window when the
            // tenth and eleventh are weighed; a segment of one at a time has
            // heard from it by then and reads nine blobs.
            var entries = await EntriesAsync(store);
            var cold = new ArchivingObjectStore(store, key => key == entries[5].Key.Value);
            var byteBudget = entries.Take(10).Sum(entry => entry.Length) - entries[5].Length;

            var one = await ReplicaSweep.RunAsync(
                Repo, keys, cold, source: null, cursor: null, budget: 1_000, byteBudget, inFlight: 1, CancellationToken.None);
            var eight = await ReplicaSweep.RunAsync(
                Repo, keys, cold, source: null, cursor: null, budget: 1_000, byteBudget, CancellationToken.None);

            Assert.AreEqual(9, one.Examined, "premise: one at a time reads the nine readable blobs the budget holds");
            Assert.AreEqual(entries[9].Key.Value, one.NextCursor);
            CollectionAssert.AreEqual(new[] { entries[5].Key.Value }, one.ArchivedKeys.ToArray());
            Assert.AreEqual(Said(one), Said(eight));
        }
    }

    [TestMethod]
    public async Task AFirstBlobArchived_LeavesTheNextToBeRead_WhateverItsSize()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var entries = await EntriesAsync(store);
            var cold = new ArchivingObjectStore(store, key => key == entries[0].Key.Value);

            var one = await ReplicaSweep.RunAsync(
                Repo, keys, cold, source: null, cursor: null, budget: 1_000, byteBudget: 1, inFlight: 1, CancellationToken.None);
            var eight = await ReplicaSweep.RunAsync(
                Repo, keys, cold, source: null, cursor: null, budget: 1_000, byteBudget: 1, CancellationToken.None);

            Assert.AreEqual(1, one.Examined, "premise: the blob after the archived one is the first read, and is read");
            Assert.AreEqual(entries[1].Key.Value, one.NextCursor);
            Assert.AreEqual(Said(one), Said(eight));
        }
    }

    /// <summary>Sweeps one segment of every blob, eight at once or <paramref name="inFlight"/>.</summary>
    private static async Task<ReplicaSweepResult> SweepAsync(
        RepositoryKeySet keys, IObjectStore replica, IObjectStore source, int? inFlight = null) =>
        inFlight is { } width
            ? await ReplicaSweep.RunAsync(
                Repo, keys, replica, source, cursor: null, budget: 1_000, ReplicaSweep.DefaultByteBudget, width,
                CancellationToken.None)
            : await ReplicaSweep.RunAsync(Repo, keys, replica, source, cursor: null, budget: 1_000, CancellationToken.None);

    /// <summary>Everything a segment says, in one line, so two segments' answers compare whole.</summary>
    private static string Said(ReplicaSweepResult result) => string.Join(
        " | ",
        $"examined {result.Examined}",
        $"next {result.NextCursor}",
        $"completed {result.CompletedCircuit}",
        $"findings {string.Join("; ", result.Findings)}",
        $"damaged {string.Join(", ", result.DamagedKeys)}",
        $"source damaged {string.Join(", ", result.SourceDamagedKeys)}",
        $"source findings {string.Join("; ", result.SourceFindings)}",
        $"read {string.Join(", ", result.ExaminedKeys)}",
        $"archived {string.Join(", ", result.ArchivedKeys)}",
        $"stalled on {result.StalledOn}",
        $"stall {result.Stall}");

    private static async Task<ObjectEntry[]> EntriesAsync(IObjectStore store)
    {
        var entries = new List<ObjectEntry>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
        {
            entries.Add(entry);
        }

        return [.. entries];
    }

    private static async Task<string[]> ListedAsync(IObjectStore store) =>
        [.. (await EntriesAsync(store)).Select(entry => entry.Key.Value)];

    /// <summary>Rewrites the blob under <paramref name="key"/> with one byte inside its first record changed, which only its digest sees.</summary>
    private static async Task FlipAByteAsync(IObjectStore store, ObjectKey key)
    {
        byte[] bytes;
        using (var read = await store.OpenReadAsync(key, range: null, CancellationToken.None))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, CancellationToken.None);
            bytes = buffer.ToArray();
        }

        bytes[BlobEnvelope.MaxLength + 16] ^= 0x5A;
        await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        await store.PutAsync(key, _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.IfNotExists, CancellationToken.None);
    }

    /// <summary>Files of random bytes, each larger than a blob, so their segments sit in many blobs.</summary>
    private static FakeFileSystemSource Files(int count)
    {
        var source = new FakeFileSystemSource();
        var random = new Random(29);
        for (var i = 0; i < count; i++)
        {
            var bytes = new byte[512 * 1024];
            random.NextBytes(bytes);
            source.AddFile($"data/f{i:D2}.bin", bytes);
        }

        return source;
    }

    private async Task<(IObjectStore Store, RepositoryKeySet Keys)> PublishAsync(FakeFileSystemSource source)
    {
        var store = CreateStore();
        var keys = CreateKeys();
        using var credential = CreateCredential();
        await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null)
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
                    ClientVersion = "replica-sweep-ahead-tests/1.0",
                },
                CancellationToken.None);
        return (store, keys);
    }
}
