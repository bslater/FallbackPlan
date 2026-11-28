using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The trees a tree snapshot's walk writes, and the access times they state,
/// as the walk keeps them for the catalogue (ADR-0201 Amendment 7;
/// NFR-PERF-001): past <see cref="ArchiveSession.TreesHeldPerWalk"/> in the
/// session's spool, read back in order and by index across every chunk's
/// edge, and refused once the session has ended. A snapshot of more folders
/// than a chunk records every one of its trees as what it is made of, with
/// its own record, policy and error manifest, and every access time its
/// folders state.
/// </summary>
[TestClass]
public sealed class SpooledWalkTests : ArchiveTestHarness
{
    private const int Chunk = ArchiveSession.TreesHeldPerWalk;

    /// <summary>Two chunks and three more: the last chunk short.</summary>
    private const int Trees = (2 * Chunk) + 3;

    private static ObjectId TreeId(int index)
    {
        var bytes = new byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, index);
        bytes[^1] = 0x7E;
        return ObjectId.FromBytes(bytes);
    }

    private FileArchiver CreateDiscardingArchiver(RepositoryKeySet keys) => new(
        SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
        new MonotonicBlobCounterAllocator(1), SpoolDirectory, FormatVersions.SealedDataPlane);

    [TestMethod]
    public async Task AWalksTreesAndAccessTimes_ReadBackInOrderAndByIndex_AcrossEveryChunksEdge()
    {
        using var keys = CreateKeys();
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            var trees = session.NewTreeIds();
            var times = session.NewAccessTimes();
            for (var index = 0; index < Trees; index++)
            {
                trees.Add(TreeId(index));
                times.Add((TreeId(index), 1_722_000_000_000UL + (ulong)index));
            }

            Assert.HasCount(Trees, trees);
            Assert.HasCount(Trees, times);
            Assert.IsFalse(trees.AllSpilled, "the last chunk is still held");

            var expected = 0;
            foreach (var (tree, time) in trees.Zip(times))
            {
                Assert.AreEqual(TreeId(expected), tree);
                Assert.AreEqual(TreeId(expected), time.TreeId);
                Assert.AreEqual(1_722_000_000_000UL + (ulong)expected, time.AccessedAt);
                expected++;
            }

            Assert.AreEqual(Trees, expected);
            foreach (var index in new[] { 0, Chunk - 1, Chunk, (2 * Chunk) - 1, 2 * Chunk, Trees - 1 })
            {
                Assert.AreEqual(TreeId(index), trees[index], $"tree {index}");
                Assert.AreEqual(1_722_000_000_000UL + (ulong)index, times[index].AccessedAt, $"time {index}");
            }
        }
    }

    [TestMethod]
    public async Task AWalksSpooledTrees_OnceItsSessionHasEnded_SayWhereElseToLook()
    {
        using var keys = CreateKeys();
        SpooledList<ObjectId> trees;
        SpooledList<(ObjectId TreeId, ulong AccessedAt)> times;
        var session = CreateDiscardingArchiver(keys).OpenSession();
        await using (session)
        {
            trees = session.NewTreeIds();
            times = session.NewAccessTimes();
            for (var index = 0; index <= Chunk; index++)
            {
                trees.Add(TreeId(index));
                times.Add((TreeId(index), (ulong)index));
            }
        }

        var refused = Assert.ThrowsExactly<InvalidOperationException>(() => trees[0]);
        Assert.Contains("trees", refused.Message, StringComparison.Ordinal);
        Assert.Contains("root", refused.Message, StringComparison.Ordinal);
        Assert.ThrowsExactly<InvalidOperationException>(() => times.ToList());

        // The one held in memory, the last, is still there.
        Assert.AreEqual(TreeId(Chunk), trees[Chunk]);
    }

    [TestMethod]
    public async Task ASnapshotOfMoreFoldersThanAChunk_RecordsEveryTreeAndItsErrorManifestAsWhatItIsMadeOf_AndEveryAccessTime()
    {
        // A file in each of more folders than a chunk holds, in folders of a
        // hundred, each folder stating when it was last read.
        var source = new FakeFileSystemSource();
        source.Folders[string.Empty] = new EntryMetadata { ModifiedAt = 1_722_000_000_000, AccessedAt = 1_722_000_000_000 };
        List<string> leaves = [];
        var parents = new HashSet<string>(StringComparer.Ordinal);
        for (var folder = 0; folder < Trees; folder++)
        {
            var parent = string.Create(CultureInfo.InvariantCulture, $"{folder / 100:d2}");
            if (parents.Add(parent))
            {
                source.Folders[parent] = new EntryMetadata { ModifiedAt = 1_722_000_000_000, PosixMode = 0x1ED, AccessedAt = 1_722_000_000_000 };
            }

            var path = string.Create(CultureInfo.InvariantCulture, $"{parent}/{folder:d4}");
            source.Folders[path] = new EntryMetadata
            {
                ModifiedAt = 1_722_000_000_000, PosixMode = 0x1ED, AccessedAt = 1_722_000_000_000 + (ulong)folder,
            };
            source.AddFile(path + "/file.bin", BitConverter.GetBytes(folder));
            leaves.Add(path);
        }

        // And a file that will not open, so the snapshot has an error
        // manifest, which it is made of too.
        source.AddFile("unreadable.bin", [1, 2, 3]).OpenFailure = new UnauthorizedAccessException("denied");

        var store = new LocalFileSystemObjectStore(Path.Combine(StoreRoot, "walk"));
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var cataloguePath = Path.Combine(SpoolDirectory, "walk-catalogue.db");
        var snapshotId = Enumerable.Repeat((byte)0xE7, 16).ToArray();
        ObjectId error;
        using (var catalogue = CatalogueDb.Open(cataloguePath, Repo))
        {
            var published = await new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence-walk.txt"))),
                SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
                .PublishAsync(new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = snapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "fallbackplan-tests/1.0",
                }, CancellationToken.None);
            Assert.AreEqual(Trees, published.FileCount);
            Assert.ContainsSingle(published.Failures);
            error = published.ErrorManifestObjectId!.Value;

            // Every folder's time, the root's and its parents' included.
            Assert.AreEqual(1_722_000_000_000UL, catalogue.LookupDirectory(snapshotId, string.Empty)!.AccessedAt);
            foreach (var parent in parents)
            {
                Assert.AreEqual(1_722_000_000_000UL, catalogue.LookupDirectory(snapshotId, parent)!.AccessedAt, parent);
            }

            for (var folder = 0; folder < Trees; folder++)
            {
                Assert.AreEqual(
                    1_722_000_000_000UL + (ulong)folder,
                    catalogue.LookupDirectory(snapshotId, leaves[folder])!.AccessedAt,
                    leaves[folder]);
            }
        }

        // What the snapshot is made of: its own record, its policy and its
        // error manifest, and a tree for each folder, its leaves, their
        // parents and the root, none of them so large it is a chain of more
        // than one.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = cataloguePath, Pooling = false }.ToString());
        connection.Open();
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM snapshot_structure WHERE snapshot_id = $snapshot;";
        count.Parameters.AddWithValue("$snapshot", snapshotId);
        Assert.AreEqual(3L + Trees + parents.Count + 1, (long)count.ExecuteScalar()!);

        count.CommandText = "SELECT COUNT(*) FROM snapshot_structure WHERE snapshot_id = $snapshot AND object_id = $error;";
        count.Parameters.AddWithValue("$error", error.ToArray());
        Assert.AreEqual(1L, (long)count.ExecuteScalar()!, "the error manifest is part of the snapshot");
    }
}
