using System.Globalization;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// NFR-PERF-011 catalogue bytes per file version, at the shape reference
/// scale <b>M</b> itself states: 10 M file versions against 50 M segment
/// references, so five references per version, each named by one path in
/// one snapshot. Seeded by <see cref="CatalogueSeeding"/> through the
/// catalogue's own recording calls, so the number is the schema's and not
/// a model's. Figures land in docs/phase-0-benchmarks.md.
/// </summary>
/// <remarks>
/// The total is reported per plane as well as whole, because a total on
/// its own says a budget is missed without saying where the bytes are —
/// and where they are decides what could be done about it.
/// </remarks>
public static class CatalogueSizeBenchmark
{
    /// <summary>
    /// The requirement's target, for the report to state alongside what it
    /// measured: what this schema costs at scale M's own shape, as Q26
    /// restated it, where it was first 400 B/version.
    /// </summary>
    private const int BudgetBytesPerVersion = 900;

    /// <summary>What one file version costs, whole and by plane.</summary>
    public static int Run(int versions)
    {
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Catalogue size (NFR-PERF-011) — {versions:N0} file versions, "
            + $"{CatalogueSeeding.SegmentsPerVersionAtScaleM} segment references each"));
        Console.WriteLine();
        Console.WriteLine("| Planes held | Bytes | B/version |");
        Console.WriteLine("|---|---:|---:|");

        Report("`file_versions` and its identity index", versions, CataloguePlanes.FileVersions);
        Report("`folder_entries`", versions, CataloguePlanes.TreeEntries);
        Report("`object_locations`", versions, CataloguePlanes.Locations);
        Report("`version_contents`", versions, CataloguePlanes.Contents);
        Report("**all four, scale M's shape**", versions, CataloguePlanes.All);
        Report("**the floor — no segments at all**", versions, CataloguePlanes.All, segmentsPerVersion: 0);

        // The shape above names each version by one path in one snapshot,
        // which is a set whose every file changes in every snapshot. A set
        // holds every file in every snapshot it keeps, so where fewer change
        // it takes more snapshots to reach scale M's ten versions per file,
        // and each pays for the folders it changed (ADR-0151).
        Console.WriteLine();
        Console.WriteLine("With every snapshot holding every file, ten versions per file as scale M states:");
        Console.WriteLine();
        Console.WriteLine("| Files changed per snapshot | Snapshots | Snapshots holding each version | B/version |");
        Console.WriteLine("|---|---:|---:|---:|");
        var files = Math.Max(1, versions / 10);
        foreach (var percent in (int[])[100, 10, 1])
        {
            var changed = Math.Max(1, files * percent / 100);
            var snapshots = 1 + (9 * files / changed);
            var (bytes, held) = CatalogueSeeding.MeasureSnapshotBytes(files, snapshots, changed);
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {percent}% | {snapshots:N0} | {(double)files * snapshots / held:F1} | {bytes / (double)held:F0} |"));
        }

        Console.WriteLine();
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Budget: {BudgetBytesPerVersion} B/version at scale M — 10 M versions in 9 GB, 100 M in 90 GB."));
        return 0;
    }

    private static void Report(
        string label,
        int versions,
        CataloguePlanes planes,
        int segmentsPerVersion = CatalogueSeeding.SegmentsPerVersionAtScaleM)
    {
        var bytes = CatalogueSeeding.MeasureBytes(versions, segmentsPerVersion, planes);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| {label} | {bytes:N0} | {bytes / (double)versions:F0} |"));
    }
}
