using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild into a catalogue that already holds locations takes as
/// located only what its own scan read, and needs only what its own walk
/// named (FR-MAN-009). The catalogue a rebuild is run into is the one the
/// index or an earlier scan left, and a location it holds may name a blob
/// the store has since lost, which is the damage a forensic rebuild is run
/// to find. What the metadata footers hold is struck from what is needed
/// before a data footer is read, so a target they hold is satisfied without
/// one.
/// </summary>
[TestClass]
public sealed class ForensicHeldCatalogueTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x55, 16)];

    [TestMethod]
    public async Task ADataBlobLostSinceTheCatalogueLocatedIt_IsStillReportedMissing()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("everything");
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "everything.db"), Repo);
        await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything(), satisfied: true);

        DeleteDataBlobs("everything");
        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything(), satisfied: false);

        Assert.Contains(finding => finding.Kind == DamageKind.MissingBlob, report.Findings);
    }

    [TestMethod]
    public async Task ATargetedRebuild_DoesNotStopOnWhatTheCatalogueAlreadyLocated()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("targeted");
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "targeted.db"), Repo);
        await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything(), satisfied: true);

        DeleteDataBlobs("targeted");
        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Snapshot(SnapshotId), satisfied: false);

        Assert.IsTrue(report.TargetFound);
        Assert.Contains(finding => finding.Kind == DamageKind.MissingBlob, report.Findings);
    }

    [TestMethod]
    public async Task ARebuildAfterOneThatNeededWhatItNeverFound_DoesNotNeedItToo()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("inherited");
        using var _credential = credential;
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "inherited.db"), Repo);
        var nowhere = ObjectId.FromBytes([.. Enumerable.Repeat((byte)0xEE, ObjectId.Size)]);
        await RebuildAsync(store, credential, catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { nowhere }), satisfied: false);

        var report = await RebuildAsync(store, credential, catalogue, new ForensicTarget.Everything(), satisfied: true);

        Assert.DoesNotContain(finding => finding.Kind == DamageKind.MissingBlob, report.Findings);
    }

    [TestMethod]
    public async Task ATargetTheMetadataFootersHold_IsSatisfiedWithoutADataBlob()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync("metadata");
        using var _credential = credential;
        DeleteDataBlobs("metadata");
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "metadata.db"), Repo);

        var report = await RebuildAsync(
            store, credential, catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { await AMetadataRecordAsync(store) }), satisfied: true);

        Assert.AreEqual(0, report.DataBlobsScanned);
        Assert.IsEmpty(report.Findings);
    }

    /// <summary>The first record of the first metadata blob the store lists.</summary>
    private static async Task<ObjectId> AMetadataRecordAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            return reader.RecordTable[0].ObjectId;
        }

        throw new InvalidOperationException("no metadata blob was listed");
    }

    private static async Task<ForensicReport> RebuildAsync(
        LocalFileSystemObjectStore store, RepositoryWriteCredential credential, CatalogueDb catalogue, ForensicTarget target, bool satisfied)
    {
        using var rebuilder = new ForensicRebuilder(store, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, target, CancellationToken.None);
        Assert.AreEqual(satisfied, report.TargetSatisfied);
        return report;
    }

    private void DeleteDataBlobs(string name)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(SpoolDirectory, name + "-store", "blobs", "data"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }
    }

    /// <summary>Publishes three files in two folders, then deletes every index object.</summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync(string name)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(SpoolDirectory, name + "-store"));
        using var keys = CreateKeys();
        var credential = CreateCredential();

        var source = new FakeFileSystemSource();
        source.AddFile("docs/top.bin", [5, 6, 7]);
        source.AddFile("docs/inner/deep.bin", [1, 2, 3, 4]);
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
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-held-catalogue-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(SpoolDirectory, name + "-store", "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }
}
