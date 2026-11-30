using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// NFR-PERF-004 and NFR-PERF-010 as the requirements state them: a p99, at
/// the scale named, rather than a mean at a fraction of it. A catalogue is
/// seeded at scale <b>M</b>'s shape through <see cref="CatalogueSeeding.FillSnapshots"/>,
/// the seeding the size measurement uses, and each lookup is timed on its
/// own, so the tail is read rather than averaged away.
/// </summary>
/// <remarks>
/// <para>
/// Each operation is timed twice on a connection opened afresh, so
/// SQLite's own page cache starts empty: once with the file in the
/// operating system's page cache, as a catalogue a backup has just been
/// reading is, and once with the file's pages evicted first, so the
/// probes read what they need from disk. A catalogue at scale <b>M</b> is
/// several gigabytes, which a laptop does not keep cached between backups.
/// Eviction asks the kernel to drop the file's clean pages, which only
/// Linux is asked here; elsewhere the cold pass is reported as not run.
/// </para>
/// <para>
/// The probes are drawn at random from the whole catalogue, each path in a
/// folder the last did not ask, so none is served by its predecessor's
/// pages. That is the worst case, not a backup's: a capture asks a
/// folder's files in turn.
/// </para>
/// </remarks>
public static partial class CatalogueLookupBenchmark
{
    private const int Probes = 20_000;

    public static int Run(int files, int snapshots)
    {
        var root = Path.Combine(Path.GetTempPath(), "fbp-bench-lookups", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "catalogue.db");
        try
        {
            var seeding = Stopwatch.StartNew();
            int versions;
            using (var catalogue = Catalogue.Open(path, CatalogueSeeding.Repository))
            {
                versions = CatalogueSeeding.FillSnapshots(catalogue, files, snapshots, changedPerSnapshot: files);
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            seeding.Stop();
            var bytes = new DirectoryInfo(root).EnumerateFiles().Sum(file => file.Length);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"seeded {files:N0} files over {snapshots} snapshots, {versions:N0} versions, {bytes / 1_048_576.0:N0} MiB, in {seeding.Elapsed.TotalSeconds:N0} s"));

            var newest = CatalogueSeeding.SnapshotIdOf(snapshots - 1);
            var random = new Random(26);
            var paths = Enumerable.Range(0, Probes).Select(_ => CatalogueSeeding.PathOf(random.Next(files))).ToArray();
            var held = Enumerable.Range(0, Probes)
                .Select(_ => CatalogueSeeding.SegmentOf(random.Next(versions), random.Next(CatalogueSeeding.SegmentsPerVersionAtScaleM)))
                .ToArray();
            var absent = Enumerable.Range(0, Probes)
                .Select(probe => ObjectId.FromBytes(SHA256.HashData(BitConverter.GetBytes(9_000_000_000L + probe))))
                .ToArray();

            var failures = 0;
            foreach (var cold in new[] { false, true })
            {
                failures += Time(path, cold, "LookupPath, newest snapshot", paths,
                    (catalogue, probe) => catalogue.LookupPath(newest, probe) is not null);
                failures += Time(path, cold, "FindReuseCandidate, held", held,
                    (catalogue, probe) => catalogue.FindReuseCandidate(probe) is not null);
                failures += Time(path, cold, "FindReuseCandidate, new content", absent,
                    (catalogue, probe) => catalogue.FindReuseCandidate(probe) is null);
                failures += Time(path, cold, "ResolveLocation, held", held,
                    (catalogue, probe) => catalogue.ResolveLocation(probe) is not null);
            }

            return failures == 0 ? 0 : 1;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Times <paramref name="lookup"/> once for each probe on a fresh
    /// connection, after evicting the catalogue from the page cache when
    /// <paramref name="cold"/>, and reports the distribution.
    /// </summary>
    /// <returns>1 when a probe did not answer as expected, else 0.</returns>
    private static int Time<T>(string path, bool cold, string name, T[] probes, Func<Catalogue, T, bool> lookup)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (cold && !Evict(path))
        {
            Console.WriteLine($"{name,-34} cold: not run, this system is not asked to evict a file's pages");
            return 0;
        }

        using var catalogue = Catalogue.Open(path, CatalogueSeeding.Repository);
        var ticks = new long[probes.Length];
        var wrong = 0;
        for (var probe = 0; probe < probes.Length; probe++)
        {
            var started = Stopwatch.GetTimestamp();
            var answered = lookup(catalogue, probes[probe]);
            ticks[probe] = Stopwatch.GetTimestamp() - started;
            wrong += answered ? 0 : 1;
        }

        Array.Sort(ticks);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name,-34} {(cold ? "cold" : "warm")}: p50 {Micros(ticks, 0.50),8:N1} us  p99 {Micros(ticks, 0.99),8:N1} us  p99.9 {Micros(ticks, 0.999),8:N1} us  max {Micros(ticks, 1.0),9:N1} us  over {probes.Length:N0}{(wrong > 0 ? $", {wrong} WRONG" : string.Empty)}"));
        return wrong > 0 ? 1 : 0;
    }

    /// <summary>The <paramref name="quantile"/> of sorted <paramref name="ticks"/>, in microseconds.</summary>
    private static double Micros(long[] ticks, double quantile) =>
        ticks[Math.Max(0, (int)Math.Ceiling(ticks.Length * quantile) - 1)] * 1_000_000.0 / Stopwatch.Frequency;

    /// <summary>
    /// Asks the kernel to drop the catalogue's clean pages from its cache.
    /// Every connection is closed first, so the write-ahead log has been
    /// checkpointed into the file and removed.
    /// </summary>
    private static bool Evict(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!))
        {
            using var handle = File.OpenHandle(file);
            if (PosixFadvise((int)handle.DangerousGetHandle(), 0, 0, PosixFadviseDontNeed) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private const int PosixFadviseDontNeed = 4;

    [LibraryImport("libc", EntryPoint = "posix_fadvise")]
    private static partial int PosixFadvise(int fd, long offset, long length, int advice);
}
