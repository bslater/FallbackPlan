using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Catalogue;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// What a catalogue lookup costs, counted in the pages it asks SQLite for
/// (NFR-PERF-004, NFR-PERF-010; FR-MAN-005, FR-MAN-006): the assertion
/// half of the latency targets, beside the figures
/// <c>PerformanceTests/CatalogueLookupBenchmark</c> publishes. Both seed
/// through <see cref="CatalogueSeeding"/>, so they describe one catalogue.
/// </summary>
/// <remarks>
/// <para>
/// A stopwatch in a unit suite is a flake, and a p99 at a few thousand
/// versions says nothing of one at ten million. What is asserted instead is
/// the thing a p99 at scale rests on: <b>a lookup asks for the pages its
/// key leads to, and their number grows with the depth of the B-trees it
/// searches, not with the catalogue's size</b>. A lookup that scanned,
/// a path resolved by reading every folder or a reuse candidate found by
/// reading every location, would ask for pages in proportion to the
/// catalogue, and sixteen times the catalogue would ask for about sixteen
/// times the pages. The answers are the same either way, so no case of
/// what a lookup returns would see it.
/// </para>
/// <para>
/// The count includes pages SQLite's cache already held, so it is the same
/// whatever ran before, and it is the count a cold read would pay for in
/// reads from the file. The benchmark measures that read.
/// </para>
/// </remarks>
[TestClass]
public sealed class CatalogueLookupCostTests
{
    /// <summary>The smaller catalogue's files, each with a version in each of two snapshots.</summary>
    private const int Files = 1_000;

    /// <summary>How much larger the second catalogue is.</summary>
    private const int Growth = 16;

    private const int Snapshots = 2;

    private const int Probes = 200;

    private static readonly string Root =
        Path.Combine(Path.GetTempPath(), "fbp-catalogue-lookup-cost", Guid.NewGuid().ToString("n"));

    private static string Small => Path.Combine(Root, "small", "catalogue.db");

    private static string Large => Path.Combine(Root, "large", "catalogue.db");

    [ClassInitialize]
    public static void Seed(TestContext context)
    {
        _ = context;
        foreach (var (path, files) in new[] { (Small, Files), (Large, Files * Growth) })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var catalogue = Catalogue.Open(path, CatalogueSeeding.Repository);
            CatalogueSeeding.FillSnapshots(catalogue, files, Snapshots, changedPerSnapshot: files);
        }
    }

    [ClassCleanup]
    public static void Remove()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    [TestMethod]
    public void APathLookup_AsksForTheSamePages_InACatalogueSixteenTimesTheSize()
    {
        // Each probe is in a folder the last did not ask, so the folder the
        // catalogue remembers from the last lookup never answers (ADR-0151):
        // every path is followed from the snapshot's root, in both.
        var newest = CatalogueSeeding.SnapshotIdOf(Snapshots - 1);
        var (small, large) = PagesPerLookup<string>(
            files => [.. Enumerable.Range(0, Probes).Select(probe => CatalogueSeeding.PathOf(probe * 101 % files))],
            (catalogue, path) => catalogue.LookupPath(newest, path) is not null);

        // Measured 24 pages a lookup in both: eight searches, for the
        // snapshot, an entry in each of the six folders from its root to the
        // file, and the file's version.
        AssertDoesNotGrowWithTheCatalogue(small, large, ceiling: 32);
    }

    [TestMethod]
    public void AReuseLookup_ForContentHeld_AsksForTheSamePages_InACatalogueSixteenTimesTheSize()
    {
        var (small, large) = PagesPerLookup(
            files => Probe(files * Snapshots, version => CatalogueSeeding.SegmentOf(version, version % CatalogueSeeding.SegmentsPerVersionAtScaleM)),
            (catalogue, segment) => catalogue.FindReuseCandidate(segment) is not null);

        // Measured 9 pages a lookup in both: the location, its blob, its
        // writer, and whether the object was verified.
        AssertDoesNotGrowWithTheCatalogue(small, large, ceiling: 12);
    }

    [TestMethod]
    public void AReuseLookup_ForNewContent_AsksForTheSamePages_InACatalogueSixteenTimesTheSize()
    {
        var (small, large) = PagesPerLookup(
            _ => Probe(Probes, probe => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(9_000_000_000L + probe)))),
            (catalogue, segment) => catalogue.FindReuseCandidate(segment) is null);

        // Measured 4 pages a lookup in both: the search that finds no location.
        AssertDoesNotGrowWithTheCatalogue(small, large, ceiling: 8);
    }

    [TestMethod]
    public void ALocationResolved_AsksForTheSamePages_InACatalogueSixteenTimesTheSize()
    {
        var (small, large) = PagesPerLookup(
            files => Probe(files * Snapshots, version => CatalogueSeeding.SegmentOf(version, version % CatalogueSeeding.SegmentsPerVersionAtScaleM)),
            (catalogue, segment) => catalogue.ResolveLocation(segment) is not null);

        // Measured 16 pages a lookup in both.
        AssertDoesNotGrowWithTheCatalogue(small, large, ceiling: 20);
    }

    /// <summary>
    /// The pages each catalogue's lookups ask for, on average, over probes
    /// <paramref name="probes"/> draws for a catalogue of the given number
    /// of files. Every probe must answer as <paramref name="lookup"/> expects.
    /// </summary>
    private static (double Small, double Large) PagesPerLookup<T>(Func<int, T[]> probes, Func<Catalogue, T, bool> lookup)
    {
        return (Measure(Small, Files), Measure(Large, Files * Growth));

        double Measure(string path, int files)
        {
            using var catalogue = Catalogue.Open(path, CatalogueSeeding.Repository);
            var drawn = probes(files);
            var before = catalogue.PagesTouched();
            Assert.IsTrue(drawn.All(probe => lookup(catalogue, probe)), "every probe answers as expected");
            return (catalogue.PagesTouched() - before) / (double)drawn.Length;
        }
    }

    /// <summary><see cref="Probes"/> probes, spread evenly over <paramref name="count"/> seeds.</summary>
    private static T[] Probe<T>(int count, Func<int, T> of) =>
        [.. Enumerable.Range(0, Probes).Select(probe => of((int)((long)probe * (count / Probes) % count)))];

    private static void AssertDoesNotGrowWithTheCatalogue(double small, double large, int ceiling)
    {
        // A scan would ask for about Growth times the pages. A B-tree a level
        // deeper asks for one more page per search, and a lookup makes a few.
        Assert.IsGreaterThan(0, small, "the count sees the lookups");
        Assert.IsLessThan(small * 1.5, large, $"pages per lookup: {small:F1} at {Files} files, {large:F1} at {Files * Growth}");
        Assert.IsLessThan(ceiling, large, $"pages per lookup at {Files * Growth} files");
    }
}
