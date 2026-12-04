using System.Security.Cryptography;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A file of at most one segment is not staged (ADR-0029 Amendment 12;
/// NFR-PERF-002). The staged pipeline overlaps a file's segments: one is
/// prepared while the ordered stage appends the one before. A file of one
/// segment has nothing to overlap, and the pipeline's tasks, channel and
/// thread hops were most of what its archive cost beyond the work itself.
/// Such a file's segment is prepared and appended on the task archiving it,
/// through the same stages in the same order, so it archives as its bytes,
/// is reused from a prior version as before, and reads back the same. A file
/// of two segments or more is staged as it always was.
/// </summary>
[TestClass]
public sealed class OneSegmentFileTests : ArchiveTestHarness
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FilesOfAtMostOneSegment_AreNotStaged_AndArchiveAsTheirBytes(bool cdc)
    {
        // Under each policy, every length here is one segment or none: a
        // fixed-v1 segment is 64 KiB, and cdc-v1 cuts nothing below 8 KiB.
        var policy = cdc ? CdcPolicy : SmallBlobPolicy;
        int[] lengths = cdc ? [0, 1, 1_000, 8 * 1024] : [0, 1, 1_000, 64 * 1024];
        var contents = lengths.Select((length, at) => RandomBytes(length, seed: 100 + at)).ToList();

        var store = CreateStore();
        using var keys = CreateKeys();
        var archived = new List<ArchiveResult>();
        var session = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession();
        await using (session)
        {
            foreach (var content in contents)
            {
                using var source = new MemoryStream(content, writable: false);
                archived.Add(await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None));
            }

            Assert.AreEqual(0, session.FilesStaged, "no file of one segment or none was staged");
            await session.FlushAsync(CancellationToken.None);
            Assert.AreEqual(contents.Count(content => content.Length > 0), session.Blobs.Sum(blob => blob.RecordCount));
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        for (var at = 0; at < contents.Count; at++)
        {
            var content = contents[at];
            var result = archived[at];
            Assert.AreEqual((long)content.Length, result.LogicalLength);
            SequenceAssert.AreEqual(SHA256.HashData(content), [.. result.WholeFileHash]);
            if (content.Length == 0)
            {
                Assert.IsEmpty(result.SegmentReferences);
                continue;
            }

            var reference = Assert.ContainsSingle(result.SegmentReferences);
            Assert.AreEqual(0L, reference.LogicalOffset);
            Assert.AreEqual((long)content.Length, reference.LogicalLength);
            var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome);
            SequenceAssert.AreEqual(content, read.Plaintext);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AFileOfSeveralSegments_IsStaged_AsBefore(bool cdc)
    {
        var policy = cdc ? CdcPolicy : SmallBlobPolicy;
        var content = RandomBytes(cdc ? 1024 * 1024 : (64 * 1024) + 1, seed: 7);

        using var keys = CreateKeys();
        var session = CreateArchiver(CreateStore(), keys, policy, firstCounter: 1).OpenSession();
        await using (session)
        {
            using var source = new MemoryStream(content, writable: false);
            var result = await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);

            Assert.IsGreaterThan(1, result.SegmentReferences.Count, "the file is more than one segment");
            Assert.AreEqual(1, session.FilesStaged);
            SequenceAssert.AreEqual(SHA256.HashData(content), [.. result.WholeFileHash]);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnUnchangedFileOfOneSegment_ReusesItsSegmentFromThePriorVersion_WithoutStaging(bool cdc)
    {
        // fixed-v1 reuses by position, cdc-v1 by content (09 §6). The second
        // session is given no catalogue and claims nothing the first wrote,
        // so the prior version is the only thing that can spare a record.
        var policy = cdc ? CdcPolicy : SmallBlobPolicy;
        var content = RandomBytes(5_000, seed: 9);
        var store = CreateStore();
        using var keys = CreateKeys();

        ArchiveResult first;
        var earlier = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession();
        await using (earlier)
        {
            using var source = new MemoryStream(content, writable: false);
            first = await earlier.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
            await earlier.FlushAsync(CancellationToken.None);
        }

        var later = CreateArchiver(store, keys, policy, firstCounter: 1_000).OpenSession();
        await using (later)
        {
            using var source = new MemoryStream(content, writable: false);
            var second = await later.ArchiveFileAsync(source, first, CancellationToken.None);
            await later.FlushAsync(CancellationToken.None);

            Assert.AreEqual(0, later.Blobs.Sum(blob => blob.RecordCount), "the segment was reused, not written again");
            Assert.AreEqual(
                Assert.ContainsSingle(first.SegmentReferences).ObjectId,
                Assert.ContainsSingle(second.SegmentReferences).ObjectId);
            SequenceAssert.AreEqual(SHA256.HashData(content), [.. second.WholeFileHash]);
            Assert.AreEqual(0, later.FilesStaged);
        }
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
