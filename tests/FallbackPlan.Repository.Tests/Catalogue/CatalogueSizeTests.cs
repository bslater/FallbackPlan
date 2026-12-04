using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

/// <summary>
/// What the catalogue costs per file version (NFR-PERF-011): the
/// assertion half of the budget, beside the figure
/// <c>PerformanceTests/CatalogueSizeBenchmark</c> publishes. Both seed
/// through <see cref="CatalogueSeeding"/>, so the pinned ceiling and the
/// published number describe one catalogue.
/// </summary>
/// <remarks>
/// <para>
/// A benchmark is not an assertion ([traceability
/// matrix](../../../docs/requirements/traceability.md)), and a stopwatch
/// in a unit suite is a flake. What is asserted here is instead the thing
/// the budget is actually about: <b>bytes per row, which is a property of
/// the schema rather than of the scale</b>. The scale-invariance case is
/// what lets a measurement at a few thousand versions speak to scale M's
/// ten million — the ratio is flat, and falls slightly as the B-trees
/// fill, so the small measurement is the conservative one.
/// </para>
/// <para>
/// The ceilings are measured figures, not the requirement's target. The
/// target was 400 B/version until Q26 restated it as what this schema costs
/// at scale M's own shape, 900 B/version, which 100 000 versions measure 873
/// against. Until ADR-0148 the first target was <b>missed by the schema
/// itself</b>: the floor — a version, the one path that reaches it and its
/// own manifest's location, with no segment anywhere — cost more than 400 B,
/// so no corpus and no dedup ratio could bring a real catalogue inside the
/// budget. The floor now costs about the budget, so what a catalogue is over
/// it by is what its segment references cost.
/// <c>AFileVersionWithNoSegmentsAtAll_CostsAboutTheWholeBudget</c> pins that;
/// the requirement row carries the figures.
/// </para>
/// <para>
/// The headline's shape names each version by one path in one snapshot,
/// which is the set whose every file changes in every snapshot. A set where
/// fewer change names each version in more snapshots. A folder's entries
/// are kept once, under its tree (ADR-0151), so a snapshot pays for the
/// folders it changed and nothing for the entries of those it left alone:
/// <c>ASnapshotThatChangesNothing_CostsItsFilesNothing</c> and
/// <c>ASnapshotPaysForTheFoldersItChanged_EachWhole_AndThoseAboveThem</c>
/// pin both. Its structure named every folder it held, changed or not, at
/// about 82 B a folder, until it named only its own records (ADR-0204), and
/// <c>ASnapshotThatChangesNothing_CostsItsFoldersNothing</c> pins that.
/// </para>
/// <para>
/// For each version it creates, publication also records the content
/// objects the version needs, its segments and its alternate streams'
/// content, so that damage to one is traced to the version (FR-VER-005): a
/// <c>version_contents</c> entry for each segment reference, kept in blocks
/// under the version (ADR-0205, ADR-0206): 47 B each and 235 of the 873 a
/// version costs at 100 000 versions. The seeding held none of them until
/// it seeded what publication records of each version, so the figures
/// before it leave that plane out.
/// </para>
/// </remarks>
[TestClass]
public sealed class CatalogueSizeTests
{
    /// <summary>
    /// NFR-PERF-011's target as first written, which the floor alone once
    /// exceeded. The requirement now holds the catalogue to what its schema
    /// costs at scale M's own shape (Q26, settled as option (a)), which
    /// <c>PerformanceTests/CatalogueSizeBenchmark</c> measures at a size where
    /// the trees are as full as scale M's are.
    /// </summary>
    private const int FirstBudgetBytesPerVersion = 400;

    /// <summary>
    /// Enough versions for the B-trees to reach several levels and for one
    /// 4 KiB page to be a fifth of a byte per version, and few enough that
    /// seeding stays inside a unit suite's patience.
    /// </summary>
    private const int Versions = 3_000;

    [TestMethod]
    public void AFileVersionAtScaleMsOwnShape_CostsWhatTheSchemaCosts()
    {
        var perVersion = CatalogueSeeding.MeasureBytes(Versions) / (double)Versions;

        // Measured 904 B/version here, and 873 at 100 000 versions, with each
        // version's contents in blocks (ADR-0206); 1 070 and 1 043 a row a
        // content keyed by the version (ADR-0205), 1 059 and 1 034 keyed by
        // content, once the seeding held them as publication records them,
        // and 664 and 638 without them. A location kept under its own key
        // alone (ADR-0203) took 945 and 928 to 664 and 638, and they were
        // 2 520 and 2 477 before the catalogue's schema was first measured
        // against its budget (ADR-0144 to ADR-0147). This is the headline
        // figure rather than the regression guard: a whole added column
        // moves it by only about 5%, which is inside any band a different
        // page size or fill factor could also move it by. What guards the
        // schema is the per-plane case below, where the same change shows up
        // five times as large. NFR-PERF-011 holds scale M to 900 B/version
        // (Q26, settled as option (a)); this size, whose trees are less full,
        // measures a little over it, and 100 000 versions measure 873.
        Assert.IsGreaterThan(800, perVersion, $"{perVersion:F0} B/version");
        Assert.IsLessThan(1_000, perVersion, $"{perVersion:F0} B/version");
    }

    [TestMethod]
    [DataRow(CataloguePlanes.FileVersions, 165, 210, DisplayName = "file_versions and its identity index")]
    [DataRow(CataloguePlanes.TreeEntries, 125, 170, DisplayName = "folder_entries")]
    [DataRow(CataloguePlanes.Locations, 360, 460, DisplayName = "object_locations")]
    [DataRow(CataloguePlanes.Contents, 245, 315, DisplayName = "version_contents")]
    public void EachPlaneCostsWhatItsRowsAndIndexesCost(CataloguePlanes plane, int floor, int ceiling)
    {
        // Where the bytes are, which is what makes the headline actionable
        // and what a schema change has to get past. A hash's column added to
        // file_versions with an index on it moves that plane by more than
        // half while moving the total by a little over a tenth, so this is
        // the case that notices.
        var perVersion = CatalogueSeeding.MeasureBytes(Versions, planes: plane) / (double)Versions;

        Assert.IsGreaterThan(floor, perVersion, $"{plane}: {perVersion:F0} B/version");
        Assert.IsLessThan(ceiling, perVersion, $"{plane}: {perVersion:F0} B/version");
    }

    [TestMethod]
    public void AFileVersionWithNoSegmentsAtAll_CostsAboutTheWholeBudget()
    {
        // The floor: one file_versions row, the one folder_entries row that
        // makes the version reachable, and the one object_locations row for
        // its own manifest. A version no snapshot names is not restorable
        // and is not one of scale M's ten million, so nothing below this is
        // a catalogue anybody could restore from.
        var floor = CatalogueSeeding.MeasureBytes(Versions, segmentsPerVersion: 0) / (double)Versions;

        Assert.IsGreaterThan(315, floor, $"{floor:F0} B/version");
        Assert.IsLessThan(405, floor, $"{floor:F0} B/version");

        // Stated as an assertion rather than left in prose. Until ADR-0148
        // the floor alone was more than the budget, so it was the schema that
        // missed it before any segment existed. It measured 395 B/version at
        // 20 000 versions, and 372 once a folder's entries were keyed by its
        // tree (ADR-0151), but here, where the trees are less full, just over
        // the budget. Once a location was kept under its own key alone
        // (ADR-0203) it measured 354 here and 322 at 100 000 versions, so the
        // floor is inside the budget at every size this measures. What a
        // catalogue is over the budget by is its segment references.
        Assert.IsLessThan(
            FirstBudgetBytesPerVersion,
            floor,
            $"the floor is {floor:F0} B/version against the {FirstBudgetBytesPerVersion} B first budgeted");
    }

    [TestMethod]
    public void ALocation_IsKeptUnderItsOwnKeyAlone()
    {
        // A location's key leads with its object, which is how every read of
        // one asks. An index by blob restated each location's key a second
        // time, about 45 B of the 110 a location cost, for one question the
        // blob's own number answers: which blobs hold anything (ADR-0203).
        var root = Path.Combine(Path.GetTempPath(), "fbp-catalogue-indexes", Guid.NewGuid().ToString("n"));
        var path = Path.Combine(root, "catalogue.db");
        try
        {
            using (FallbackPlan.Repository.Catalogue.Catalogue.Open(
                path, RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"))))
            {
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            using var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'object_locations';";
            using var reader = command.ExecuteReader();
            var indexes = new List<string>();
            while (reader.Read())
            {
                indexes.Add(reader.GetString(0));
            }

            Assert.IsEmpty(indexes, string.Join(", ", indexes));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void ASnapshotThatChangesNothing_CostsItsFilesNothing()
    {
        // Each snapshot holds every file of its set, changed or not. Kept by
        // snapshot, each file a snapshot left alone cost it a tree entry,
        // 132 B, so a catalogue grew with the snapshots it kept as well as
        // with its versions. Kept under the folder's tree, a snapshot that
        // changed nothing reaches the root an earlier one recorded.
        var (one, _) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 1, changedPerSnapshot: 0);
        var (two, versions) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 2, changedPerSnapshot: 0);
        Assert.AreEqual(Versions, versions, "a snapshot that changes nothing adds no version");

        var perFile = (two - one) / (double)Versions;
        Assert.IsLessThan(1, perFile, $"{perFile:F2} B per unchanged file per snapshot");
    }

    [TestMethod]
    public void ASnapshotThatChangesNothing_CostsItsFoldersNothing()
    {
        // A snapshot's structure named every tree it held, so that damage to
        // a tree was traced to each snapshot holding it: 81.9 B for each
        // folder each kept snapshot held, changed or not. It names only its
        // own records now, and its trees are reached from its root (ADR-0204):
        // ten snapshots that change nothing, against one, over the seeding's
        // thirty folders and the five above them.
        const int Folders = (Versions / 100) + 5;
        const int Unchanged = 10;
        var (one, _) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 1, changedPerSnapshot: 0);
        var (eleven, _) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 1 + Unchanged, changedPerSnapshot: 0);

        var perFolder = (eleven - one) / (double)(Unchanged * Folders);
        Assert.IsLessThan(5, perFolder, $"{perFolder:F1} B per folder per unchanged snapshot");
    }

    [TestMethod]
    public void ASnapshotPaysForTheFoldersItChanged_EachWhole_AndThoseAboveThem()
    {
        // One file changes. The snapshot pays for its version, for its
        // folder's hundred entries, siblings included, and for each folder
        // above it: the thirty the projects folder holds and one each in the
        // three above that and the root. Nothing else.
        const int changedFolderRows = 100 + 30 + 1 + 1 + 1 + 1;
        var (one, _) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 1, changedPerSnapshot: 0);
        var (two, versions) = CatalogueSeeding.MeasureSnapshotBytes(Versions, snapshots: 2, changedPerSnapshot: 1);
        Assert.AreEqual(Versions + 1, versions);

        var cost = two - one;
        Assert.IsLessThan(changedFolderRows * 150 + 2_000, cost, $"{cost:N0} B for a snapshot that changed one file");
        Assert.IsGreaterThan(changedFolderRows * 60, cost, $"{cost:N0} B for a snapshot that changed one file");
    }

    [TestMethod]
    public void TheCostIsPerRowAndNotPerScale_SoASmallMeasurementSpeaksForALargeOne()
    {
        // The whole reason a measurement at a few thousand versions is
        // evidence about ten million. If this ever stopped holding, every
        // figure this suite and the harness publish would be a statement
        // about their own scale and nothing else.
        const int larger = Versions * 4;

        var small = CatalogueSeeding.MeasureBytes(Versions) / (double)Versions;
        var large = CatalogueSeeding.MeasureBytes(larger) / (double)larger;

        var drift = Math.Abs(large - small) / small;
        Assert.IsLessThan(
            0.05,
            drift,
            $"{small:F0} B/version at {Versions:N0} against {large:F0} at {larger:N0}");

        // And it falls rather than rises as the trees fill, so the cheap
        // measurement is the conservative one.
        Assert.IsLessThan(small * 1.02, large, $"{small:F0} -> {large:F0} B/version");
    }
}
