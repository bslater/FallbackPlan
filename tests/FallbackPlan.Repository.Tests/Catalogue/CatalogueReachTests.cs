using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What damaged blobs reach, as the catalogue traces it (FR-VER-005,
/// specification 04 §7): the objects a read would take from them, the file
/// versions that need those objects, and so the snapshots and paths a restore
/// of which would meet the damage. The reverse of what the manifests say,
/// kept beside them because the manifests are sealed. A snapshot a person
/// deleted is forgotten, and nothing else with it (FR-GC-013). A blob
/// retention deleted is no longer among those it locates anything in
/// (FR-GC-006), nor among an object's live locations, each of which a
/// destination's keep-set keeps (FR-GC-010), nor among the blobs a peer may
/// be told to drop beside what this machine lists (FR-GC-010).
/// </summary>
/// <remarks>
/// Rows written by hand, so each rule is seen alone: a version is reached
/// through any content object it needs, or through its own manifest; a
/// snapshot's own records reach the snapshot; an object whose read resolves
/// elsewhere is not reached from here at all; and an object nothing traces
/// is counted, never dropped — because a caller that cannot place damage
/// must not report the snapshots it could not rule out as untouched.
/// </remarks>
[TestClass]
public sealed class CatalogueReachTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly byte[] SnapshotA = [.. Enumerable.Repeat((byte)0xA1, 16)];
    private static readonly byte[] SnapshotB = [.. Enumerable.Repeat((byte)0xB2, 16)];

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-reach", Guid.NewGuid().ToString("n"));

    private string CataloguePath => Path.Combine(_root, "catalogue.db");

    private Catalogue Open() => Catalogue.Open(CataloguePath, Repo);

    private static ObjectId Object(byte seed) => ObjectId.FromBytes([.. Enumerable.Repeat(seed, 32)]);

    private static BlobId Blob(byte seed) => BlobId.FromBytes([.. Enumerable.Repeat(seed, 16)]);

    private static string Hex(byte[] snapshotId) => Convert.ToHexStringLower(snapshotId);

    /// <summary>Places each object in a blob, as one writer's delta at <paramref name="generation"/>.</summary>
    private static void Locate(Catalogue catalogue, byte delta, ulong generation, params (ObjectId Object, BlobId Blob)[] placed) =>
        catalogue.ApplyDelta(
            DeltaId.FromBytes([.. Enumerable.Repeat(delta, 16)]),
            new IndexDelta
            {
                WriterId = WriterId.FromBytes([.. Enumerable.Repeat((byte)0x77, 16)]),
                Sequence = delta,
                Generation = generation,
                Entries = [.. placed.Select(item => new IndexEntry(item.Object, item.Blob, 88, 100, 1, 1, IndexEntryType.Insertion))],
            });

    private static void Version(Catalogue catalogue, ObjectId version, params ObjectId[] contents)
    {
        catalogue.RecordFileVersion(version, 10);
        catalogue.RecordVersionContents(version, contents);
    }

    private static void Snapshot(Catalogue catalogue, byte[] snapshotId, ObjectId manifest, ObjectId rootTree)
    {
        catalogue.RecordSnapshot(
            snapshotId, new byte[16], new byte[16], manifest, rootTree, publicationGeneration: 0,
            captureStatus: 1, signatureState: 1);
        catalogue.RecordSnapshotStructure(snapshotId, manifest);
        catalogue.RecordSnapshotStructure(snapshotId, rootTree);
    }

    [TestMethod]
    public void ForgetSnapshot_TakesThatSnapshotOutOfTheListing_AndNoOther()
    {
        using var catalogue = Open();
        Snapshot(catalogue, SnapshotA, Object(0x41), Object(0x51));
        Snapshot(catalogue, SnapshotB, Object(0x42), Object(0x52));

        catalogue.ForgetSnapshot(SnapshotA);

        // Forgetting what is not there is not a fault: a pass that deleted the
        // snapshot and a later one that finds it gone ask the same thing.
        catalogue.ForgetSnapshot([.. Enumerable.Repeat((byte)0xC3, 16)]);

        Assert.AreEqual(Hex(SnapshotB), Hex(Assert.ContainsSingle(catalogue.EnumerateSnapshots()).SnapshotId.ToArray()));
    }

    [TestMethod]
    public void ReachOf_ADamagedSegment_ReachesEveryVersionThatNeedsIt_AndEverySnapshotAndPathHoldingThem()
    {
        using var catalogue = Open();
        var (s1, s2, s3) = (Object(0x01), Object(0x02), Object(0x03));
        var (v1, v2) = (Object(0x11), Object(0x12));
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)), (s2, Blob(0xD2)), (s3, Blob(0xD1)));
        Version(catalogue, v1, s1, s2);
        Version(catalogue, v2, s2, s3);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        Snapshot(catalogue, SnapshotB, Object(0x22), Object(0x32));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1), ("docs/notes.txt", EntryKind.File, v2)], Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/notes.txt", EntryKind.File, v2)], Object(0x32));

        var reach = catalogue.ReachOf([Blob(0xD2)], sampleLimit: 5);

        // s2 is needed by both versions; notes.txt is held by both snapshots.
        CollectionAssert.AreEquivalent(new[] { Hex(SnapshotA), Hex(SnapshotB) }, reach.Snapshots.ToList());
        Assert.AreEqual(2, reach.Files, "two distinct paths, however many snapshots hold them");
        CollectionAssert.AreEqual(new[] { "docs/notes.txt", "docs/report.txt" }, reach.FileSample.ToList());
        Assert.AreEqual(0, reach.Structures);
        Assert.AreEqual(0, reach.Untraced);
        Assert.IsTrue(reach.Complete);
    }

    [TestMethod]
    public void ReachOf_AFolderTwoSnapshotsShare_ReachesBoth_AtTheOnePath()
    {
        // The folder's entries are kept once, under its tree (ADR-0151), and
        // each snapshot that holds the tree holds what is in it.
        using var catalogue = Open();
        var (s1, v1, docs) = (Object(0x01), Object(0x11), Object(0x61));
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)));
        Version(catalogue, v1, s1);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        Snapshot(catalogue, SnapshotB, Object(0x22), Object(0x32));
        CatalogueTrees.Record(catalogue, [("docs", EntryKind.DirectoryPlaceholder, docs), ("docs/report.txt", EntryKind.File, v1), ("a.txt", EntryKind.File, Object(0x13))], Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs", EntryKind.DirectoryPlaceholder, docs), ("docs/report.txt", EntryKind.File, v1), ("b.txt", EntryKind.File, Object(0x14))], Object(0x32));

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        CollectionAssert.AreEquivalent(new[] { Hex(SnapshotA), Hex(SnapshotB) }, reach.Snapshots.ToList());
        Assert.AreEqual("docs/report.txt", Assert.ContainsSingle(reach.FileSample));
        Assert.AreEqual(1, reach.Files);
    }

    [TestMethod]
    public void ReachOf_ABlobOnlyOneSnapshotNeeds_LeavesTheOtherOut()
    {
        using var catalogue = Open();
        var (s1, s3) = (Object(0x01), Object(0x03));
        var (v1, v2) = (Object(0x11), Object(0x12));
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)), (s3, Blob(0xD3)));
        Version(catalogue, v1, s1);
        Version(catalogue, v2, s3);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        Snapshot(catalogue, SnapshotB, Object(0x22), Object(0x32));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1)], Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v2)], Object(0x32));

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual(1, reach.Files);
    }

    [TestMethod]
    public void ReachOf_AVersionsOwnManifest_ReachesItsPaths()
    {
        using var catalogue = Open();
        var v1 = Object(0x11);
        Locate(catalogue, 1, 0, (v1, Blob(0xE1)));
        Version(catalogue, v1);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1)], Object(0x31));

        var reach = catalogue.ReachOf([Blob(0xE1)], sampleLimit: 5);

        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual("docs/report.txt", Assert.ContainsSingle(reach.FileSample));
    }

    [TestMethod]
    public void ReachOf_ASnapshotsOwnRecords_ReachTheSnapshot_NotItsFiles()
    {
        using var catalogue = Open();
        var (manifest, root, continuation) = (Object(0x21), Object(0x31), Object(0x41));
        Locate(catalogue, 1, 0, (root, Blob(0xE1)), (continuation, Blob(0xE2)));
        Snapshot(catalogue, SnapshotA, manifest, root);
        catalogue.RecordSnapshotStructure(SnapshotA, continuation);
        Snapshot(catalogue, SnapshotB, Object(0x22), Object(0x32));

        var reach = catalogue.ReachOf([Blob(0xE2)], sampleLimit: 5);

        // A tree that will not read is a listing lost for a restore that
        // rebuilds from that copy, whatever its files' own bytes are.
        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual(1, reach.Structures);
        Assert.AreEqual(0, reach.Files);
    }

    [TestMethod]
    public void ReachOf_AnObjectWhoseReadResolvesToAnotherBlob_IsNotReachedFromThisOne()
    {
        // Compaction's shape: the object was copied into a newer blob at a
        // later generation, and every read now resolves there. What is left
        // in the old blob is nothing a restore would read.
        using var catalogue = Open();
        var s1 = Object(0x01);
        var v1 = Object(0x11);
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)));
        Locate(catalogue, 2, 1, (s1, Blob(0xD9)));
        Version(catalogue, v1, s1);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1)], Object(0x31));

        var old = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);
        var current = catalogue.ReachOf([Blob(0xD9)], sampleLimit: 5);

        Assert.IsEmpty(old.Snapshots);
        Assert.IsTrue(old.Complete, "a superseded copy is placed, and placed nowhere that matters");
        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(current.Snapshots));
    }

    [TestMethod]
    public void ReachOf_AnObjectNothingTraces_IsCounted_SoTheReachIsNotComplete()
    {
        using var catalogue = Open();
        var (traced, stray) = (Object(0x01), Object(0x0F));
        var v1 = Object(0x11);
        Locate(catalogue, 1, 0, (traced, Blob(0xD1)), (stray, Blob(0xD1)));
        Version(catalogue, v1, traced);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1)], Object(0x31));

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        Assert.AreEqual(1, reach.Untraced);
        Assert.IsFalse(reach.Complete, "what cannot be placed rules out nothing");
        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots), "what can be placed still is");
    }

    [TestMethod]
    public void ReachOf_ManyPaths_SamplesTheFirstInOrder_AndCountsThemAll()
    {
        using var catalogue = Open();
        var segment = Object(0x01);
        Locate(catalogue, 1, 0, (segment, Blob(0xD1)));
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        var entries = new List<(string, EntryKind, ObjectId)>();
        for (byte i = 0; i < 8; i++)
        {
            var version = Object((byte)(0x50 + i));
            Version(catalogue, version, segment);
            entries.Add(($"docs/file-{7 - i}.txt", EntryKind.File, version));
        }

        CatalogueTrees.Record(catalogue, entries, Object(0x31));

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 3);

        Assert.AreEqual(8, reach.Files);
        CollectionAssert.AreEqual(new[] { "docs/file-0.txt", "docs/file-1.txt", "docs/file-2.txt" }, reach.FileSample.ToList());
    }

    [TestMethod]
    public void ReachOf_WhileAnotherConnectionHoldsTheWriteLock_StillAnswers()
    {
        // The status read traces damage while a capture may be writing the
        // same catalogue. A trace is a read, and waiting on the write lock
        // would stall the status for as long as the capture holds it.
        using var catalogue = Open();
        var segment = Object(0x01);
        var v1 = Object(0x11);
        Locate(catalogue, 1, 0, (segment, Blob(0xD1)));
        Version(catalogue, v1, segment);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(catalogue, [("docs/report.txt", EntryKind.File, v1)], Object(0x31));

        using var writer = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = CataloguePath, Pooling = false }.ToString());
        writer.Open();
        using var held = writer.BeginTransaction(deferred: false);

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual("docs/report.txt", Assert.ContainsSingle(reach.FileSample));
    }

    [TestMethod]
    public void ReachOf_SeveralDamagedBlobs_ReachWhatEachHolds_AndNothingTheOthersHold()
    {
        // Each damaged blob holds a different file's only segment, and a
        // third blob, not damaged, holds another's. The trace reaches both
        // damaged files and leaves the third out, however it reads them.
        using var catalogue = Open();
        var (s1, s2, s3) = (Object(0x01), Object(0x02), Object(0x03));
        var (v1, v2, v3) = (Object(0x11), Object(0x12), Object(0x13));
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)), (s2, Blob(0xD2)), (s3, Blob(0xD3)));
        Version(catalogue, v1, s1);
        Version(catalogue, v2, s2);
        Version(catalogue, v3, s3);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(
            catalogue,
            [("docs/a.txt", EntryKind.File, v1), ("docs/b.txt", EntryKind.File, v2), ("docs/c.txt", EntryKind.File, v3)],
            Object(0x31));

        var reach = catalogue.ReachOf([Blob(0xD1), Blob(0xD2), Blob(0xEE)], sampleLimit: 5);

        CollectionAssert.AreEqual(new[] { "docs/a.txt", "docs/b.txt" }, reach.FileSample.ToList());
        Assert.AreEqual(2, reach.Files);
        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual(0, reach.Untraced);
    }

    [TestMethod]
    public void ReachOf_ADamagedFolderTree_ReachesEverySnapshotHoldingIt_ThoughNoStructureNamesIt()
    {
        // Two snapshots hold one folder's tree, and each names only its own
        // record as its structure. The tree is reached from each snapshot's
        // root, so its damage reaches both.
        using var catalogue = Open();
        var (folder, version, other) = (Object(0x41), Object(0x11), Object(0x12));
        Locate(catalogue, 1, 0, (folder, Blob(0xD1)));
        OwnRecordsOnly(catalogue, SnapshotA, Object(0x21), Object(0x31));
        OwnRecordsOnly(catalogue, SnapshotB, Object(0x22), Object(0x32));
        CatalogueTrees.Record(catalogue, [("docs", EntryKind.DirectoryPlaceholder, folder), ("docs/a.txt", EntryKind.File, version)], Object(0x31));
        CatalogueTrees.Record(
            catalogue,
            [("docs", EntryKind.DirectoryPlaceholder, folder), ("docs/a.txt", EntryKind.File, version), ("b.txt", EntryKind.File, other)],
            Object(0x32));

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        CollectionAssert.AreEquivalent(new[] { Hex(SnapshotA), Hex(SnapshotB) }, reach.Snapshots.ToList());
        Assert.AreEqual(2, reach.Structures);
        Assert.AreEqual(0, reach.Untraced);
    }

    [TestMethod]
    public void ReachOf_SeveralDamagedSegments_ReachTheVersionsEachIsContentOf_AndNoOther()
    {
        // A trace looks up what every damaged segment is content of together,
        // in one read of every version's contents (ADR-0205): each reaches its
        // own versions, and a segment of another blob reaches nothing.
        using var catalogue = Open();
        var (s1, s2, s3, s4) = (Object(0x01), Object(0x02), Object(0x03), Object(0x04));
        var (v1, v2, v3) = (Object(0x11), Object(0x12), Object(0x13));
        Locate(catalogue, 1, 0, (s1, Blob(0xD1)), (s2, Blob(0xD2)), (s3, Blob(0xD3)), (s4, Blob(0xD4)));
        Version(catalogue, v1, s1);
        Version(catalogue, v2, s2);
        Version(catalogue, v3, s3, s4);
        Snapshot(catalogue, SnapshotA, Object(0x21), Object(0x31));
        CatalogueTrees.Record(
            catalogue,
            [("a.txt", EntryKind.File, v1), ("b.txt", EntryKind.File, v2), ("c.txt", EntryKind.File, v3)],
            Object(0x31));

        var reach = catalogue.ReachOf([Blob(0xD1), Blob(0xD4)], sampleLimit: 5);

        CollectionAssert.AreEqual(new[] { "a.txt", "c.txt" }, reach.FileSample.ToList());
        Assert.AreEqual(2, reach.Files);
        Assert.AreEqual(0, reach.Untraced, "every damaged segment is placed");
    }

    [TestMethod]
    public void ReachOf_ADamagedContinuation_ReachesTheSnapshotsHoldingItsChainsHead()
    {
        // A folder whose tree runs past one record is reached at its head, and
        // its continuations are kept under that head (ADR-0204).
        using var catalogue = Open();
        var (head, continuation, version) = (Object(0x42), Object(0x43), Object(0x11));
        Locate(catalogue, 1, 0, (continuation, Blob(0xD1)));
        OwnRecordsOnly(catalogue, SnapshotA, Object(0x21), Object(0x31));
        OwnRecordsOnly(catalogue, SnapshotB, Object(0x22), Object(0x32));
        CatalogueTrees.Record(catalogue, [("big", EntryKind.DirectoryPlaceholder, head), ("big/a.txt", EntryKind.File, version)], Object(0x31));
        CatalogueTrees.Record(catalogue, [("small.txt", EntryKind.File, version)], Object(0x32));
        catalogue.RecordTreeContinuations([(head, continuation)]);

        var reach = catalogue.ReachOf([Blob(0xD1)], sampleLimit: 5);

        Assert.AreEqual(Hex(SnapshotA), Assert.ContainsSingle(reach.Snapshots));
        Assert.AreEqual(1, reach.Structures);
        Assert.AreEqual(0, reach.Untraced);
    }

    /// <summary>A snapshot's row, and a structure naming only its own record, no tree.</summary>
    private static void OwnRecordsOnly(Catalogue catalogue, byte[] snapshotId, ObjectId manifest, ObjectId rootTree)
    {
        catalogue.RecordSnapshot(
            snapshotId, new byte[16], new byte[16], manifest, rootTree, publicationGeneration: 0,
            captureStatus: 1, signatureState: 1);
        catalogue.RecordSnapshotStructure(snapshotId, manifest);
    }

    [TestMethod]
    public void LocatedBlobs_NamesEveryBlobAnyObjectIsPlacedIn_Once()
    {
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)), (Object(0x02), Blob(0xD1)), (Object(0x03), Blob(0xD2)));

        CollectionAssert.AreEquivalent(new[] { Blob(0xD1), Blob(0xD2) }, catalogue.LocatedBlobs().ToList());
    }

    [TestMethod]
    public void LocatedBlobs_LeavesOutABlobKnownDeleted_AndNamesOneTombstoned()
    {
        // A blob retention deleted is one no store holds and no read takes
        // from (ADR-0232 §5); one tombstoned is still there until its grace
        // runs, and is named.
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)), (Object(0x02), Blob(0xD2)), (Object(0x03), Blob(0xD3)));
        catalogue.SetBlobState(Blob(0xD2), BlobState.Deleted);
        catalogue.SetBlobState(Blob(0xD3), BlobState.Tombstoned);

        CollectionAssert.AreEquivalent(new[] { Blob(0xD1), Blob(0xD3) }, catalogue.LocatedBlobs().ToList());
    }

    [TestMethod]
    public void LiveLocations_NamesEveryBlobAnObjectIsPlacedIn_ButOneKnownDeleted()
    {
        // A destination's keep-set keeps each blob that holds a copy of what
        // it reaches, not only the copy a read resolves to (ADR-0232 §3).
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)));
        Locate(catalogue, 2, 1, (Object(0x01), Blob(0xD2)));
        Locate(catalogue, 3, 2, (Object(0x01), Blob(0xD3)), (Object(0x02), Blob(0xD3)));
        catalogue.SetBlobState(Blob(0xD3), BlobState.Deleted);

        CollectionAssert.AreEquivalent(
            new[] { Blob(0xD1), Blob(0xD2) },
            catalogue.LiveLocations(Object(0x01)).Select(location => location.BlobId).ToList());
        Assert.IsEmpty(catalogue.LiveLocations(Object(0x02)), "its only blob is known deleted");
        Assert.IsEmpty(catalogue.LiveLocations(Object(0x09)), "nothing places it");
    }

    [TestMethod]
    public void LocatedBlobKeys_NamesEachBlobSomethingIsPlacedIn_WithTheStoreKeyRecordedForIt_ButOneKnownDeleted()
    {
        // What a peer may be told to drop beside what this machine lists
        // (ADR-0232 Amendment 6): each blob the catalogue places something
        // in, once, by the store key it was recorded under. A blob with no
        // store key on record gives none, for the caller to derive, and so
        // does one whose row only a state gave; a blob known deleted, or one
        // nothing is placed in, is not named.
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)), (Object(0x02), Blob(0xD1)));
        Locate(catalogue, 2, 1, (Object(0x03), Blob(0xD2)), (Object(0x04), Blob(0xD3)), (Object(0x05), Blob(0xD5)));
        var recorded = StoreBlobKey.FromBytes([.. Enumerable.Repeat((byte)0xE1, StoreBlobKey.Size)]);
        catalogue.RecordBlob(Blob(0xD1), recorded, BlobClass.Data, new KeyGeneration(1), 2, 200, []);
        catalogue.RecordBlob(
            Blob(0xD4), StoreBlobKey.FromBytes([.. Enumerable.Repeat((byte)0xE4, StoreBlobKey.Size)]),
            BlobClass.Data, new KeyGeneration(1), 1, 100, []);
        catalogue.SetBlobState(Blob(0xD3), BlobState.Deleted);
        catalogue.SetBlobState(Blob(0xD5), BlobState.Tombstoned);

        var located = catalogue.LocatedBlobKeys();

        Assert.HasCount(3, located);
        Assert.AreEqual(recorded, located.Single(blob => blob.BlobId.Equals(Blob(0xD1))).StoreBlobKey);
        Assert.IsNull(located.Single(blob => blob.BlobId.Equals(Blob(0xD2))).StoreBlobKey, "no store key is on record for it");
        Assert.IsNull(
            located.Single(blob => blob.BlobId.Equals(Blob(0xD5))).StoreBlobKey,
            "its row holds only a state, and the id its store key column was given is no store key");
    }

    [TestMethod]
    public void ResolveLocation_AWinnerInABlobKnownDeleted_IsPassedOver_AndReportedInOneSentence()
    {
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)));
        Locate(catalogue, 2, 1, (Object(0x01), Blob(0xD2)));
        catalogue.SetBlobState(Blob(0xD2), BlobState.Deleted);

        Assert.AreEqual(Blob(0xD1), catalogue.ResolveLocation(Object(0x01))?.BlobId);
        var finding = Assert.ContainsSingle(catalogue.Findings());
        Assert.AreEqual(DamageKind.MissingBlob, finding.Kind);
        Assert.AreEqual(
            $"The winning index entry for object {Object(0x01)} names deleted blob {Blob(0xD2)}; "
            + "treated as superseded (specification 07 §3 rule 3).",
            finding.Detail);
    }

    [TestMethod]
    public void LocatedBlobs_NamesABlobOnce_HoweverOftenAndByWhomItsObjectsArePlacedAgain()
    {
        // The same object placed in the same blob by a later delta, a second
        // object placed there by another writer, and a blob reached only by a
        // location ranked below another of its object's: each blob is still
        // named once, and only blobs something is placed in are named.
        using var catalogue = Open();
        Locate(catalogue, 1, 0, (Object(0x01), Blob(0xD1)));
        Locate(catalogue, 2, 1, (Object(0x01), Blob(0xD1)), (Object(0x01), Blob(0xD3)));
        catalogue.ApplyDelta(
            DeltaId.FromBytes([.. Enumerable.Repeat((byte)0x09, 16)]),
            new IndexDelta
            {
                WriterId = WriterId.FromBytes([.. Enumerable.Repeat((byte)0x55, 16)]),
                Sequence = 1,
                Generation = 0,
                Entries = [new IndexEntry(Object(0x02), Blob(0xD1), 88, 100, 1, 1, IndexEntryType.Insertion)],
            });

        var located = catalogue.LocatedBlobs();

        Assert.HasCount(2, located);
        CollectionAssert.AreEquivalent(new[] { Blob(0xD1), Blob(0xD3) }, located.ToList());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
