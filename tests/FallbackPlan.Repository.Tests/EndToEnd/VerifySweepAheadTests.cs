using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A verify sweep checks up to eight of the blobs it lists at once, at every
/// level, and answers each in listing order, so it names the same blobs
/// failed, in the same order, as a sweep checking one blob at a time
/// (FR-VER-004; NFR-REL-004). What it holds at once is bounded by stated
/// numbers (NFR-PERF-001).
/// </summary>
/// <remarks>
/// <para>
/// A sweep opens each blob it lists, which is at least three range reads,
/// and at the higher levels reads the whole blob or each of its records. It
/// opened one blob, judged it, and opened the next, so a sweep of an object
/// store waited out every round trip of every blob in turn.
/// </para>
/// <para>
/// A read the store refuses, rather than a blob that fails, fails the sweep
/// as before, in that blob's turn.
/// </para>
/// </remarks>
[TestClass]
public sealed class VerifySweepAheadTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xD4, 16).ToArray();

    [TestMethod]
    [DataRow(VerifyLevel.LocatorAndFooter)]
    [DataRow(VerifyLevel.FooterAndDigest)]
    [DataRow(VerifyLevel.EveryRecord)]
    public async Task ASweep_VerifiesEightBlobsAtOnce_AndNoMore_AndSaysWhatASweepOfOneAtATimeSays(VerifyLevel level)
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var oneWide = new BlobReadGauge(TimeSpan.FromMilliseconds(5));
            List<(string, BlobVerifyResult)> one;
            using (var engine = new VerifyEngine(Repo, keys, oneWide.Wrap(store)))
            {
                one = await SweepAsync(engine, oneWide.Wrap(store), level, inFlight: 1);
            }

            var eightWide = new BlobReadGauge(TimeSpan.FromMilliseconds(20));
            List<(string, BlobVerifyResult)> eight;
            using (var engine = new VerifyEngine(Repo, keys, eightWide.Wrap(store)))
            {
                eight = await SweepAsync(engine, eightWide.Wrap(store), level);
            }

            Assert.IsGreaterThanOrEqualTo(16, eight.Count, "premise: the sweep lists more blobs than a window holds");
            Assert.AreEqual(1, oneWide.PeakHeld);
            Assert.AreEqual(8, eightWide.PeakHeld, "a sweep verifies eight blobs at once, and no more");
            CollectionAssert.AreEqual(one.Select(pair => pair.Item1).ToArray(), await ListedAsync(store));
            CollectionAssert.AreEqual(one, eight);
            Assert.IsTrue(eight.All(pair => pair.Item2.Ok), "every blob is sound");
            if (level == VerifyLevel.EveryRecord)
            {
                Assert.IsTrue(
                    eight.All(pair => pair.Item2.RecordsVerified + pair.Item2.RecordsSealed > 0),
                    "premise: every blob's records were looked at");
            }
        }
    }

    [TestMethod]
    [DataRow(VerifyLevel.LocatorAndFooter)]
    [DataRow(VerifyLevel.FooterAndDigest)]
    public async Task TheBlobsThatFail_AreNamedInListingOrder_ThoughTheirAnswersComeBackLastFirst(VerifyLevel level)
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var listed = await ListedAsync(store);
            var damaged = listed.Where((_, index) => index % 3 == 1).ToHashSet(StringComparer.Ordinal);
            foreach (var key in damaged)
            {
                await FlipAByteAsync(store, ObjectKey.Parse(key), inFooter: level == VerifyLevel.LocatorAndFooter);
            }

            List<(string, BlobVerifyResult)> one;
            using (var engine = new VerifyEngine(Repo, keys, store))
            {
                one = await SweepAsync(engine, store, level, inFlight: 1);
            }

            var lastFirst = new BlobReadGauge(TimeSpan.FromMilliseconds(10)) { LastFirst = true };
            List<(string, BlobVerifyResult)> eight;
            using (var engine = new VerifyEngine(Repo, keys, lastFirst.Wrap(store)))
            {
                eight = await SweepAsync(engine, lastFirst.Wrap(store), level);
            }

            Assert.IsGreaterThan(1, lastFirst.PeakHeld, "premise: the blobs were verified together");
            CollectionAssert.AreEqual(
                listed.Where(damaged.Contains).ToArray(),
                eight.Where(pair => !pair.Item2.Ok).Select(pair => pair.Item1).ToArray(),
                "the damaged blobs, and only they, fail, in listing order");
            CollectionAssert.AreEqual(one, eight);
        }
    }

    [TestMethod]
    public async Task AReadTheStoreRefuses_FailsTheSweepInItsBlobsTurn_AndLeavesNoReadRunning()
    {
        var (store, keys) = await PublishAsync(Files(10));
        using (keys)
        {
            var listed = await ListedAsync(store);
            var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(20)) { Refusing = listed[4] };
            var gauged = gauge.Wrap(store);
            var answered = new List<string>();
            using (var engine = new VerifyEngine(Repo, keys, gauged))
            {
                await Assert.ThrowsExactlyAsync<IOException>(async () =>
                {
                    await foreach (var (blob, _) in engine.VerifyBlobsAsync(
                        gauged.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None),
                        VerifyLevel.EveryRecord, CancellationToken.None))
                    {
                        answered.Add(blob.Key.Value);
                    }
                });
            }

            Assert.IsGreaterThan(1, gauge.PeakHeld, "premise: the blobs were verified together");
            CollectionAssert.AreEqual(listed.Take(4).ToArray(), answered.ToArray(), "every blob before the refused one is answered");
            Assert.AreEqual(0, gauge.Held, "no read is left running once the sweep has failed");
        }
    }

    /// <summary>Sweeps the blobs <paramref name="store"/> lists, eight at once or <paramref name="inFlight"/>.</summary>
    private static async Task<List<(string, BlobVerifyResult)>> SweepAsync(
        VerifyEngine engine, IObjectStore store, VerifyLevel level, int? inFlight = null)
    {
        var blobs = store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None);
        var answers = new List<(string, BlobVerifyResult)>();
        await foreach (var (blob, result) in inFlight is { } width
            ? engine.VerifyBlobsAsync(blobs, level, width, CancellationToken.None)
            : engine.VerifyBlobsAsync(blobs, level, CancellationToken.None))
        {
            answers.Add((blob.Key.Value, result));
        }

        return answers;
    }

    private static async Task<string[]> ListedAsync(IObjectStore store)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return [.. keys];
    }

    /// <summary>
    /// Rewrites the blob under <paramref name="key"/> with one byte changed:
    /// the footer's last, which the footer's authentication sees, or one just
    /// past the envelope, inside the first record, which only the digest sees.
    /// </summary>
    private static async Task FlipAByteAsync(IObjectStore store, ObjectKey key, bool inFooter)
    {
        byte[] bytes;
        using (var read = await store.OpenReadAsync(key, range: null, CancellationToken.None))
        {
            Assert.AreEqual(OpenReadOutcome.Found, read.Outcome);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, CancellationToken.None);
            bytes = buffer.ToArray();
        }

        bytes[inFooter ? bytes.Length - FooterLocator.Length - 1 : BlobEnvelope.MaxLength + 16] ^= 0x5A;
        await store.DeleteAsync(key, DeleteConditions.None, CancellationToken.None);
        await store.PutAsync(key, _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)), PutConditions.IfNotExists, CancellationToken.None);
    }

    /// <summary>Files of random bytes, each larger than a blob, so their segments sit in many blobs.</summary>
    private static FakeFileSystemSource Files(int count)
    {
        var source = new FakeFileSystemSource();
        var random = new Random(17);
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
                    ClientVersion = "verify-sweep-ahead-tests/1.0",
                },
                CancellationToken.None);
        return (store, keys);
    }
}
