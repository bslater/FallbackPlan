using System.Globalization;
using System.Runtime.CompilerServices;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using Microsoft.Data.Sqlite;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic walk records each folder before anything beneath it, so each
/// folder the catalogue holds at any of the walk's commits is reached from a
/// recorded snapshot through folders it holds (FR-MAN-009). Forgetting a
/// snapshot lets go of every folder no recorded snapshot reaches (ADR-0151),
/// so a folder committed before the folder above it could be let go of by a
/// forget between two of the walk's commits.
/// </summary>
/// <remarks>
/// The walk records in a batch that commits every few thousand versions, so
/// a snapshot of more files than that commits part of itself while the walk
/// goes on. A second connection reads what is committed as the walk reads.
/// </remarks>
[TestClass]
public sealed class ForensicWalkOrderTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task EveryFolderCommittedWhileTheWalkGoesOn_IsReachedFromTheSnapshot()
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(SpoolDirectory, "order-store"));
        using var keys = CreateKeys();
        using var credential = CreateCredential();

        var source = new FakeFileSystemSource();
        for (var file = 0; file < 5_000; file++)
        {
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"d{file / 100:D2}/f{file:D4}.bin"), BitConverter.GetBytes(file));
        }

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "order-sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x77, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-walk-order-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(SpoolDirectory, "order-store", "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        var path = Path.Combine(SpoolDirectory, "order.db");
        using var catalogue = CatalogueDb.Open(path, Repo);
        var watching = new CommittedFoldersDuringTheWalk(store, path);
        using var rebuilder = new ForensicRebuilder(watching, Repo, credential);
        var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsGreaterThan(0, watching.MostCommitted, "nothing was committed while the walk went on");
        Assert.AreEqual(0, watching.MostUnreached, $"{watching.MostUnreached} of the folders committed while the walk went on were reached from no snapshot");
    }

    /// <summary>
    /// Passes everything through, and at each read the walk makes of a
    /// metadata blob counts, through a connection of its own, the folders
    /// committed and those no recorded snapshot reaches. The walk reads a
    /// folder's manifests together (ADR-0210), so it reads a few times a
    /// folder.
    /// </summary>
    private sealed class CommittedFoldersDuringTheWalk(IObjectStore inner, string cataloguePath) : IObjectStore
    {
        private bool _walking;
        public long MostCommitted { get; private set; }

        public long MostUnreached { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (_walking && key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                Count();
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _walking = prefix.Value switch
            {
                "snapshots/" => true,
                "blobs/data/" => false,
                _ => _walking,
            };

            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);

        private void Count()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = cataloguePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                WITH RECURSIVE reached(tree_id) AS (
                    SELECT root_tree FROM snapshots
                    UNION
                    SELECT e.object_id FROM folder_entries e JOIN reached r ON e.tree_id = r.tree_id
                    WHERE e.entry_kind = {(int)EntryKind.DirectoryPlaceholder})
                SELECT
                    (SELECT COUNT(DISTINCT tree_id) FROM folder_entries),
                    (SELECT COUNT(DISTINCT tree_id) FROM folder_entries WHERE tree_id NOT IN (SELECT tree_id FROM reached));
                """;
            using var reader = command.ExecuteReader();
            reader.Read();
            MostCommitted = Math.Max(MostCommitted, reader.GetInt64(0));
            MostUnreached = Math.Max(MostUnreached, reader.GetInt64(1));
        }
    }
}
