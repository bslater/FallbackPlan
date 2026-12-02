using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a forensic scan's footers located is copied into the catalogue from
/// the scan's file by the catalogue's own connection, a range of rows to a
/// statement and a transaction, in the order of the locations table, rather
/// than read out of the scan and written back a row at a time
/// (NFR-PERF-012, FR-MAN-009; ADR-0220).
/// </summary>
/// <remarks>
/// What is asserted is the work, not a time: the statements the catalogue's
/// connection runs to write twenty thousand locations, counted through
/// SQLite's trace. Written a row at a time, each location was a statement
/// of its own. Copied in the locations table's order, they read 14 pages
/// of a catalogue given 64 KiB of cache back, where copied in the order the
/// footers were read they read 22 219. The ranges commit as the configured
/// number of rows fills each, and what is written again is held once.
/// </remarks>
[TestClass]
public sealed class ForensicLocationsCopyTests : IDisposable
{
    private const int Blobs = 100;

    private const int PerBlob = 200;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-forensic-locations-copy", Guid.NewGuid().ToString("n"));

    public ForensicLocationsCopyTests() => Directory.CreateDirectory(_root);

    [TestMethod]
    public void WritingWhatTheFootersLocated_RunsAFewStatements_NotOneALocation()
    {
        using var catalogue = Open("copy");
        using var scan = Staged(catalogue);
        using var cached = catalogue.CachePages(64 * 1024);
        var before = catalogue.PagesRead();

        long statements;
        using (var counting = catalogue.CountStatements())
        {
            catalogue.WriteForensicLocations(scan, perCommit: 65_536, committed: null);
            statements = counting.Statements;
        }

        var read = catalogue.PagesRead() - before;
        Assert.IsLessThan(100L, statements, $"writing {Blobs * PerBlob} locations ran {statements} statements");
        Assert.IsLessThan(1_000L, read, $"writing {Blobs * PerBlob} locations read {read} pages of the catalogue back");
        Assert.AreEqual((long)(Blobs * PerBlob), Rows("copy", "object_locations"));
    }

    [TestMethod]
    public void WhatTheFootersLocated_IsCopiedARangeATime_EachCommitToldWhatItCovers()
    {
        using var catalogue = Open("ranges");
        using var scan = Staged(catalogue);
        List<long> committed = [];

        catalogue.WriteForensicLocations(scan, perCommit: 7_000, committed: committed.Add);

        SequenceAssert.AreEqual([7_000L, 14_000L, 20_000L], committed);
        Assert.AreEqual((long)(Blobs * PerBlob), Rows("ranges", "object_locations"));
    }

    [TestMethod]
    public void EachLocation_IsCopiedWhereItsFooterSaid_AndOnceHoweverOftenItIsCopied()
    {
        using var catalogue = Open("again");
        using var scan = Staged(catalogue);

        catalogue.WriteForensicLocations(scan, perCommit: 6_000, committed: null);
        var first = Dump("again");
        catalogue.WriteForensicLocations(scan, perCommit: 6_000, committed: null);

        CollectionAssert.AreEqual(first, Dump("again"), "written again, the locations changed");
        Assert.HasCount(Blobs * PerBlob, first);
        for (var ordinal = 0; ordinal < Blobs * PerBlob; ordinal += 997)
        {
            var location = catalogue.ResolveLocation(Object(ordinal));
            Assert.IsNotNull(location, $"record {ordinal} is not located");
            Assert.AreEqual(Blob(ordinal / PerBlob), location.BlobId);
            Assert.AreEqual(Offset(ordinal), location.PhysicalOffset);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private Catalogue Open(string name) => Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);

    /// <summary>
    /// A scan that kept what a hundred footers of two hundred records each
    /// located, read in turn, with the ledger's rows written and their
    /// numbers noted: what the rebuild has done when it comes to write the
    /// locations (ADR-0216).
    /// </summary>
    private static ForensicScan Staged(Catalogue catalogue)
    {
        var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
        for (var blob = 0; blob < Blobs; blob++)
        {
            var id = Blob(blob);
            scan.StageLocations(
                DeltaId.FromBytes(SHA256.HashData(id.ToArray()).AsSpan(0, 16)),
                new IndexDelta
                {
                    WriterId = WriterId.FromBytes([.. Enumerable.Repeat((byte)(0x10 + (blob % 3)), WriterId.Size)]),
                    Sequence = (ulong)(blob + 1),
                    Generation = 0,
                    Entries =
                    [
                        .. Enumerable.Range(blob * PerBlob, PerBlob).Select(ordinal =>
                            new IndexEntry(Object(ordinal), id, Offset(ordinal), 90, 1, 1, IndexEntryType.Insertion)),
                    ],
                });
        }

        scan.BeginLocations(default);
        scan.NoteWritten(catalogue.WriteForensicLedger(scan.StagedDeltas()));
        return scan;
    }

    private static BlobId Blob(int ordinal) => BlobId.FromBytes(SHA256.HashData(BitConverter.GetBytes(-1 - ordinal)).AsSpan(0, BlobId.Size));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    private static ulong Offset(int ordinal) => (ulong)(1_000 + ((ordinal % PerBlob) * 100));

    private long Rows(string name, string table)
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

    /// <summary>Every location the catalogue holds, rendered, in key order, read through a connection of its own.</summary>
    private List<string> Dump(string name)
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
        command.CommandText = "SELECT * FROM object_locations ORDER BY object_id, generation, writer_ref, sequence, blob_ref;";
        var rows = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(column => reader.GetValue(column) switch
            {
                byte[] bytes => Convert.ToHexString(bytes),
                var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            })));
        }

        return rows;
    }
}
