using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a forensic walk needs is noted where noting it touches no page but
/// the last, and is put in identifier order once the walk ends; a whole
/// rebuild strikes what its data footers located from it in one pass, not
/// a footer at a time (NFR-PERF-012, FR-MAN-009; ADR-0217).
/// </summary>
/// <remarks>
/// What is asserted is the work, not a time. A scan given a few pages of
/// cache notes twenty thousand needed objects without reading a page of its
/// file back: kept by identifier as they were noted, each landed on a leaf
/// the cache had let go of. Nor does putting them in identifier order as
/// the walk ends read a page back for each: unsorted, twenty thousand read
/// 20 205; sorted, 589. And what a rebuild still needs once its footers
/// are read is what the walk needed, less what the metadata footers found
/// and what any footer located, each counted once.
/// </remarks>
[TestClass]
public sealed class ForensicNeededTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-forensic-needed-tests", Guid.NewGuid().ToString("n"));

    [TestMethod]
    public void NotingWhatAWalkNeeds_ReadsNoPageOfTheScanBack_HoweverLittleItCaches()
    {
        using var catalogue = Open("noting");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        scan.BeginWalk(default);
        var before = scan.PagesRead();

        for (var version = 0; version < 20_000; version += 4)
        {
            scan.NoteNeeded(Enumerable.Range(version, 4).Select(Object));
        }

        var read = scan.PagesRead() - before;
        Assert.IsLessThan(100L, read, $"noting 20 000 needed objects read {read} pages of the scan back");
        Assert.AreEqual(20_000L, scan.BeginDataFooters(targetFound: true, default));
    }

    [TestMethod]
    public void EndingTheWalk_PutsWhatItNotedInIdentifierOrder_ReadingEachPageOnce()
    {
        using var catalogue = Open("ending");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 64 * 1024);
        scan.BeginWalk(default);
        for (var version = 0; version < 20_000; version += 4)
        {
            scan.NoteNeeded(Enumerable.Range(version, 4).Select(Object));
        }

        var before = scan.PagesRead();
        Assert.AreEqual(20_000L, scan.BeginDataFooters(targetFound: true, default));

        var read = scan.PagesRead() - before;
        Assert.IsLessThan(2_000L, read, $"putting 20 000 notes in order read {read} pages of the scan back");
    }

    [TestMethod]
    public void WhatTheWalkNeeds_LessWhatTheFootersFoundAndLocated_IsWhatIsStillNeeded_EachOnce()
    {
        using var catalogue = Open("struck");
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144);
        var blob = BlobId.FromBytes(SHA256.HashData([0xb1]).AsSpan(0, BlobId.Size));
        scan.NoteFound(blob, 65_536, [.. Enumerable.Range(0, 88).Select(at => (byte)at)], [Entry(1)]);
        scan.BeginWalk(default);

        // Needed twice, found by the metadata footers, located by a data
        // footer, and needed by nothing that found it.
        scan.NoteNeeded([Object(1), Object(2), Object(3), Object(4), Object(2)]);
        scan.NoteNeeded([Object(3), Object(5)]);
        Assert.AreEqual(4L, scan.BeginDataFooters(targetFound: true, default), "what the walk needed, less what the metadata footers found, each once");

        var data = BlobId.FromBytes(SHA256.HashData([0xd1]).AsSpan(0, BlobId.Size));
        scan.StageLocations(
            DeltaId.FromBytes(SHA256.HashData(data.ToArray()).AsSpan(0, 16)),
            new IndexDelta
            {
                WriterId = WriterId.FromBytes([.. Enumerable.Repeat((byte)0x77, WriterId.Size)]),
                Sequence = 9,
                Generation = 0,
                Entries = [.. new[] { 2, 4, 6 }.Select(ordinal => new IndexEntry(Object(ordinal), data, (ulong)(ordinal * 100), 90, 1, 1, IndexEntryType.Insertion))],
            });

        Assert.AreEqual(2L, scan.StrikeLocated(), "what no footer located: the third and the fifth");
        SequenceAssert.AreEqual(
            new[] { Object(3), Object(5) }.Select(id => id.ToString()).Order(StringComparer.Ordinal).ToList(),
            scan.EachNeeded().Select(id => id.ToString()).ToList());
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

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    /// <summary>A footer's table entry for <see cref="Object"/>.</summary>
    private static RecordTableEntry Entry(int ordinal) => new(
        Object(ordinal),
        (uint)ordinal,
        (ulong)(1_000 + (ordinal * 300)),
        (uint)(200 + ordinal),
        (ulong)(5_000 + ordinal),
        3,
        7,
        ObjectType.FileVersionManifest);
}
