using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using Counting = FallbackPlan.TestSupport.CountingObjectStore;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild walks each folder's tree once, however many snapshots
/// name it (NFR-PERF-012, FR-MAN-009): a tree is named by its content, so a
/// tree the rebuild has already walked holds nothing a second walk would
/// find. Each snapshot is still recorded, and still lists and resolves
/// every path it holds.
/// </summary>
/// <remarks>
/// <para>
/// A rebuild walked every snapshot from its root, reading every folder's
/// tree and every file's manifest in each. At scale M's ten snapshots that
/// is ten readings of every file that did not change, and at the shapes the
/// size measurement takes, a tenth or a hundredth changing in each, that is
/// nearly all of them.
/// </para>
/// <para>
/// What it remembers is what this rebuild walked, not what the catalogue
/// holds. A catalogue may hold a folder whose files were never read, as a
/// rebuild targeted at one path leaves the folders it passed through.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicWalkOnceTests : ArchiveTestHarness
{
    private static readonly byte[][] Snapshots =
    [
        [.. Enumerable.Repeat((byte)0x61, 16)],
        [.. Enumerable.Repeat((byte)0x62, 16)],
        [.. Enumerable.Repeat((byte)0x63, 16)],
    ];

    [TestMethod]
    public async Task ThreeSnapshotsOfOneTree_CostAboutWhatOneDoes()
    {
        var (one, credential) = await PublishWithoutTheIndexAsync("one", snapshots: 1, changeInLast: false);
        using var _credential = credential;
        var (three, _) = await PublishWithoutTheIndexAsync("three", snapshots: 3, changeInLast: false, credential);

        var readsForOne = await MetadataRecordReadsAsync(one, credential, "one");
        var readsForThree = await MetadataRecordReadsAsync(three, credential, "three");

        // Each further snapshot reads its own record and its root, and
        // nothing beneath a root the rebuild has already walked.
        Assert.IsLessThan(readsForOne * 1.5, readsForThree, $"one snapshot {readsForOne} reads, three {readsForThree}");
    }

    [TestMethod]
    public async Task EachSnapshot_StillListsAndResolvesEveryPath_AndAChangedFileIsFound()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("listed", snapshots: 3, changeInLast: true);
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "listed.db"), Repo);

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        foreach (var snapshot in Snapshots)
        {
            SequenceAssert.AreEqual(["docs", "other", "root.bin"], catalogue.ListDirectory(snapshot, string.Empty).Select(entry => entry.Path));
            SequenceAssert.AreEqual(["docs/inner", "docs/top.bin"], catalogue.ListDirectory(snapshot, "docs").Select(entry => entry.Path));
            Assert.AreEqual(4ul, catalogue.LookupPath(snapshot, "docs/inner/deep.bin")!.LogicalLength);
            Assert.AreEqual(5ul, catalogue.LookupPath(snapshot, "other/far.bin")!.LogicalLength);
            Assert.AreEqual(4, catalogue.ContentOf(snapshot).FileBlobs.Count(blobs => blobs.Length > 0));
        }

        // The last snapshot's deep file changed, so its chain of folders is
        // its own, and its version is the new one.
        Assert.AreNotEqual(
            catalogue.LookupPath(Snapshots[0], "docs/inner/deep.bin")!.ObjectId,
            catalogue.LookupPath(Snapshots[2], "docs/inner/deep.bin")!.ObjectId);
        Assert.AreEqual(
            catalogue.LookupPath(Snapshots[0], "other/far.bin")!.ObjectId,
            catalogue.LookupPath(Snapshots[2], "other/far.bin")!.ObjectId);
    }

    [TestMethod]
    public async Task AFolderWhoseHeadChanged_StillListsWhatItsTailSharesWithAnEarlierOne()
    {
        // Each entry is a shard of its own, so every folder is a chain. The
        // changed deep file changes the head of each folder above it, and a
        // continuation states only its entries, so their tails are the
        // earlier snapshot's own.
        var (store, credential) = await PublishWithoutTheIndexAsync("chained", snapshots: 2, changeInLast: true, shardBudget: 100);
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "chained.db"), Repo);

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreNotEqual(
            catalogue.LookupPath(Snapshots[0], "docs")!.ObjectId,
            catalogue.LookupPath(Snapshots[1], "docs")!.ObjectId);
        foreach (var snapshot in Snapshots.Take(2))
        {
            SequenceAssert.AreEqual(["docs", "other", "root.bin"], catalogue.ListDirectory(snapshot, string.Empty).Select(entry => entry.Path));
            SequenceAssert.AreEqual(["docs/inner", "docs/top.bin"], catalogue.ListDirectory(snapshot, "docs").Select(entry => entry.Path));
            Assert.AreEqual(3ul, catalogue.LookupPath(snapshot, "docs/top.bin")!.LogicalLength);
            Assert.AreEqual(2ul, catalogue.LookupPath(snapshot, "root.bin")!.LogicalLength);
        }
    }

    [TestMethod]
    public async Task ARebuildAfterAPathTarget_StillReadsWhatThePathTargetLeftUnread()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("after-path", snapshots: 2, changeInLast: false);
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "after-path.db"), Repo);

        using (var rebuilder = new ForensicRebuilder(store, Repo, credential))
        {
            _ = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.SnapshotPath(Snapshots[0], "docs/inner/deep.bin"), CancellationToken.None);
        }

        using (var rebuilder = new ForensicRebuilder(store, Repo, credential))
        {
            var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            Assert.IsTrue(report.TargetSatisfied);
        }

        foreach (var snapshot in Snapshots.Take(2))
        {
            Assert.AreEqual(2ul, catalogue.LookupPath(snapshot, "root.bin")!.LogicalLength);
            Assert.AreEqual(3ul, catalogue.LookupPath(snapshot, "docs/top.bin")!.LogicalLength);
            Assert.AreEqual(4, catalogue.ContentOf(snapshot).FileBlobs.Count(blobs => blobs.Length > 0));
        }
    }

    [TestMethod]
    public async Task ASecondRebuildOnOneConnection_WalksAgain()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("twice", snapshots: 1, changeInLast: false);
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "twice.db"), Repo);

        // Each rebuilder starts with no blob held, so the two read alike
        // unless the second takes the first's walk for its own.
        var counting = new Counting(store);
        using (var rebuilder = new ForensicRebuilder(counting, Repo, credential))
        {
            _ = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
        }

        var first = counting.Reads;
        counting.Reset();
        using (var rebuilder = new ForensicRebuilder(counting, Repo, credential))
        {
            _ = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
        }

        // What one rebuild walked is not taken as walked by the next.
        Assert.AreEqual(first, counting.Reads);
    }

    /// <summary>
    /// Publishes four files in three folders as each of
    /// <paramref name="snapshots"/> snapshots in turn, the deep file changed in
    /// the last when <paramref name="changeInLast"/>, each folder's tree
    /// sharded to <paramref name="shardBudget"/> when one is given; then
    /// deletes every index object.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync(
        string name, int snapshots, bool changeInLast, RepositoryWriteCredential? credential = null, int? shardBudget = null)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(SpoolDirectory, name + "-store"));
        using var keys = CreateKeys();
        credential ??= CreateCredential();
        if (shardBudget is { } budget)
        {
            PublicationOrchestrator.TreeShardBudget = budget;
        }

        for (var snapshot = 0; snapshot < snapshots; snapshot++)
        {
            var source = new FakeFileSystemSource();
            source.AddFile("docs/inner/deep.bin", changeInLast && snapshot == snapshots - 1 ? [9, 9, 9, 9] : [1, 2, 3, 4]);
            source.AddFile("docs/top.bin", [5, 6, 7]);
            source.AddFile("other/far.bin", [10, 11, 12, 13, 14]);
            source.AddFile("root.bin", [8, 9]);

            var orchestrator = new PublicationOrchestrator(
                SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, name + "-sequence.txt"))),
                SpoolDirectory,
                FormatVersions.SealedDataPlane);
            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Snapshots[snapshot],
                    NowUnixMilliseconds = 1_722_600_000_000 + (ulong)snapshot,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "forensic-walk-once-tests/1.0",
                },
                CancellationToken.None);
        }

        var index = Path.Combine(SpoolDirectory, name + "-store", "index");
        foreach (var file in Directory.EnumerateFiles(index, "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }

    /// <summary>The reads a whole rebuild makes past the blobs' own footers: the records its walk reads.</summary>
    private async Task<long> MetadataRecordReadsAsync(LocalFileSystemObjectStore store, RepositoryWriteCredential credential, string name)
    {
        var counting = new Counting(store);
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + "-reads.db"), Repo);
        using var rebuilder = new ForensicRebuilder(counting, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
        Assert.IsTrue(report.TargetSatisfied);
        return counting.Reads - (3L * (report.MetadataBlobsScanned + report.DataBlobsScanned));
    }
}
