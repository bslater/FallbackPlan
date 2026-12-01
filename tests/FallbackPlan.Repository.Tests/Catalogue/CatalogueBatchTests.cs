using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// A catalogue records many file versions in one transaction
/// (NFR-PERF-012; FR-MAN-002): inside a batch, each version's row, its
/// contents and any finding join the batch's transaction, which commits
/// every few thousand versions rather than twice for each. A batch says
/// each time it commits, once what it committed can be read, which is when
/// a forensic walk may say it has walked what that commit covers
/// (ADR-0209 Amendment 1).
/// </summary>
/// <remarks>
/// <para>
/// A rebuild or a capture records each file version as two writes: its row
/// and its contents. Each was its own transaction, so a rebuild of scale M's
/// ten million versions committed twenty million times, and the commits cost
/// as much as the reads they recorded. A batch is a transaction the writes
/// join; it streams what it is given, as the single calls did, rather than
/// holding versions until the end.
/// </para>
/// <para>
/// What a batch records must be what the calls one at a time record, row for
/// row. Commits are counted through SQLite's commit hook, so what is asserted
/// is the number of transactions, not a time.
/// </para>
/// </remarks>
[TestClass]
public sealed class CatalogueBatchTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-batch", Guid.NewGuid().ToString("n"));

    public CatalogueBatchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void ABatch_SaysEachTimeItCommits_OnceWhatItCommittedIsThereToRead()
    {
        var seen = new List<long>();
        using (var catalogue = Open("told"))
        using (catalogue.Batch(committed: () => seen.Add(CountRows("told", "file_versions"))))
        {
            for (var version = 0; version <= Catalogue.VersionsPerBatchCommit; version++)
            {
                Record(catalogue, version, finding: false);
            }

            Assert.HasCount(1, seen, "a batch that filled did not say so");
        }

        SequenceAssert.AreEqual([Catalogue.VersionsPerBatchCommit, Catalogue.VersionsPerBatchCommit + 1], seen);
    }

    [TestMethod]
    public void ABatch_RecordsWhatTheCallsOneAtATimeRecord()
    {
        using (var single = Open("single"))
        {
            for (var version = 0; version < 300; version++)
            {
                Record(single, version);
            }
        }

        using (var batched = Open("batched"))
        using (batched.Batch())
        {
            for (var version = 0; version < 300; version++)
            {
                Record(batched, version);
            }
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var table in new[] { "file_versions ORDER BY object_id", "version_contents ORDER BY version_id, block", "damage_findings ORDER BY id" })
        {
            CollectionAssert.AreEqual(Dump("single", table), Dump("batched", table), table);
        }
    }

    [TestMethod]
    public void AThousandVersionsInABatch_CommitOnce_WhereOneAtATimeTheyCommitTwiceEach()
    {
        using var single = Open("single-count");
        using (var counting = single.CountCommits())
        {
            for (var version = 0; version < 1_000; version++)
            {
                Record(single, version, finding: false);
            }

            Assert.AreEqual(2_000L, counting.Commits, "a row and its contents, each its own transaction");
        }

        using var batched = Open("batched-count");
        using (var counting = batched.CountCommits())
        {
            using (batched.Batch())
            {
                for (var version = 0; version < 1_000; version++)
                {
                    Record(batched, version, finding: false);
                }
            }

            Assert.AreEqual(1L, counting.Commits);
        }
    }

    [TestMethod]
    public void ABatch_CommitsEveryFewThousandVersions_SoItsLogStaysBounded()
    {
        using var catalogue = Open("chunked");
        using var counting = catalogue.CountCommits();
        using (catalogue.Batch())
        {
            for (var version = 0; version < 10_000; version++)
            {
                Record(catalogue, version, finding: false);
            }
        }

        // At 4 096 and 8 192, and the rest as the batch ends.
        Assert.AreEqual(3L, counting.Commits);
    }

    [TestMethod]
    public void ABatch_OpenedWhileOneIsOpen_IsRefused()
    {
        using var catalogue = Open("twice");
        using var first = catalogue.Batch();

        Assert.ThrowsExactly<InvalidOperationException>(() => catalogue.Batch());
    }

    private Catalogue Open(string name) => Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);

    /// <summary>
    /// A version's row, its contents, and for every seventh version a finding:
    /// what a rebuild's walk records for each file it reads. Contents run to
    /// forty, more than two blocks, and repeat one another's.
    /// </summary>
    private static void Record(Catalogue catalogue, int version, bool finding = true)
    {
        var id = Object(version);
        catalogue.RecordFileVersion(id, (ulong)(version * 1_000), modifiedAt: (ulong)version, metadataDigest: SHA256.HashData(id.ToArray()));
        catalogue.RecordVersionContents(id, Enumerable.Range(0, version % 41).Select(content => Object(1_000_000 + (version + content) % 500)));
        if (finding && version % 7 == 0)
        {
            catalogue.RecordFinding(new DamageFinding(DamageKind.MissingIndexObject, $"version {version}"), id);
        }
    }

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    /// <summary>Every row of a table, rendered, read through a connection of its own.</summary>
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
