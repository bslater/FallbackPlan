using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Index;
using FallbackPlan.TestSupport;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// A catalogue holds each damage finding once, however often it is met
/// (FR-MAN-012, ADR-0208). A set's status counts the findings its catalogue
/// holds, so a finding held twice is damage counted twice. A lookup that
/// meets a winning location naming a deleted blob records that once, however
/// often the object is resolved, and a finding met again after the catalogue
/// reopens is not held again, nor logged again. Findings that differ in
/// their kind, object, blob or detail are each held, in the order they were
/// first met, and a detail that spells out an identifier's bytes is not
/// taken for a finding naming that identifier.
/// </summary>
[TestClass]
public sealed class CatalogueFindingTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-finding-tests", Guid.NewGuid().ToString("n"));

    private Catalogue Open() => Catalogue.Open(Path.Combine(_root, "catalogue.db"), Repo);

    [TestMethod]
    public void AFindingRecordedAgain_IsHeldOnce()
    {
        using var catalogue = Open();
        var finding = new DamageFinding(DamageKind.MissingBlob, "Object 01 is referenced but no scanned blob carries it.");

        Assert.IsTrue(catalogue.RecordFinding(finding, Object(1)));
        Assert.IsFalse(catalogue.RecordFinding(finding, Object(1)));

        Assert.AreEqual(finding, Assert.ContainsSingle(catalogue.Findings()));
    }

    [TestMethod]
    public void FindingsThatDifferInAnyPart_AreEachHeld()
    {
        using var catalogue = Open();
        var missing = new DamageFinding(DamageKind.MissingBlob, "detail");

        catalogue.RecordFinding(missing);
        catalogue.RecordFinding(new DamageFinding(DamageKind.CorruptRecord, "detail"));
        catalogue.RecordFinding(new DamageFinding(DamageKind.MissingBlob, "another detail"));
        catalogue.RecordFinding(missing, Object(1));
        catalogue.RecordFinding(missing, Object(2));
        catalogue.RecordFinding(missing, blobId: Blob(1));
        catalogue.RecordFinding(missing, Object(1), Blob(1));

        Assert.HasCount(7, catalogue.Findings());
    }

    [TestMethod]
    public void ADetailSpellingAnIdentifiersBytes_IsNotTakenForAFindingNamingIt()
    {
        using var catalogue = Open();

        // Blob(0x41) is sixteen bytes of 'A'.
        catalogue.RecordFinding(new DamageFinding(DamageKind.MissingBlob, "x"), blobId: Blob(0x41));
        catalogue.RecordFinding(new DamageFinding(DamageKind.MissingBlob, new string('A', 16) + "x"));

        // Object(0x00) is thirty-two zero bytes, and naming no blob is a zero
        // too, so unmarked the object would read as no object and a detail
        // of zeros.
        catalogue.RecordFinding(new DamageFinding(DamageKind.MissingBlob, "x"), Object(0x00));
        catalogue.RecordFinding(new DamageFinding(DamageKind.MissingBlob, new string('\0', 32) + "x"));

        Assert.HasCount(4, catalogue.Findings());
    }

    [TestMethod]
    public void AFindingMetAgain_IsLoggedOnce()
    {
        var log = new RecordingLogger();
        using var catalogue = Catalogue.Open(Path.Combine(_root, "logged.db"), Repo, log);
        log.Clear();
        var finding = new DamageFinding(DamageKind.CorruptRecord, "Blob object 'blobs/data/01': the footer did not authenticate.");

        catalogue.RecordFinding(finding);
        catalogue.RecordFinding(finding);

        var logged = Assert.ContainsSingle(record => record.Level == LogLevel.Warning, log.Records);
        Assert.Contains(finding.Detail, logged.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AFindingMetAgainAfterOthers_KeepsItsFirstPlace()
    {
        using var catalogue = Open();
        var first = new DamageFinding(DamageKind.MissingBlob, "first");
        var second = new DamageFinding(DamageKind.CorruptRecord, "second");

        catalogue.RecordFinding(first);
        catalogue.RecordFinding(second);
        catalogue.RecordFinding(first);

        SequenceAssert.AreEqual([first, second], catalogue.Findings());
    }

    [TestMethod]
    public void AFindingMetAgainOnceTheCatalogueReopens_IsNotHeldAgain()
    {
        var finding = new DamageFinding(DamageKind.MissingIndexObject, "The tree manifest 01 is not present in any metadata blob.");
        using (var catalogue = Open())
        {
            catalogue.RecordFinding(finding, Object(1));
        }

        using var reopened = Open();
        Assert.IsFalse(reopened.RecordFinding(finding, Object(1)));
        Assert.ContainsSingle(reopened.Findings());
    }

    [TestMethod]
    public void ResolvingAnObjectWhoseWinnerNamesADeletedBlob_RecordsThatOnce()
    {
        using var catalogue = Open();
        catalogue.ApplyDelta(Delta(1), new IndexDelta
        {
            WriterId = Writer(1),
            Sequence = 1,
            Generation = 0,
            IndexGeneration = 1,
            Entries = [new IndexEntry(Object(1), Blob(1), 88, 100, 1, 1, IndexEntryType.Insertion)],
        });
        catalogue.ApplyDelta(Delta(2), new IndexDelta
        {
            WriterId = Writer(1),
            Sequence = 2,
            Generation = 0,
            IndexGeneration = 2,
            Entries = [new IndexEntry(Object(1), Blob(2), 999, 100, 1, 1, IndexEntryType.Supersession)],
        });
        catalogue.SetBlobState(Blob(2), BlobState.Deleted);

        // Every read of the object resolves it, and each meets the same
        // superseded winner (specification 07 §3 rule 3).
        for (var read = 0; read < 3; read++)
        {
            Assert.AreEqual(Blob(1), catalogue.ResolveLocation(Object(1))!.BlobId);
        }

        Assert.AreEqual(DamageKind.MissingBlob, Assert.ContainsSingle(catalogue.Findings()).Kind);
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

    private static ObjectId Object(byte seed) => ObjectId.FromBytes(Enumerable.Repeat(seed, 32).ToArray());

    private static BlobId Blob(byte seed) => BlobId.FromBytes(Enumerable.Repeat(seed, 16).ToArray());

    private static WriterId Writer(byte seed) => WriterId.FromBytes(Enumerable.Repeat(seed, 16).ToArray());

    private static DeltaId Delta(byte seed) => DeltaId.FromBytes(Enumerable.Repeat(seed, 16).ToArray());
}
