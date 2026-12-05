using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A file that reuses a segment another file in flight has claimed but not
/// yet appended waits for that claimant (ADR-0229 §5; NFR-PERF-010). A
/// session claims a segment's object before it compresses it, so the second
/// file with the same content reuses the first's record rather than writing
/// it again. With files archived several at a time, the second can finish
/// while the first is still on its way to the append. Then the second's
/// reference names a record that is written only if the first gets there.
/// Here the first file is held before it appends its last segment, and a
/// second file holding that segment alone is archived meanwhile. When the
/// first appends, the second finishes after it and reads back as its bytes.
/// When the first fails instead, the second is told its claimant failed and
/// does not return a reference to a record nobody wrote; archived again, it
/// writes the segment itself.
/// </summary>
[TestClass]
public sealed class ClaimantWaitTests : ArchiveTestHarness
{
    // SmallBlobPolicy's fixed-v1 segment.
    private const int Segment = 64 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [TestMethod]
    public async Task AFileReusingASegmentAnotherFileClaimed_FinishesAfterThatFileAppendsIt_AndReadsBack()
    {
        var content = RandomBytes(4 * Segment, seed: 41);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var held = IdOf(deriver, content, 1);
        var last = IdOf(deriver, content, 3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ArchiveResult second;
        var session = CreateArchiver(store, keys, SmallBlobPolicy with { Concurrency = 4 }, firstCounter: 1).OpenSession(
            async (objectId, _) =>
            {
                if (objectId == held)
                {
                    await release.Task;
                }

                return false;
            });
        await using (session)
        {
            var first = ArchiveAsync(session, content, 0, 4);
            Assert.IsTrue(SpinWait.SpinUntil(() => session.ClaimantPending(last), Timeout), "the premise: the first file claimed its last segment");

            var reusing = ArchiveAsync(session, content, 3, 1);
            Assert.AreNotSame(reusing, await Task.WhenAny(reusing, Task.Delay(300)), "the second file waits for the first's append");

            release.SetResult();
            await first.WaitAsync(Timeout);
            second = await reusing.WaitAsync(Timeout);
            await session.FlushAsync(CancellationToken.None);

            Assert.AreEqual(4, session.Blobs.Sum(blob => blob.RecordCount), "the first file's four segments, and nothing written twice");
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var reference = Assert.ContainsSingle(second.SegmentReferences);
        Assert.AreEqual(last, reference.ObjectId);
        var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
        SequenceAssert.AreEqual(content.AsSpan(3 * Segment, Segment).ToArray(), read.Plaintext);
    }

    [TestMethod]
    public async Task AFileReusingASegmentWhoseClaimantFails_IsToldItsClaimantFailed_AndArchivedAgainWritesIt()
    {
        var content = RandomBytes(4 * Segment, seed: 43);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var held = IdOf(deriver, content, 1);
        var last = IdOf(deriver, content, 3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ArchiveResult again;
        var session = CreateArchiver(store, keys, SmallBlobPolicy with { Concurrency = 4 }, firstCounter: 1).OpenSession(
            async (objectId, _) =>
            {
                if (objectId == held)
                {
                    await release.Task;
                    throw new IOException("the store would not confirm another writer's copy");
                }

                return false;
            });
        await using (session)
        {
            var failing = ArchiveAsync(session, content, 0, 4);
            Assert.IsTrue(SpinWait.SpinUntil(() => session.ClaimantPending(last), Timeout), "the premise: the failing file claimed its last segment");

            var reusing = ArchiveAsync(session, content, 3, 1);
            Assert.AreNotSame(reusing, await Task.WhenAny(reusing, Task.Delay(300)), "the second file waits for the first's append");

            release.SetResult();
            await Assert.ThrowsExactlyAsync<IOException>(() => failing.WaitAsync(Timeout));
            var told = await Assert.ThrowsExactlyAsync<ClaimantFailedException>(() => reusing.WaitAsync(Timeout));
            Assert.AreEqual(last, told.ObjectId);

            again = await ArchiveAsync(session, content, 3, 1).WaitAsync(Timeout);
            await session.FlushAsync(CancellationToken.None);

            Assert.AreEqual(
                2,
                session.Blobs.Sum(blob => blob.RecordCount),
                "the failed file's first segment, and its last by the file archived again");
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var reference = Assert.ContainsSingle(again.SegmentReferences);
        var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
        Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
        SequenceAssert.AreEqual(content.AsSpan(3 * Segment, Segment).ToArray(), read.Plaintext);
    }

    /// <summary>Archives <paramref name="count"/> segments of <paramref name="content"/> from <paramref name="first"/> on, as one file, on a task of its own.</summary>
    private static Task<ArchiveResult> ArchiveAsync(ArchiveSession session, byte[] content, int first, int count) =>
        Task.Run(async () =>
        {
            using var source = new MemoryStream(content, first * Segment, count * Segment, writable: false);
            return await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
        });

    private static ObjectId IdOf(ObjectIdDeriver deriver, byte[] content, int index) =>
        deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(content.AsSpan(index * Segment, Segment)));

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
