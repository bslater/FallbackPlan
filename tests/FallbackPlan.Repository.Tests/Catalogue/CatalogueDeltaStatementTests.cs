using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// A delta's locations name their blob and their writer once (FR-MAN-002,
/// NFR-PERF-012; ADR-0212). Each location the catalogue recorded ran three
/// statements: one recording its blob, one its writer, and the location,
/// which looked both up again. A delta's locations share one writer, and a
/// footer's one blob, so a rebuild applying a footer of thousands of records
/// recorded its blob and writer thousands of times.
/// </summary>
/// <remarks>
/// Statements are counted through SQLite's trace, which is called as each
/// begins to run, so what is asserted is the statements run, not a time.
/// Each location still names the blob and the writer it was given, whichever
/// delta first named them, and a delta with no locations numbers neither.
/// </remarks>
[TestClass]
public sealed class CatalogueDeltaStatementTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-delta", Guid.NewGuid().ToString("n"));

    public CatalogueDeltaStatementTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void ADeltaOfManyLocationsInOneBlob_RunsAStatementALocation()
    {
        using var catalogue = Open("one-blob");

        long statements;
        using (var counting = catalogue.CountStatements())
        {
            catalogue.ApplyDelta(Delta(1), new IndexDelta
            {
                WriterId = Writer(1),
                Sequence = 1,
                Generation = 0,
                IndexGeneration = 1,
                Entries = [.. Enumerable.Range(0, 200).Select(ordinal => Entry(ordinal, Blob(1)))],
            });
            statements = counting.Statements;
        }

        // The ledger's row, the blob and the writer once, and a location for
        // each entry. Three a location was more than 600.
        Assert.IsLessThan(200 + 10, statements, $"{statements} statements for 200 locations");
        Assert.AreEqual(Blob(1), catalogue.ResolveLocation(Object(199))!.BlobId);
    }

    [TestMethod]
    public void EachLocation_NamesItsOwnBlobAndWriter_WhereDeltasShareThem()
    {
        using var catalogue = Open("shared");

        // The first delta's entries alternate between two blobs; the second,
        // by another writer, names one of those and a third.
        catalogue.ApplyDelta(Delta(1), new IndexDelta
        {
            WriterId = Writer(1),
            Sequence = 1,
            Generation = 0,
            IndexGeneration = 1,
            Entries = [.. Enumerable.Range(0, 10).Select(ordinal => Entry(ordinal, Blob(1 + (ordinal % 2))))],
        });
        catalogue.ApplyDelta(Delta(2), new IndexDelta
        {
            WriterId = Writer(2),
            Sequence = 1,
            Generation = 0,
            IndexGeneration = 1,
            Entries = [.. Enumerable.Range(10, 10).Select(ordinal => Entry(ordinal, Blob(2 + (ordinal % 2))))],
        });

        for (var ordinal = 0; ordinal < 20; ordinal++)
        {
            var located = catalogue.ResolveLocation(Object(ordinal));
            Assert.IsNotNull(located);
            Assert.AreEqual(ordinal < 10 ? Blob(1 + (ordinal % 2)) : Blob(2 + (ordinal % 2)), located.BlobId, $"object {ordinal}");
            Assert.AreEqual(ordinal < 10 ? Writer(1) : Writer(2), located.WriterId, $"object {ordinal}");
            Assert.AreEqual((ulong)(100 * ordinal), located.PhysicalOffset, $"object {ordinal}");
        }

        CollectionAssert.AreEquivalent(new[] { Blob(1), Blob(2), Blob(3) }, catalogue.LocatedBlobs().ToList());
    }

    [TestMethod]
    public void ADeltaWithNoLocations_NumbersNoWriterAndNoBlob()
    {
        using (var catalogue = Open("empty"))
        {
            catalogue.ApplyDelta(Delta(1), new IndexDelta
            {
                WriterId = Writer(1),
                Sequence = 1,
                Generation = 0,
                IndexGeneration = 1,
                Entries = [],
            });
            Assert.IsEmpty(catalogue.LocatedBlobs());
        }

        Assert.AreEqual(0L, CountRows("empty", "location_writers"));
    }

    private Catalogue Open(string name) => Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);

    /// <summary>A table's rows, read through a connection of its own.</summary>
    private long CountRows(string name, string table)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root, name + ".db"),
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return (long)command.ExecuteScalar()!;
    }

    private static IndexEntry Entry(int ordinal, BlobId blob) =>
        new(Object(ordinal), blob, (ulong)(100 * ordinal), 64, 1, 1, IndexEntryType.Insertion);

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static BlobId Blob(int ordinal) => BlobId.FromBytes(SHA256.HashData(BitConverter.GetBytes(-ordinal)).AsSpan(0, BlobId.Size));

    private static WriterId Writer(byte seed) => WriterId.FromBytes(Enumerable.Repeat(seed, 16).ToArray());

    private static DeltaId Delta(byte seed) => DeltaId.FromBytes(Enumerable.Repeat(seed, 16).ToArray());
}
