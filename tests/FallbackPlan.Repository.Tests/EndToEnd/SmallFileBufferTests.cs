using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A file in flight rents its buffers at the small-file bound (ADR-0229 §7;
/// NFR-PERF-001). A file in flight is one segment or none, but it was read
/// through the policy's segment reader into buffers of the policy's largest
/// segment. Under cdc-v1 that is the maximum, 64 times the minimum at the
/// defaults, so a window of small files held what a window of large ones
/// would. Here small files are archived at once as files in flight, with
/// and without holes. The session makes no more than two buffers of the
/// bound for each, and every file reads back as its bytes. A file longer
/// than the bound when read is one that grew after it was scanned: it is
/// refused before anything of it is claimed, and archived again as any file
/// is, it writes its content.
/// </summary>
[TestClass]
public sealed class SmallFileBufferTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task SmallFilesArchivedAtOnce_HoldBuffersOfTheShortestSegment_AndReadBackAsTheirBytes()
    {
        var policy = CdcPolicy with { Concurrency = 4 };
        var bound = policy.ShortestSegmentBytes;
        Assert.IsLessThan(policy.MaximumSegmentBytes, bound, "the premise: under cdc-v1 the bound is below the largest segment");

        // Lengths from one byte to the bound itself; every fourth has a hole.
        var files = Enumerable.Range(0, 16)
            .Select(at => SmallFile(at == 15 ? bound : 1 + (at * (bound / 16)), seed: 40 + at, holed: at % 4 == 3))
            .ToList();

        var store = CreateStore();
        using var keys = CreateKeys();
        var session = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession();
        ArchiveResult[] results;
        await using (session)
        {
            results = await Task.WhenAll(files.Select(file => Task.Run(async () =>
            {
                using var source = new MemoryStream(file.Content, writable: false);
                return await session.ArchiveSparseFileAsync(
                    source, file.Holes, file.Content.Length, tally: null, inFlight: true, CancellationToken.None);
            })));
            await session.FlushAsync(CancellationToken.None);

            Assert.IsLessThanOrEqualTo(
                files.Count * 2L * bound,
                session.SegmentBufferBytes,
                "each file in flight holds its plaintext and its compressed form at the bound, and no more");
        }

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        for (var at = 0; at < files.Count; at++)
        {
            Assert.HasCount(files[at].Holes.Length, results[at].Holes, $"file {at} keeps its holes");
            var restored = new byte[files[at].Content.Length];
            foreach (var reference in results[at].SegmentReferences)
            {
                var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
                Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, $"file {at}'s segment reads back");
                read.Plaintext!.CopyTo(restored, (int)reference.LogicalOffset);
            }

            SequenceAssert.AreEqual(files[at].Content, restored);
        }
    }

    [TestMethod]
    [DataRow(false, DisplayName = "read through, its length unknown")]
    [DataRow(true, DisplayName = "its length known as it opens")]
    public async Task AFileInFlightLongerThanTheBound_IsRefusedBeforeItClaimsAnything_AndArchivedAgainWritesIt(bool seekable)
    {
        var policy = CdcPolicy with { Concurrency = 4 };
        var bound = policy.ShortestSegmentBytes;
        var grown = SmallFile(bound + 1, seed: 70, holed: false).Content;

        var store = CreateStore();
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var session = CreateArchiver(store, keys, policy, firstCounter: 1).OpenSession();
        ArchiveResult again;
        await using (session)
        {
            using (var source = seekable ? new MemoryStream(grown, writable: false) : new UnseekableStream(grown))
            {
                var refused = await Assert.ThrowsExactlyAsync<SmallFileGrewException>(() => seekable
                    ? session.ArchiveSparseFileAsync(
                        source, [], grown.Length, tally: null, inFlight: true, CancellationToken.None).AsTask()
                    : session.ArchiveFileAsync(
                        source, priorVersion: null, tally: null, inFlight: true, CancellationToken.None).AsTask());
                Assert.AreEqual(bound, refused.Bound);
            }

            // A segment the refused file had claimed would hold this archive
            // waiting on a claimant that never appends.
            using (var source = new MemoryStream(grown, writable: false))
            {
                again = await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
            }

            await session.FlushAsync(CancellationToken.None);
            Assert.AreEqual(
                again.SegmentReferences.Select(reference => reference.ObjectId).Distinct().Count(),
                session.Blobs.Sum(blob => blob.RecordCount),
                "the records are the second archive's, and nothing of the refused one");
        }

        Assert.AreEqual(grown.Length, again.LogicalLength);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var restored = new byte[grown.Length];
        foreach (var reference in again.SegmentReferences)
        {
            var read = await reader.ReadSegmentAsync(reference.ObjectId, CancellationToken.None);
            Assert.AreEqual(RecordReadOutcome.Ok, read.Outcome, "a segment it claimed in flight is written now");
            read.Plaintext!.CopyTo(restored, (int)reference.LogicalOffset);
        }

        SequenceAssert.AreEqual(grown, restored);
    }

    private static (byte[] Content, SparseExtent[] Holes) SmallFile(int length, int seed, bool holed)
    {
        var content = new byte[length];
        new Random(seed).NextBytes(content);
        if (!holed || length < 8)
        {
            return (content, []);
        }

        var offset = length / 4;
        var size = length / 4;
        Array.Clear(content, offset, size);
        return (content, [new SparseExtent((ulong)offset, (ulong)size)]);
    }

    /// <summary>A stream that reads its bytes and will not say how many there are.</summary>
    private sealed class UnseekableStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
