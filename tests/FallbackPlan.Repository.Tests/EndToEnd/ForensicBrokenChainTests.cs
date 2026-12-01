using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using Microsoft.Data.Sqlite;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic walk keeps what a folder's chain gave it before the chain broke
/// (FR-MAN-009): the folder is recorded with the entries that read, the files
/// they name are walked, and the continuation that would not read is a
/// finding. What lies past it is named only by it, so is not reached. A
/// broken chain loses the entries past the break, not the folder.
/// </summary>
[TestClass]
public sealed class ForensicBrokenChainTests : ArchiveTestHarness
{
    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x88, 16)];

    [TestMethod]
    public async Task AFolderWhoseContinuationsWillNotRead_KeepsTheEntriesItsHeadHolds()
    {
        var root = Path.Combine(SpoolDirectory, "broken-store");
        var store = new LocalFileSystemObjectStore(root);
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        // Each entry is a shard of its own, so the root folder is a head
        // holding a.bin and two continuations holding the others.
        PublicationOrchestrator.TreeShardBudget = 100;
        var source = new FakeFileSystemSource();
        source.AddFile("a.bin", [1, 2]);
        source.AddFile("b.bin", [3, 4, 5]);
        source.AddFile("c.bin", [6, 7, 8, 9]);
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "broken-sequence.txt"))),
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
                ClientVersion = "forensic-broken-chain-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        // An intact rebuild says where the continuations are; each then has a
        // byte of its record changed, so it will not authenticate.
        var intactPath = Path.Combine(SpoolDirectory, "intact.db");
        using (var intact = CatalogueDb.Open(intactPath, Repo))
        {
            using var rebuilder = new ForensicRebuilder(store, Repo, credential);
            Assert.IsTrue((await rebuilder.RebuildAsync(intact, new ForensicTarget.Everything(), CancellationToken.None)).TargetSatisfied);

            var continuations = ContinuationsOfTheRoot(intactPath);
            Assert.HasCount(2, continuations);
            foreach (var continuation in continuations)
            {
                var location = intact.ResolveLocation(continuation)!;
                var key = BlobStoreKeys.ForBlob(BlobClass.Metadata, location.StoreBlobKey!.Value);
                using var blob = File.Open(Path.Combine(root, key.Value), FileMode.Open, FileAccess.ReadWrite);
                blob.Position = (long)location.PhysicalOffset + (location.StoredLength / 2);
                var held = blob.ReadByte();
                blob.Position--;
                blob.WriteByte((byte)(held ^ 0xFF));
            }
        }

        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "broken.db"), Repo);
        using (var rebuilder = new ForensicRebuilder(store, Repo, credential))
        {
            var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            // The first continuation that will not read ends the chain, and
            // the one after it is named only inside it.
            Assert.AreEqual(1, report.Findings.Count(finding => finding.Kind == DamageKind.MissingIndexObject));
        }

        SequenceAssert.AreEqual(["a.bin"], catalogue.ListDirectory(SnapshotId, string.Empty).Select(entry => entry.Path));
        Assert.AreEqual(2ul, catalogue.LookupPath(SnapshotId, "a.bin")!.LogicalLength);
    }

    private static List<ObjectId> ContinuationsOfTheRoot(string cataloguePath)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = cataloguePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.continuation_id FROM tree_continuations c JOIN snapshots s ON c.head_id = s.root_tree;
            """;
        using var reader = command.ExecuteReader();
        List<ObjectId> continuations = [];
        while (reader.Read())
        {
            continuations.Add(ObjectId.FromBytes((byte[])reader[0]));
        }

        return continuations;
    }
}
