using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A rebuilt catalogue takes a folder an earlier snapshot of the same pass
/// held as already recorded only where nothing below it was missing
/// (FR-MAN-002, ADR-0151 Amendment 1): a folder with a record below it that no
/// readable blob carries is read again by each snapshot holding it, so the
/// pass counts the record missing for each of them and holds none of them,
/// where a folder with nothing missing is read once and held for the rest.
/// </summary>
/// <remarks>
/// The snapshots are <see cref="ReferenceRunHarness"/>'s, built by hand, all
/// holding one root tree whose large file lists a run no blob carries. Within
/// one pass the folder read again finds the same record missing, so the
/// catalogue it leaves is the one a pass holding the folder would leave; what
/// tells the two apart is the report.
/// </remarks>
[TestClass]
public sealed class ProjectedFolderMissingBelowTests : ReferenceRunHarness
{
    private CatalogueDb OpenCatalogue(string name) =>
        CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);

    [TestMethod]
    public async Task AFolderWithARecordMissingBelowIt_IsReadAgainByEachSnapshotHoldingIt()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        await BuildAsync(store, keys, writeSecondRun: false, snapshots: 3);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        using var catalogue = OpenCatalogue("missing-below");

        var report = await CatalogueProjector.ProjectAsync(catalogue, reader, store, Repo, keys, credential, CancellationToken.None);

        Assert.AreEqual(3, report.Snapshots);
        Assert.AreEqual(0, report.FoldersHeld, "a folder with a record missing below it is never taken as held");
        Assert.AreEqual(3, report.Missing, "the run no blob carries, once for each snapshot that read the folder again");
        Assert.AreEqual(3, report.FileVersions);
    }

    [TestMethod]
    public async Task AFolderWithNothingMissingBelowIt_IsReadOnce_AndHeldForTheOtherSnapshots()
    {
        // The control: the same three snapshots with every run written.
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        await BuildAsync(store, keys, snapshots: 3);
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        using var catalogue = OpenCatalogue("nothing-missing");

        var report = await CatalogueProjector.ProjectAsync(catalogue, reader, store, Repo, keys, credential, CancellationToken.None);

        Assert.AreEqual(3, report.Snapshots);
        Assert.AreEqual(2, report.FoldersHeld, "read for the first snapshot projected and held for the other two");
        Assert.AreEqual(0, report.Missing);
        Assert.AreEqual(1, report.FileVersions);
    }
}
