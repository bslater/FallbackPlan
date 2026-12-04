using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a catalogue and a forensic scan run for each file version is
/// prepared once and run again (NFR-PERF-012; ADR-0211). Each made a
/// command for each statement it ran, and SQLite prepares a command's
/// statement when it first runs it, so recording a version prepared four
/// statements and a walk's lookups for it two more. Where a record is,
/// which a restore asks once for every record it reads, is prepared once
/// too (NFR-PERF-004; ADR-0227), and so is what the dedup gate asks of every
/// segment and manifest a publish writes (NFR-PERF-010; ADR-0211
/// Amendment 1).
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
        byte[] envelope = [.. Enumerable.Range(0, 88).Select(at => (byte)at)];
        scan.NoteFound(blob, 65_536, envelope, Enumerable.Range(0, 200).Select(Entry));
        scan.BeginWalk(default);

        // Where each was found is what its footer's table said of it, and its
        // blob is read with what the footer was read with.
        var found = scan.FoundIn(Object(0))!.Value;
        Assert.AreEqual(Entry(0), found.Entry);
        var framing = scan.FramingOf(found.Blob)!.Value;
        Assert.AreEqual(blob, framing.BlobId);
        Assert.AreEqual(65_536L, framing.Length);
        SequenceAssert.AreEqual(envelope, framing.Envelope);
        scan.NoteNeeded([Object(1_000)]);
        scan.MarkVersionWalked(found);
        Assert.IsTrue(scan.FoundIn(Object(0))!.Value.Walked);
        var afterOne = scan.CommandsPrepared;
        for (var version = 1; version < 200; version++)
        {
            Assert.AreEqual(new ForensicScan.Found(found.Blob, Entry(version), Walked: false), scan.FoundIn(Object(version)));
            scan.NoteNeeded([Object(1_000 + version)]);
            scan.MarkVersionWalked(new ForensicScan.Found(found.Blob, Entry(version)));
        }

        Assert.AreEqual(afterOne, scan.CommandsPrepared, "looking up a version prepared what looking up one had");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ResolvingMoreLocations_PreparesNoMoreCommands(bool batched)
    {
        using var catalogue = Open(batched ? "resolve-batched" : "resolve-alone");
        var blob = BlobId.FromBytes(SHA256.HashData([0xb2]).AsSpan(0, BlobId.Size));
        catalogue.ApplyDelta(
            DeltaId.FromBytes(SHA256.HashData([0xd1]).AsSpan(0, 16)),
            new IndexDelta
            {
                WriterId = WriterId.FromBytes(SHA256.HashData([0xa1]).AsSpan(0, 16)),
                Sequence = 1,
                Generation = 0,
                IndexGeneration = 1,
                Entries = [.. Enumerable.Range(0, 200).Select(ordinal =>
                    new IndexEntry(Object(ordinal), blob, (ulong)(88 + (ordinal * 300)), 200, 1, 1, IndexEntryType.Insertion))],
            });
        using var batch = batched ? catalogue.Batch() : null;

        Assert.AreEqual(blob, catalogue.ResolveLocation(Object(0))!.BlobId);
        var afterOne = catalogue.CommandsPrepared;
        for (var ordinal = 1; ordinal < 200; ordinal++)
        {
            var resolved = catalogue.ResolveLocation(Object(ordinal))!;
            Assert.AreEqual((ulong)(88 + (ordinal * 300)), resolved.PhysicalOffset);
        }

        Assert.IsNull(catalogue.ResolveLocation(Object(1_000)));
        Assert.AreEqual(afterOne, catalogue.CommandsPrepared, "resolving a location prepared what resolving one had");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AskingWhetherMoreSegmentsMayBeReused_PreparesNoMoreCommands(bool batched)
    {
        // What the dedup gate asks of each segment and manifest a publish
        // writes: the reuse candidate, whether this writer holds its own copy
        // of a candidate another wrote, and, once read back, that it was.
        using var catalogue = Open(batched ? "reuse-batched" : "reuse-alone");
        var blob = BlobId.FromBytes(SHA256.HashData([0xb3]).AsSpan(0, BlobId.Size));
        var other = WriterId.FromBytes(SHA256.HashData([0xa2]).AsSpan(0, 16));
        var own = WriterId.FromBytes(SHA256.HashData([0xa3]).AsSpan(0, 16));
        catalogue.ApplyDelta(
            DeltaId.FromBytes(SHA256.HashData([0xd2]).AsSpan(0, 16)),
            new IndexDelta
            {
                WriterId = other,
                Sequence = 1,
                Generation = 0,
                IndexGeneration = 1,
                Entries = [.. Enumerable.Range(0, 200).Select(ordinal =>
                    new IndexEntry(Object(ordinal), blob, (ulong)(88 + (ordinal * 300)), 200, 1, 1, IndexEntryType.Insertion))],
            });
        using var batch = batched ? catalogue.Batch() : null;

        AskOfEach(catalogue, 0, other, own);
        var afterOne = catalogue.CommandsPrepared;
        for (var ordinal = 1; ordinal < 200; ordinal++)
        {
            AskOfEach(catalogue, ordinal, other, own);
        }

        Assert.IsNull(catalogue.FindReuseCandidate(Object(1_000)));
        Assert.AreEqual(afterOne, catalogue.CommandsPrepared, "asking of a segment prepared what asking of one had");
    }

    private Catalogue Open(string name) => Catalogue.Open(Path.Combine(_root, name + ".db"), Repo);

    /// <summary>A version's row and its contents, as a walk or a capture records them.</summary>
    private static void Record(Catalogue catalogue, int version)
    {
        var id = Object(version);
        catalogue.RecordFileVersion(id, (ulong)(version * 1_000), modifiedAt: (ulong)version, metadataDigest: SHA256.HashData(id.ToArray()));
        catalogue.RecordVersionContents(id, Enumerable.Range(0, 1 + (version % 3)).Select(content => Object(1_000_000 + version + content)));
    }

    /// <summary>The dedup gate's questions of one segment, each answered as the catalogue holds it.</summary>
    private static void AskOfEach(Catalogue catalogue, int ordinal, WriterId other, WriterId own)
    {
        var id = Object(ordinal);
        Assert.AreEqual(new ReuseCandidate(other, Verified: false), catalogue.FindReuseCandidate(id));
        Assert.IsTrue(catalogue.HasLocationBy(id, other));
        Assert.IsFalse(catalogue.HasLocationBy(id, own));
        catalogue.RecordVerified(id);
        Assert.AreEqual(new ReuseCandidate(other, Verified: true), catalogue.FindReuseCandidate(id));
    }

    private static ObjectId Object(int ordinal) => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(ordinal)));

    /// <summary>A footer's table entry for <see cref="Object"/>, each field of it apart from the others.</summary>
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
