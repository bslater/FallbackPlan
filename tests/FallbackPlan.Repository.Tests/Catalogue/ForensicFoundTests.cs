using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What the metadata footers found is noted where noting it touches no page
/// but the last, and is put in identifier order, each object once, as the
/// walk begins; an object found in more than one blob is still read from
/// the first that named it (NFR-PERF-012, FR-MAN-009; ADR-0219).
/// </summary>
/// <remarks>
/// What is asserted is the work, not a time. A scan given a few pages of
/// cache notes twenty thousand records found reading back only what its
/// tables' growth reads; kept by identifier as each footer named them, each
/// landed on a leaf the cache had let go of. Putting them in order as the
/// walk begins reads each page about once.
/// </remarks>
[TestClass]
public sealed class ForensicFoundTests : IDisposable
{
    private const int Blobs = 100;

    private const int RecordsPerBlob = 200;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly byte[] Envelope = [.. Enumerable.Range(0, 88).Select(at => (byte)at)];

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-forensic-found-tests", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public void NotingWhatTheMetadataFootersFound_ReadsNoPageOfTheScanBackForEach_HoweverLittleItCaches()
    {
        using var catalogue = Open("noting");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        var before = scan.PagesRead();

        NoteEveryBlob(scan);

        var read = scan.PagesRead() - before;
        Assert.IsLessThan(1_000L, read, $"noting {Blobs * RecordsPerBlob} records found read {read} pages of the scan back");
    }

    [TestMethod]
    public void BeginningTheWalk_PutsWhatWasFoundInIdentifierOrder_ReadingEachPageAboutOnce()
    {
        using var catalogue = Open("ordering");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        NoteEveryBlob(scan);
        var before = scan.PagesRead();

        scan.BeginWalk(default);

        var read = scan.PagesRead() - before;
        Assert.IsLessThan(2_000L, read, $"putting {Blobs * RecordsPerBlob} records found in order read {read} pages of the scan back");
        for (var ordinal = 0; ordinal < Blobs * RecordsPerBlob; ordinal += 997)
        {
            var found = scan.FoundIn(Object(ordinal));
            Assert.IsNotNull(found, $"record {ordinal} was not found");
            Assert.AreEqual(Entry(ordinal), found.Value.Entry);
            Assert.AreEqual(Blob(ordinal / RecordsPerBlob), scan.FramingOf(found.Value.Blob)!.Value.BlobId);
        }
    }

    [TestMethod]
    public void AnObjectTwoBlobsName_IsReadFromTheFirstThatNamedIt()
    {
        using var catalogue = Open("twice");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
        var elsewhere = Entry(1) with { PhysicalOffset = 900_000, Ordinal = 77 };
        scan.NoteFound(Blob(0), 65_536, Envelope, [Entry(1)]);
        scan.NoteFound(Blob(1), 65_536, Envelope, [elsewhere, Entry(2)]);
        scan.BeginWalk(default);

        var first = scan.FoundIn(Object(1))!.Value;
        Assert.AreEqual(Entry(1), first.Entry);
        Assert.AreEqual(Blob(0), scan.FramingOf(first.Blob)!.Value.BlobId);
        Assert.AreEqual(Blob(1), scan.FramingOf(scan.FoundIn(Object(2))!.Value.Blob)!.Value.BlobId);
        Assert.IsNull(scan.FoundIn(Object(3)));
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

    /// <summary>A hundred metadata footers of two hundred records each, read in turn.</summary>
    private static void NoteEveryBlob(ForensicScan scan)
    {
        for (var blob = 0; blob < Blobs; blob++)
        {
            scan.NoteFound(Blob(blob), 4 * 1024 * 1024, Envelope, Enumerable.Range(blob * RecordsPerBlob, RecordsPerBlob).Select(Entry));
        }
    }

    private static BlobId Blob(int ordinal) => BlobId.FromBytes(SHA256.HashData(BitConverter.GetBytes(-1 - ordinal)).AsSpan(0, BlobId.Size));

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    /// <summary>A footer's table entry for <see cref="Object"/>, each field of it apart from the others.</summary>
    private static RecordTableEntry Entry(int ordinal) => new(
        Object(ordinal),
        (uint)(ordinal % RecordsPerBlob),
        (ulong)(1_000 + ((ordinal % RecordsPerBlob) * 300)),
        (uint)(200 + ordinal),
        (ulong)(5_000 + ordinal),
        3,
        7,
        ObjectType.FileVersionManifest);
}
