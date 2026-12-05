using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A claim its file never appends is released (ADR-0229 §5; NFR-PERF-010).
/// A session claims a segment's object before it compresses it, so that a
/// second copy in flight is reused rather than written twice. A staged file
/// that fails partway has claimed every segment its reader got to, and the
/// barrier appends none after the failure. The walk survives a file's I/O
/// failure and goes on through the same session, so a later file with one of
/// those segments found it claimed, took it as written, and named a record
/// that never was. Here a file fails at its second segment, the way a store
/// read refused while another writer's copy is confirmed fails it, and the
/// later files that hold its first and last segments each read back as their
/// bytes.
/// </summary>
[TestClass]
public sealed class UnwrittenClaimTests : ArchiveTestHarness
{
    // SmallBlobPolicy's fixed-v1 segment.
    private const int Segment = 64 * 1024;

    [TestMethod]
    public async Task SegmentsAFailedFileClaimedButNeverAppended_AreWrittenByTheNextFileThatHasThem()
    {
        var policy = SmallBlobPolicy with { Concurrency = 4 };
        var failed = RandomBytes(4 * Segment, seed: 31);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var refused = IdOf(deriver, failed, 1);

        ArchiveResult last;
        ArchiveResult first;
        var session = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession(
            (objectId, _) => objectId == refused
                ? ValueTask.FromException<bool>(new IOException("the store would not confirm another writer's copy"))
                : ValueTask.FromResult(false));
        await using (session)
        {
            using (var source = new MemoryStream(failed, writable: false))
            {
                await Assert.ThrowsExactlyAsync<IOException>(() =>
                    session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None).AsTask());
            }

            // Its last segment was claimed and never appended; its first was
            // appended before the failure.
            last = await ArchiveSliceAsync(session, failed, 3);
            first = await ArchiveSliceAsync(session, failed, 0);
            await session.FlushAsync(CancellationToken.None);

            Assert.AreEqual(
                2,
                session.Blobs.Sum(blob => blob.RecordCount),
                "the failed file's first segment once, and its last by the file that has it");
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        foreach (var (result, index) in new[] { (last, 3), (first, 0) })
        {
            var reference = Assert.ContainsSingle(result.SegmentReferences);
            Assert.AreEqual(IdOf(deriver, failed, index), reference.ObjectId);
            var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, $"segment {index} reads back");
            SequenceAssert.AreEqual(failed.AsSpan(index * Segment, Segment).ToArray(), read.Plaintext);
        }
    }

    private static async Task<ArchiveResult> ArchiveSliceAsync(ArchiveSession session, byte[] content, int index)
    {
        using var source = new MemoryStream(content, index * Segment, Segment, writable: false);
        return await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
    }

    private static ObjectId IdOf(ObjectIdDeriver deriver, byte[] content, int index) =>
        deriver.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(content.AsSpan(index * Segment, Segment)));

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
