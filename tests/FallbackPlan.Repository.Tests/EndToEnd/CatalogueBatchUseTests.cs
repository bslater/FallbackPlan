using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The two routes that record a snapshot's file versions one after another,
/// a capture and a forensic rebuild, record them in a batch (NFR-PERF-012,
/// FR-MAN-002, FR-MAN-009): their commits no longer grow with the files they
/// record.
/// </summary>
/// <remarks>
/// Two hundred files, each recorded as a row and its contents, were four
/// hundred commits on either route. What else each route commits, its
/// blobs, its folders and its snapshot, does not grow with the files, and is
/// what the bound below leaves room for.
/// </remarks>
[TestClass]
public sealed class CatalogueBatchUseTests : ArchiveTestHarness
{
    private const int Files = 200;

    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5E, 16)];

    [TestMethod]
    public async Task ACapture_RecordsItsFilesVersions_InABatch()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "live.db"), Repo);
        using var counting = catalogue.CountCommits();

        await PublishAsync(store, keys, credential, catalogue);

        Assert.AreEqual(Files, catalogue.ContentOf(SnapshotId).Files);
        Assert.IsLessThan(Files / 2, counting.Commits, "commits grow with the files a capture records");
    }

    [TestMethod]
    public async Task AForensicRebuild_RecordsTheFilesVersionsItWalks_InABatch()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        await PublishAsync(store, keys, credential, catalogue: null);
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "forensic.db"), Repo);
        using var counting = catalogue.CountCommits();

        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(Files, catalogue.ContentOf(SnapshotId).Files);
        Assert.IsLessThan(Files / 2, counting.Commits, "commits grow with the files a rebuild walks");
    }

    /// <summary>Two hundred small files in four folders, one snapshot.</summary>
    private async Task PublishAsync(
        Storage.Local.LocalFileSystemObjectStore store, RepositoryKeySet keys, FallbackPlan.Repository.Crypto.RepositoryWriteCredential credential, CatalogueDb? catalogue)
    {
        var source = new FakeFileSystemSource();
        for (var file = 0; file < Files; file++)
        {
            source.AddFile($"folder-{file % 4}/file-{file:D3}.bin", [(byte)file, (byte)(file >> 8), 1, 2, 3]);
        }

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane,
            catalogue: catalogue);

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
                ClientVersion = "catalogue-batch-tests/1.0",
            },
            CancellationToken.None);
    }
}
