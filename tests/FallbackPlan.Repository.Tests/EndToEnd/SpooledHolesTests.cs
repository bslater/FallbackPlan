using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A sparse file's holes as its session archives it (ADR-0201 Amendment 6;
/// FR-ARCH-002, NFR-PERF-001): the archive takes them one at a time as they
/// are given, and keeps them as it keeps the file's references, past
/// <see cref="ArchiveSession.ReferencesHeldPerFile"/> in the session's spool, so
/// they read back in order and by index across every chunk's edge. A hole
/// that comes out of order, or outside the file, is found as it comes, and the
/// file is archived dense, as a malformed list always was; so is a file with
/// none, as long as it reads.
/// </summary>
/// <remarks>Does not establish FR-MAN-006: nothing here is reused.</remarks>
[TestClass]
public sealed class SpooledHolesTests : ArchiveTestHarness
{
    private const int Chunk = ArchiveSession.ReferencesHeldPerFile;

    /// <summary>Two chunks and three more: the last chunk short.</summary>
    private const int Stretches = (2 * Chunk) + 3;

    /// <summary>A file of one-byte stretches of data with a hole after each; stretch <c>n</c> is at <c>2n</c>.</summary>
    private static byte[] Content(int count)
    {
        var content = new byte[count * 2];
        for (var stretch = 0; stretch < count; stretch++)
        {
            content[stretch * 2] = (byte)(1 + (stretch % 251));
        }

        return content;
    }

    /// <summary>The file's holes, made as they are asked for, so that nothing of the caller holds them.</summary>
    private static IEnumerable<SparseExtent> HolesOf(int count)
    {
        for (var hole = 0; hole < count; hole++)
        {
            yield return new SparseExtent((ulong)((hole * 2) + 1), 1);
        }
    }

    private FileArchiver CreateDiscardingArchiver(RepositoryKeySet keys) => new(
        SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
        new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

    [TestMethod]
    public async Task AFilesHoles_GivenOneAtATime_ReadBackInOrderAndByIndex_AcrossEveryChunksEdge()
    {
        var content = Content(Stretches);
        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            var archived = await session.ArchiveSparseFileAsync(stream, HolesOf(Stretches), content.Length, CancellationToken.None);

            Assert.HasCount(Stretches, archived.SegmentReferences);
            Assert.HasCount(Stretches, archived.Holes);

            // In order: every hole where it is, one byte long.
            var expected = 1UL;
            foreach (var hole in archived.Holes)
            {
                Assert.AreEqual(expected, hole.Offset);
                Assert.AreEqual(1UL, hole.Length);
                expected += 2;
            }

            // By index, on each side of each chunk's edge and at the ends.
            foreach (var index in new[] { 0, Chunk - 1, Chunk, (2 * Chunk) - 1, 2 * Chunk, Stretches - 1 })
            {
                Assert.AreEqual((ulong)((index * 2) + 1), archived.Holes[index].Offset, $"hole {index}");
            }

            // The file is what its data and its holes make: the holes' zeroes
            // are in its hash.
            SequenceAssert.AreEqual(SHA256.HashData(content), archived.WholeFileHash.ToArray());
        }
    }

    [TestMethod]
    public async Task AHoleThatComesOutOfOrder_IsFoundAsItComes_AndTheFileIsArchivedDense()
    {
        var content = Content(4);

        // The third hole goes back before the second.
        SparseExtent[] holes = [new(1, 1), new(5, 1), new(3, 1)];

        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            var archived = await session.ArchiveSparseFileAsync(stream, holes.Select(hole => hole), content.Length, CancellationToken.None);

            Assert.IsEmpty(archived.Holes, "a file archived dense has no holes");
            Assert.AreEqual((long)content.Length, archived.SegmentReferences.Sum(reference => reference.LogicalLength));
            SequenceAssert.AreEqual(SHA256.HashData(content), archived.WholeFileHash.ToArray());
        }
    }

    [TestMethod]
    public async Task AFilesSpooledHoles_OnceItsSessionHasEnded_SayWhereElseToLook()
    {
        var content = Content(Chunk + 1);
        using var keys = CreateKeys();
        ArchiveResult archived;
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            archived = await session.ArchiveSparseFileAsync(stream, HolesOf(Chunk + 1), content.Length, CancellationToken.None);
        }

        var holes = Assert.ThrowsExactly<InvalidOperationException>(() => archived.Holes[0]);
        Assert.Contains("manifest", holes.Message, StringComparison.Ordinal);
        Assert.Contains("holes", holes.Message, StringComparison.Ordinal);

        // The one held in memory, the last, is still there.
        Assert.AreEqual((ulong)((Chunk * 2) + 1), archived.Holes[Chunk].Offset);
    }

    [TestMethod]
    public async Task AFileWithNoHole_IsArchivedDense_AsLongAsItReads()
    {
        // The archive is told a length past what the file reads, as for a
        // file that shrank once it was opened. Archived dense, as a file with
        // no hole is, its length is what it read.
        var content = Content(4);

        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            var archived = await session.ArchiveSparseFileAsync(stream, HolesOf(0), 2L * content.Length, CancellationToken.None);

            Assert.IsEmpty(archived.Holes);
            Assert.AreEqual((long)content.Length, archived.LogicalLength);
            Assert.AreEqual((long)content.Length, archived.SegmentReferences.Sum(reference => reference.LogicalLength));
            SequenceAssert.AreEqual(SHA256.HashData(content), archived.WholeFileHash.ToArray());
        }
    }

    [TestMethod]
    public async Task AFirstHoleOfNoLength_IsFoundBeforeAnythingIsRead_AndTheFileIsArchivedDense()
    {
        var content = Content(2);
        SparseExtent[] holes = [new(1, 0), new(3, 1)];

        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            var archived = await session.ArchiveSparseFileAsync(stream, holes.Select(hole => hole), content.Length, CancellationToken.None);

            Assert.IsEmpty(archived.Holes);
            Assert.AreEqual((long)content.Length, archived.SegmentReferences.Sum(reference => reference.LogicalLength));
            SequenceAssert.AreEqual(SHA256.HashData(content), archived.WholeFileHash.ToArray());
        }
    }

    [TestMethod]
    public async Task AHoleThatRunsPastTheFile_IsFoundAsItComes_AndTheFileIsArchivedDense()
    {
        var content = Content(3);
        SparseExtent[] holes = [new(1, 1), new(5, 4)];

        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            using var stream = new MemoryStream(content, writable: false);
            var archived = await session.ArchiveSparseFileAsync(stream, holes.Select(hole => hole), content.Length, CancellationToken.None);

            Assert.IsEmpty(archived.Holes);
            Assert.AreEqual((long)content.Length, archived.SegmentReferences.Sum(reference => reference.LogicalLength));
        }
    }
}
