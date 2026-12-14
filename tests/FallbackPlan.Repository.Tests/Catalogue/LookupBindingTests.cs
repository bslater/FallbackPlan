using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Index;
using Microsoft.Data.Sqlite;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// The lookups a restore and a publish make for each record, each under a
/// lock its callers share, are statements the catalogue prepares once and
/// binds by position (FR-MAN-002, NFR-PERF-004, NFR-PERF-010; ADR-0211
/// Amendment 3). Where a record is, which a restore asks of every record it
/// reads; whether an object may be reused, and whether a writer holds its own
/// copy, which a publish asks of every segment and manifest; and the note
/// that one was verified. Bound by name, each looked up and copied its
/// parameters' names, made a binder and a reader, and copied every value it
/// read into an array of its own.
/// </summary>
/// <remarks>
/// What is asserted is the bytes each lookup allocates, the median of five
/// runs of a thousand after one that prepared the statement, not a time. A
/// located record is still a <see cref="FallbackPlan.Repository.Catalogue.ResolvedLocation"/>
/// of its own, and what each lookup answers is held by the suites that
/// already ask it (<c>CatalogueTests</c>, <c>CataloguePreparedCommandTests</c>).
/// A step that fails says so and leaves the statement to read again, and a
/// catalogue that ran each lookup still lets go of its file when disposed.
/// </remarks>
[TestClass]
public sealed class LookupBindingTests : IDisposable
{
    private const int Asked = 1_000;

    // Made before anything is measured: an identifier hashed at each call
    // would be counted as the lookup's.
    private static readonly ObjectId[] Objects = [.. Enumerable.Range(0, 2 * Asked).Select(Object)];

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-lookup-binding", Guid.NewGuid().ToString("n"));

    public LookupBindingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public void WhereARecordIs_IsAskedAllocatingOnlyTheAnswer()
    {
        using var catalogue = Located("resolve");

        // The answer is a record of its own: its blob, offset, lengths and
        // profiles, its rank and its blob's key generation.
        var perLookup = Median(ordinal => _ = catalogue.ResolveLocation(Objects[ordinal % Asked]));
        Assert.IsLessThan(256d, perLookup, $"{perLookup:F0} bytes a lookup");
    }

    [TestMethod]
    public void WhetherAnObjectMayBeReused_IsAskedAllocatingNothingWhereNothingIs()
    {
        using var catalogue = Located("reuse");

        // A publish of new content asks this of every segment and manifest,
        // and finds nothing.
        var perLookup = Median(ordinal => _ = catalogue.FindReuseCandidate(Objects[Asked + ordinal]));
        Assert.IsLessThan(8d, perLookup, $"{perLookup:F0} bytes a lookup");
    }

    [TestMethod]
    public void WhetherAWriterHoldsItsOwnCopy_IsAskedAllocatingNothing()
    {
        using var catalogue = Located("held-by");

        var writer = Writer(2);
        var perLookup = Median(ordinal => _ = catalogue.HasLocationBy(Objects[ordinal % Asked], writer));
        Assert.IsLessThan(8d, perLookup, $"{perLookup:F0} bytes a lookup");
    }

    [TestMethod]
    public void ThatAnObjectWasVerified_IsNotedAllocatingNothing()
    {
        using var catalogue = Located("verified");

        var perNote = Median(ordinal => catalogue.RecordVerified(Objects[ordinal % Asked]));
        Assert.IsLessThan(8d, perNote, $"{perNote:F0} bytes a note");
    }

    [TestMethod]
    public void AStatementWhoseRowFails_SaysSo_AndReadsAgain()
    {
        // No lookup's step fails short of the file failing, so a step is made
        // to fail here by a number the function it calls cannot take.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root, "rows.db"),
            Pooling = false,
        }.ToString());
        connection.Open();

        using var absolute = new PositionalStatement(connection, "SELECT abs(?1);");
        absolute.Bind(1, long.MinValue);
        var refused = Assert.ThrowsExactly<SqliteException>(() => absolute.Next());
        Assert.AreEqual(SQLitePCL.raw.SQLITE_ERROR, refused.SqliteErrorCode);
        absolute.Reset();

        absolute.Bind(1, -5);
        Assert.IsTrue(absolute.Next());
        Assert.AreEqual(5L, absolute.Int64(0));
        Assert.IsFalse(absolute.IsNull(0));
        Assert.IsFalse(absolute.Next());
        absolute.Reset();
    }

    [TestMethod]
    public void ACatalogueThatAnsweredEachLookup_LetsGoOfItsFileWhenDisposed()
    {
        var path = Path.Combine(_root, "released.db");
        using (var catalogue = Located("released"))
        {
            Assert.IsNotNull(catalogue.ResolveLocation(Objects[0]));
            Assert.IsNotNull(catalogue.FindReuseCandidate(Objects[1]));
            Assert.IsTrue(catalogue.HasLocationBy(Objects[2], Writer(1)));
            catalogue.RecordVerified(Objects[3]);
        }

        // A file kept in write-ahead mode leaves it only for a connection
        // that holds it alone; a statement left under a connection closed
        // around it keeps that connection's hold on the log.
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

    /// <summary>A catalogue locating <see cref="Asked"/> objects in two blobs, written by <see cref="Writer"/> 1.</summary>
    private Catalogue Located(string name)
    {
        var catalogue = Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);
        catalogue.ApplyDelta(
            DeltaId.FromBytes(SHA256.HashData([0xd0]).AsSpan(0, 16)),
            new IndexDelta
            {
                WriterId = Writer(1),
                Sequence = 1,
                Generation = 0,
                IndexGeneration = 1,
                Entries = [.. Enumerable.Range(0, Asked).Select(ordinal =>
                    new IndexEntry(Objects[ordinal], Blob(ordinal % 2), (ulong)(88 + (ordinal * 300)), 200, 1, 1, IndexEntryType.Insertion))],
            });
        return catalogue;
    }

    /// <summary>
    /// The median of five runs' bytes for each of <see cref="Asked"/> calls
    /// of <paramref name="ask"/>, after a run that prepared what it runs.
    /// </summary>
    private static double Median(Action<int> ask)
    {
        for (var ordinal = 0; ordinal < Asked; ordinal++)
        {
            ask(ordinal);
        }

        var perCall = new List<double>();
        for (var run = 0; run < 5; run++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var ordinal = 0; ordinal < Asked; ordinal++)
            {
                ask(ordinal);
            }

            perCall.Add((GC.GetAllocatedBytesForCurrentThread() - before) / (double)Asked);
        }

        return perCall.Order().ElementAt(perCall.Count / 2);
    }

    private static WriterId Writer(int ordinal) => WriterId.FromBytes(SHA256.HashData([0xa0, (byte)ordinal]).AsSpan(0, 16));

    private static BlobId Blob(int ordinal) => BlobId.FromBytes(SHA256.HashData([0xb0, (byte)ordinal]).AsSpan(0, BlobId.Size));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
}
