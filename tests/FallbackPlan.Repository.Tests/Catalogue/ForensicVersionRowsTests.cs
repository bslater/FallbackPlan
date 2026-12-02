using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a forensic walk records of each file version, its row and its
/// contents, waits in the scan's file as the walk records it, and is written
/// into the catalogue in key order once the scan has read every footer it
/// will (NFR-PERF-012, FR-MAN-009; ADR-0218).
/// </summary>
/// <remarks>
/// What is asserted is the work, not a time. A scan given a few pages of
/// cache keeps twenty thousand versions reading back only what its tables'
/// growth reads, 96 pages, and a catalogue given as few writes them reading
/// 708: written in the order the walk met them, each landed on leaves of
/// the catalogue's that its cache had let go of, 161 352 pages read. What the catalogue holds
/// once they are written is what recording each as the walk met it records,
/// row for row: a version met twice is held once, and contents a run added
/// after its manifest's follow them, each once. The versions' rows are
/// copied from the scan's file by the catalogue's own connection, a range
/// to a statement (ADR-0221): written a row at a time, each was a statement
/// of its own.
/// </remarks>
[TestClass]
public sealed class ForensicVersionRowsTests : IDisposable
{
    private const int Versions = 20_000;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-forensic-version-rows", Guid.NewGuid().ToString("n"));

    public ForensicVersionRowsTests() => Directory.CreateDirectory(_root);

    [TestMethod]
    public void KeepingWhatTheWalkRecordsOfEachVersion_ReadsNoPageOfTheScanBack_HoweverLittleItCaches()
    {
        using var catalogue = Open("keeping");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        scan.BeginWalk(default);
        var before = scan.PagesRead();

        for (var version = 0; version < Versions; version++)
        {
            Keep(scan, version);
        }

        var read = scan.PagesRead() - before;
        Assert.IsLessThan(1_000L, read, $"keeping {Versions} versions read {read} pages of the scan back");
    }

    [TestMethod]
    public void WritingWhatTheWalkKept_ReadsNoPageOfTheCatalogueBackForEachVersion_HoweverLittleItCaches()
    {
        using var catalogue = Open("writing");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        scan.BeginWalk(default);
        for (var version = 0; version < Versions; version++)
        {
            Keep(scan, version);
        }

        using var cached = catalogue.CachePages(64 * 1024);
        var before = catalogue.PagesRead();
        catalogue.WriteForensicVersions(scan, perCommit: 65_536, committed: null);
        catalogue.WriteForensicContents(scan.StagedContents(), perCommit: 65_536, committed: null);

        var read = catalogue.PagesRead() - before;
        Assert.IsLessThan(2_000L, read, $"writing {Versions} versions and their contents read {read} pages of the catalogue back");
        Assert.AreEqual((long)Versions, Rows("writing", "file_versions"));
    }

    [TestMethod]
    public void WritingTheVersionsTheWalkKept_RunsAFewStatements_NotOneAVersion()
    {
        using var catalogue = Open("statements");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
        scan.BeginWalk(default);
        for (var version = 0; version < Versions; version++)
        {
            Keep(scan, version);
        }

        long statements;
        using (var counting = catalogue.CountStatements())
        {
            catalogue.WriteForensicVersions(scan, perCommit: 65_536, committed: null);
            statements = counting.Statements;
        }

        Assert.IsLessThan(100L, statements, $"writing {Versions} versions' rows ran {statements} statements");
        Assert.AreEqual((long)Versions, Rows("statements", "file_versions"));
    }

    [TestMethod]
    public void WhatTheCatalogueHoldsOnceWritten_IsWhatRecordingEachVersionAsTheWalkMetItRecords()
    {
        using (var single = Open("single"))
        {
            for (var version = 0; version < 300; version++)
            {
                Record(single, version);
            }
        }

        using (var written = Open("written"))
        {
            using var scan = ForensicScan.Begin(written, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
            scan.BeginWalk(default);
            for (var version = 0; version < 300; version++)
            {
                Keep(scan, version);
            }

            // A few to a commit, so that a version's contents may span one.
            var committed = new List<long>();
            written.WriteForensicVersions(scan, perCommit: 7, committed: committed.Add);
            written.WriteForensicContents(scan.StagedContents(), perCommit: 7, committed: null);
            Assert.IsGreaterThan(1, committed.Count, "the premise: the versions were written over several commits");
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var table in new[] { "file_versions ORDER BY object_id", "version_contents ORDER BY version_id, block" })
        {
            CollectionAssert.AreEqual(Dump("single", table), Dump("written", table), table);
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
    /// What a walk records of <paramref name="version"/> straight into the
    /// catalogue, as each call is made: its row, its manifest's contents, and
    /// for every fifth a run's after them; every eleventh is met again, as a
    /// version that met a finding is in each folder that names it.
    /// </summary>
    private static void Record(Catalogue catalogue, int version)
    {
        var (id, length, modified, streams, digest) = Row(version);
        for (var met = 0; met < Meetings(version); met++)
        {
            catalogue.RecordFileVersion(id, length, modified, hasAlternateStreams: streams, metadataDigest: digest);
            catalogue.RecordVersionContents(id, ManifestContents(version));
            if (version % 5 == 0)
            {
                catalogue.RecordVersionContents(id, RunContents(version));
            }
        }
    }

    /// <summary>What <see cref="Record"/> records, kept in the scan as the walk meets it.</summary>
    private static void Keep(ForensicScan scan, int version)
    {
        var (id, length, modified, streams, digest) = Row(version);
        for (var met = 0; met < Meetings(version); met++)
        {
            scan.StageVersion(id, length, modified, streams, digest);
            scan.StageContents(id, ManifestContents(version));
            if (version % 5 == 0)
            {
                scan.StageContents(id, RunContents(version));
            }
        }
    }

    private static int Meetings(int version) => version % 11 == 0 ? 2 : 1;

    private static (ObjectId Id, ulong Length, ulong Modified, bool Streams, byte[] Digest) Row(int version)
    {
        var id = Object(version);
        return (id, (ulong)(version * 1_000), (ulong)version, version % 3 == 0, SHA256.HashData(id.ToArray()));
    }

    /// <summary>Up to forty, more than two blocks, repeating one another's.</summary>
    private static IEnumerable<ObjectId> ManifestContents(int version) =>
        Enumerable.Range(0, version % 41).Select(content => Object(1_000_000 + ((version + content) % 500)));

    /// <summary>Twenty, half of them the manifest's own already.</summary>
    private static IEnumerable<ObjectId> RunContents(int version) =>
        Enumerable.Range(0, 20).Select(content => Object(content % 2 == 0 ? 1_000_000 + ((version + content) % 500) : 2_000_000 + version + content));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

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

    /// <summary>Every row of a table, rendered, read through a connection of its own.</summary>
    private List<string> Dump(string name, string tableAndOrder)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root, name + ".db"),
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {tableAndOrder};";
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
