using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild targeted at one path of one snapshot (FR-MAN-010,
/// NFR-PERF-015; architecture 02 §8.2): with every index object gone, the
/// scan reads the folders from the snapshot's root to the path and the
/// manifests beneath it, and needs only the content they name. A file can be
/// restored without the repository's whole graph, or the snapshot's, being
/// walked first.
/// </summary>
/// <remarks>
/// <para>
/// Each folder the walk passes through is recorded whole. A catalogue
/// records a folder's entries once, under its tree, and a later rebuild
/// leaves a folder it already holds as it is. So a folder recorded with only
/// the entry on the path would be missing its other entries for good. Its
/// other entries' file versions are not read, and a later rebuild of the
/// snapshot fills them in.
/// </para>
/// <para>
/// A target that is not in the repository is reported as not found, and so
/// not satisfied. A snapshot the repository does not hold was reported
/// satisfied, because it needed nothing.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicPathTargetTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x77, 16)];

    [TestMethod]
    public async Task AFileTarget_LocatesThatFile_AndReadsOnlyTheFoldersLeadingToIt()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: false);
        using var _credential = credential;
        using var catalogue = Open("file");

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "docs/inner/deep.bin"));

        Assert.IsTrue(report.TargetFound);
        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        AssertLocated(catalogue, "docs/inner/deep.bin", length: 4);

        // The root and docs are recorded whole: their other entries are
        // named, and their file versions are not read.
        SequenceAssert.AreEqual(["docs", "other", "root.bin"], catalogue.ListDirectory(SnapshotId, string.Empty).Select(entry => entry.Path));
        SequenceAssert.AreEqual(["docs/inner", "docs/top.bin"], catalogue.ListDirectory(SnapshotId, "docs").Select(entry => entry.Path));
        Assert.IsNull(catalogue.LookupPath(SnapshotId, "root.bin")!.LogicalLength, "a file beside the path is not read");
        Assert.IsNull(catalogue.LookupPath(SnapshotId, "docs/top.bin")!.LogicalLength, "a file beside the path is not read");

        // A folder off the path is not walked.
        Assert.IsEmpty(catalogue.ListDirectory(SnapshotId, "other"));
        Assert.AreEqual(1, FilesWithContent(catalogue), "only the target's content is located");
    }

    [TestMethod]
    public async Task AFolderTarget_LocatesEveryFileBeneathIt_AndNoneBesideIt()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: false);
        using var _credential = credential;
        using var catalogue = Open("folder");

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "docs"));

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        AssertLocated(catalogue, "docs/inner/deep.bin", length: 4);
        AssertLocated(catalogue, "docs/top.bin", length: 3);
        Assert.IsNull(catalogue.LookupPath(SnapshotId, "root.bin")!.LogicalLength);
        Assert.IsEmpty(catalogue.ListDirectory(SnapshotId, "other"));
        Assert.AreEqual(2, FilesWithContent(catalogue), "the folder's two files, and none beside it");
    }

    [TestMethod]
    public async Task AFileTarget_InFoldersWrittenAsChains_IsFoundInTheShardThatHoldsIt()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: true);
        using var _credential = credential;
        using var catalogue = Open("chained");

        // With one entry a shard, root.bin and docs/top.bin are each in a
        // continuation of their folder's head.
        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "root.bin"));

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        AssertLocated(catalogue, "root.bin", length: 2);
        SequenceAssert.AreEqual(["docs", "other", "root.bin"], catalogue.ListDirectory(SnapshotId, string.Empty).Select(entry => entry.Path));

        report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "docs/top.bin"));

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        AssertLocated(catalogue, "docs/top.bin", length: 3);
    }

    [TestMethod]
    public async Task APathTheSnapshotDoesNotHold_IsNotFound_AndNotSatisfied()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: false);
        using var _credential = credential;
        using var catalogue = Open("absent-path");

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "docs/missing.bin"));

        Assert.IsFalse(report.TargetFound);
        Assert.IsFalse(report.TargetSatisfied);
        Assert.AreEqual(0, report.DataBlobsScanned, "nothing is needed, so no data blob is read");
    }

    [TestMethod]
    public async Task ASnapshotTheRepositoryDoesNotHold_IsNotFound_AndNotSatisfied()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: false);
        using var _credential = credential;
        using var catalogue = Open("absent-snapshot");

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Snapshot(Enumerable.Repeat((byte)0x99, 16).ToArray()));

        Assert.IsFalse(report.TargetFound);
        Assert.IsFalse(report.TargetSatisfied, "a snapshot that is not there needed nothing, which is not the same as having been found");
    }

    [TestMethod]
    public async Task AWholeRebuildAfterAFileTarget_CompletesWhatTheFileTargetLeftOut()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(chained: false);
        using var _credential = credential;
        using var catalogue = Open("then-whole");

        _ = await RebuildAsync(store, credential, catalogue, new ForensicTarget.SnapshotPath(SnapshotId, "docs/inner/deep.bin"));
        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything());

        Assert.IsTrue(report.TargetSatisfied, Findings(report));
        AssertLocated(catalogue, "root.bin", length: 2);
        AssertLocated(catalogue, "docs/top.bin", length: 3);
        AssertLocated(catalogue, "other/far.bin", length: 5);
        SequenceAssert.AreEqual(["docs/inner", "docs/top.bin"], catalogue.ListDirectory(SnapshotId, "docs").Select(entry => entry.Path));
        Assert.AreEqual(4, FilesWithContent(catalogue));
    }

    /// <summary>
    /// Publishes four files in three folders, then deletes every index
    /// object, the premise a forensic rebuild runs under.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync(bool chained)
    {
        var source = new FakeFileSystemSource();
        source.AddFile("docs/inner/deep.bin", [1, 2, 3, 4]);
        source.AddFile("docs/top.bin", [5, 6, 7]);
        source.AddFile("other/far.bin", [10, 11, 12, 13, 14]);
        source.AddFile("root.bin", [8, 9]);

        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        if (chained)
        {
            PublicationOrchestrator.TreeShardBudget = 100;
        }

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        await orchestrator.PublishAsync(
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
                ClientVersion = "forensic-path-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }

    private CatalogueDb Open(string name) => CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    private static async Task<ForensicReport> RebuildAsync(
        LocalFileSystemObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue, ForensicTarget target)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        return await rebuilder.RebuildAsync(catalogue, target, CancellationToken.None);
    }

    /// <summary>The file is at its path, with its length, and its manifest has a location.</summary>
    private static void AssertLocated(CatalogueDb catalogue, string path, ulong length)
    {
        var entry = catalogue.LookupPath(SnapshotId, path);
        Assert.IsNotNull(entry, path);
        Assert.AreEqual(length, entry.LogicalLength, path);
        Assert.IsNotNull(catalogue.ResolveLocation(entry.ObjectId), $"{path}: its manifest has no location");
    }

    /// <summary>
    /// How many of the snapshot's files the catalogue can name a blob for,
    /// for their content. A file whose version was not read is listed in its
    /// folder, with no content.
    /// </summary>
    private static int FilesWithContent(CatalogueDb catalogue) =>
        catalogue.ContentOf(SnapshotId).FileBlobs.Count(blobs => blobs.Length > 0);

    private static string Findings(ForensicReport report) => string.Join("; ", report.Findings.Select(finding => finding.Detail));
}
