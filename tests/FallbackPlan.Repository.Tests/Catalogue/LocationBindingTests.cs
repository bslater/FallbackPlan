using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Index;
using Microsoft.Data.Sqlite;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// A delta's locations are recorded through a statement the catalogue
/// prepares once and binds by position (FR-MAN-002; ADR-0211 Amendment 2).
/// Bound by name, each location cost a lookup of each of its ten parameters'
/// names, a copy of each name, a binder for each and a box for each number,
/// about as much as the insert itself, on the projection a publish waits for
/// after its walk. Each column still holds what the delta gave it, a run that
/// fails says so and leaves the statement to run again, a position the
/// statement lacks is refused, and a disposed catalogue still lets go of its
/// file.
/// </summary>
/// <remarks>
/// What is asserted of the cost is the bytes allocated for each location, the
/// median of five deltas after one that prepared the statement, and the
/// statements prepared, which a delta's locations do not add to; not a time.
/// </remarks>
[TestClass]
public sealed class LocationBindingTests : IDisposable
{
    private const int Locations = 1_000;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-location-binding", Guid.NewGuid().ToString("n"));

    public LocationBindingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void ADeltasLocations_AreRecordedWithoutAllocatingForEach()
    {
        using var catalogue = Catalogue.Open(Path.Combine(_root, "allocations.db"), Repo);
        catalogue.ApplyDelta(DeltaId(0), DeltaOf(0, Locations));

        var perLocation = new List<double>();
        for (var delta = 1; delta <= 5; delta++)
        {
            var applied = DeltaOf(delta, Locations);
            var before = GC.GetAllocatedBytesForCurrentThread();
            catalogue.ApplyDelta(DeltaId(delta), applied);
            perLocation.Add((GC.GetAllocatedBytesForCurrentThread() - before) / (double)Locations);
        }

        // What a delta allocates once, its ledger row and the numbering of its
        // blobs and writer, comes to a few bytes a location over a thousand.
        var median = perLocation.Order().ElementAt(perLocation.Count / 2);
        Assert.IsLessThan(64d, median, $"{median:F0} bytes a location ({string.Join(", ", perLocation.Select(bytes => bytes.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)))})");
    }

    [TestMethod]
    public void ADeltasLocations_PrepareNoMoreStatements()
    {
        using var catalogue = Catalogue.Open(Path.Combine(_root, "prepared.db"), Repo);
        catalogue.ApplyDelta(DeltaId(0), DeltaOf(0, 10));

        // Each delta makes the command for its ledger row, once a delta; its
        // ten locations prepare nothing more.
        var afterOne = catalogue.CommandsPrepared;
        for (var delta = 1; delta <= 20; delta++)
        {
            catalogue.ApplyDelta(DeltaId(delta), DeltaOf(delta, 10));
        }

        Assert.AreEqual(afterOne + 20, catalogue.CommandsPrepared, "a delta prepared more than its ledger row's command");
    }

    [TestMethod]
    public void EachColumnOfALocation_HoldsWhatTheDeltaGaveIt()
    {
        var path = Path.Combine(_root, "columns.db");
        using var catalogue = Catalogue.Open(path, Repo);

        // Every field apart from the others and past what 32 bits hold, so a
        // value bound to another's place, or cut short, reads back wrong.
        var delta = new IndexDelta
        {
            WriterId = Writer(7),
            Sequence = (1UL << 40) + 5,
            Generation = 0,
            IndexGeneration = (1UL << 36) + 3,
            Entries = [.. Enumerable.Range(0, 6).Select(ordinal => new IndexEntry(
                Object(ordinal),
                Blob(ordinal % 2),
                (1UL << 33) + ((ulong)ordinal * 1_000),
                uint.MaxValue - (uint)ordinal,
                (ushort)(0xFF00 + ordinal),
                (ushort)(0x0100 + ordinal),
                ordinal % 2 == 0 ? IndexEntryType.Insertion : IndexEntryType.Supersession))],
        };
        catalogue.ApplyDelta(DeltaId(1), delta);

        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        reader.Open();
        using var query = reader.CreateCommand();
        query.CommandText = """
            SELECT l.object_id, b.blob_id, l.physical_offset, l.stored_length, l.compression_profile,
                   l.encryption_profile, l.entry_type, l.generation, w.writer_id, l.sequence
            FROM object_locations l
            JOIN location_blobs b ON b.blob_ref = l.blob_ref
            JOIN location_writers w ON w.writer_ref = l.writer_ref;
            """;
        var rows = new Dictionary<ObjectId, (BlobId Blob, long Offset, long Stored, long Compression, long Encryption, long Type, long Generation, WriterId Writer, long Sequence)>();
        using (var rowsRead = query.ExecuteReader())
        {
            while (rowsRead.Read())
            {
                rows.Add(
                    ObjectId.FromBytes((byte[])rowsRead.GetValue(0)),
                    (BlobId.FromBytes((byte[])rowsRead.GetValue(1)),
                     rowsRead.GetInt64(2),
                     rowsRead.GetInt64(3),
                     rowsRead.GetInt64(4),
                     rowsRead.GetInt64(5),
                     rowsRead.GetInt64(6),
                     rowsRead.GetInt64(7),
                     WriterId.FromBytes((byte[])rowsRead.GetValue(8)),
                     rowsRead.GetInt64(9)));
            }
        }

        Assert.HasCount(delta.Entries.Count, rows);
        foreach (var entry in delta.Entries)
        {
            Assert.AreEqual(
                (entry.BlobId,
                 (long)entry.PhysicalOffset,
                 (long)entry.StoredLength,
                 (long)entry.CompressionProfileValue,
                 (long)entry.EncryptionProfileValue,
                 (long)entry.EntryType,
                 (long)delta.RankGeneration,
                 delta.WriterId,
                 (long)delta.Sequence),
                rows[entry.ObjectId],
                $"the location of {entry.ObjectId}");
        }
    }

    [TestMethod]
    public void ACatalogueThatRecordedLocations_LetsGoOfItsFileWhenDisposed()
    {
        var path = Path.Combine(_root, "released.db");
        using (var catalogue = Catalogue.Open(path, Repo))
        {
            catalogue.ApplyDelta(DeltaId(1), DeltaOf(1, 10));
        }

        // A file kept in write-ahead mode leaves it only for a connection
        // that holds it alone; one still open, or a statement left under a
        // connection closed around it, keeps another's hold on the log.
        using var alone = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());
        alone.Open();
        using var leave = alone.CreateCommand();
        leave.CommandText = "PRAGMA journal_mode = DELETE;";
        Assert.AreEqual("delete", (string)leave.ExecuteScalar()!);
    }

    [TestMethod]
    public void AStatementWhoseRunFails_SaysSo_AndRunsAgain()
    {
        // No location's insert fails short of the file failing, as a location
        // already held is kept and its blob and writer are numbered first, so
        // the statement is made to fail here by a key it repeats.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "statement.db"),
            Pooling = false,
        }.ToString());
        connection.Open();
        using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE keyed (key INTEGER PRIMARY KEY, value BLOB NOT NULL);";
            create.ExecuteNonQuery();
        }

        using (var insert = new PositionalStatement(connection, "INSERT INTO keyed (key, value) VALUES (?1, ?2);"))
        {
            insert.Bind(1, 1);
            insert.Bind(2, [0x01]);
            insert.Execute();

            insert.Bind(1, 1);
            var refused = Assert.ThrowsExactly<SqliteException>(insert.Execute);
            Assert.AreEqual(SQLitePCL.raw.SQLITE_CONSTRAINT, refused.SqliteErrorCode);

            insert.Bind(1, 2);
            insert.Bind(2, [0x02]);
            insert.Execute();
        }

        using var count = connection.CreateCommand();
        count.CommandText = "SELECT group_concat(key || ':' || hex(value), ' ') FROM keyed ORDER BY key;";
        Assert.AreEqual("1:01 2:02", (string)count.ExecuteScalar()!);
    }

    [TestMethod]
    public void BindingAPositionTheStatementLacks_IsRefused()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "positions.db"),
            Pooling = false,
        }.ToString());
        connection.Open();
        using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE pair (number INTEGER, bytes BLOB);";
            create.ExecuteNonQuery();
        }

        using var insert = new PositionalStatement(connection, "INSERT INTO pair (number, bytes) VALUES (?1, ?2);");
        Assert.AreEqual(SQLitePCL.raw.SQLITE_RANGE, Assert.ThrowsExactly<SqliteException>(() => insert.Bind(3, 7)).SqliteErrorCode);
        Assert.AreEqual(SQLitePCL.raw.SQLITE_RANGE, Assert.ThrowsExactly<SqliteException>(() => insert.Bind(0, [0x07])).SqliteErrorCode);
    }

    private static IndexDelta DeltaOf(int delta, int locations) => new()
    {
        WriterId = Writer(1),
        Sequence = (ulong)delta + 1,
        Generation = 0,
        IndexGeneration = 1,
        Entries = [.. Enumerable.Range(0, locations).Select(ordinal => new IndexEntry(
            Object((delta * locations) + ordinal),
            Blob(ordinal % 4),
            (ulong)(88 + (ordinal * 300)),
            200,
            1,
            1,
            IndexEntryType.Insertion))],
    };

    private static DeltaId DeltaId(int ordinal) =>
        Domain.Identifiers.DeltaId.FromBytes(SHA256.HashData([0xd0, (byte)ordinal]).AsSpan(0, 16));

    private static WriterId Writer(int ordinal) => WriterId.FromBytes(SHA256.HashData([0xa0, (byte)ordinal]).AsSpan(0, 16));

    private static BlobId Blob(int ordinal) => BlobId.FromBytes(SHA256.HashData([0xb0, (byte)ordinal]).AsSpan(0, BlobId.Size));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
}
