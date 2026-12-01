using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a catalogue and a forensic scan run for each file version is
/// prepared once and run again (NFR-PERF-012; ADR-0211). Each made a
/// command for each statement it ran, and SQLite prepares a command's
/// statement when it first runs it, so recording a version prepared four
/// statements and a walk's lookups for it two more.
/// </summary>
/// <remarks>
/// Every command each makes is counted, so what is asserted is how many
/// statements were prepared, not a time: recording more versions prepares
/// no more.
/// </remarks>
[TestClass]
public sealed class CataloguePreparedCommandTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-prepared", Guid.NewGuid().ToString("n"));

    public CataloguePreparedCommandTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RecordingMoreVersions_PreparesNoMoreCommands(bool batched)
    {
        using var catalogue = Open(batched ? "batched" : "alone");
        using var batch = batched ? catalogue.Batch() : null;

        Record(catalogue, 0);
        var afterOne = catalogue.CommandsPrepared;
        for (var version = 1; version < 200; version++)
        {
            Record(catalogue, version);
        }

        Assert.AreEqual(afterOne, catalogue.CommandsPrepared, "recording a version prepared what recording one had");
    }

    [TestMethod]
    public void AScanLookingUpWhatItFoundAndNotingWhatItNeeds_PreparesNoMoreCommands()
    {
        using var catalogue = Open("scan");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
        var blob = BlobId.FromBytes(SHA256.HashData([0xb1]).AsSpan(0, BlobId.Size));
        scan.NoteFound(blob, Enumerable.Range(0, 200).Select(Object));
        scan.BeginWalk(default);

        Assert.AreEqual(blob, scan.FoundIn(Object(0)));
        scan.NoteNeeded([Object(1_000)]);
        var afterOne = scan.CommandsPrepared;
        for (var version = 1; version < 200; version++)
        {
            Assert.AreEqual(blob, scan.FoundIn(Object(version)));
            scan.NoteNeeded([Object(1_000 + version)]);
        }

        Assert.AreEqual(afterOne, scan.CommandsPrepared, "looking up a version prepared what looking up one had");
    }

    private Catalogue Open(string name) => Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);

    /// <summary>A version's row and its contents, as a walk or a capture records them.</summary>
    private static void Record(Catalogue catalogue, int version)
    {
        var id = Object(version);
        catalogue.RecordFileVersion(id, (ulong)(version * 1_000), modifiedAt: (ulong)version, metadataDigest: SHA256.HashData(id.ToArray()));
        catalogue.RecordVersionContents(id, Enumerable.Range(0, 1 + (version % 3)).Select(content => Object(1_000_000 + version + content)));
    }

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));
}
