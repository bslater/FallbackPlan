using System.Diagnostics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// NFR-PERF-015, the time to the first restored file once every index object
/// is lost, through a store with a round trip. A repository of many small
/// data blobs is published and its index plane deleted, and a scan targeted
/// at one record is timed through <see cref="LatentObjectStore"/>, one
/// footer at a time and eight at a time, for a record in the middle data
/// blob the store lists and one in the last: first with the backup's
/// placement hint, then with the hint deleted.
/// </summary>
/// <remarks>
/// <para>
/// A targeted scan opens every metadata footer, three ranged reads each
/// (<c>Repository.Tests/ForensicScanWaitTests</c>). With the placement hint
/// it then reads each of the hint's parts whole and opens the data footers
/// the hint names for its target, wherever the store lists them (ADR-0240).
/// Without it, it opens data footers in listing order until its target is
/// located, so its time grows with the number of blobs listed before the
/// target, and the time at scale M is this run's time scaled by scale M's
/// data blobs over this run's. That holds while a round trip dominates a
/// footer's cost. A footer at scale M holds more records than these, about
/// 128 to a 128 MiB blob, so its bytes take longer to arrive than the round
/// trip alone. The scaling leaves that out, and says so. A hinted scan's time
/// does not grow with the data blobs, and is not scaled.
/// </para>
/// <para>
/// Run with <c>dotnet run -c Release -- forensic-first-file [data-blobs]
/// [round-trip-ms]</c>.
/// </para>
/// </remarks>
public static class ForensicFirstFileBenchmark
{
    /// <summary>Scale M's data blobs at the default 128 MiB blob (phase-0 §6).</summary>
    private const int DataBlobsAtScaleM = 24_000;

    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    public static async Task<int> RunAsync(int dataBlobs, int roundTripMs)
    {
        var root = Path.Combine(Path.GetTempPath(), "fbp-bench-first-file", Guid.NewGuid().ToString("n"));
        var source = Path.Combine(root, "source");
        var storePath = Path.Combine(root, "store");
        var spool = Path.Combine(root, "spool");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(storePath);
        Directory.CreateDirectory(spool);

        try
        {
            // Four segments of 64 KiB to a 256 KiB blob: a file of 4 MiB
            // fills sixteen of them.
            var random = new Random(15);
            var content = new byte[4 * 1024 * 1024];
            for (var file = 0; file < Math.Max(1, dataBlobs / 16); file++)
            {
                random.NextBytes(content);
                await File.WriteAllBytesAsync(Path.Combine(source, $"file-{file:D5}.bin"), content);
            }

            var store = new LocalFileSystemObjectStore(storePath);
            using var authority = TestAuthority.Create();
            using var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
            var orchestrator = new PublicationOrchestrator(
                Policy, Repo, Writer, KeyGeneration.Zero, keys, authority.Credential, store,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool,
                // The format this build creates, so what is rebuilt is what a backup writes.
                FormatLimits.FormatVersion);
            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = new LocalFileSystemSource(),
                    Roots = [new ScanRoot(source)],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat((byte)0x15, 16).ToArray(),
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "fallbackplan-bench/1.0",
                },
                CancellationToken.None);

            foreach (var file in Directory.EnumerateFiles(Path.Combine(storePath, "index"), "*", SearchOption.AllDirectories).ToList())
            {
                File.Delete(file);
            }

            var firstRecords = await FirstRecordOfEachDataBlobAsync(store, keys);
            var metadataBlobs = 0;
            await foreach (var _ in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
            {
                metadataBlobs++;
            }

            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"published {firstRecords.Count:N0} data blobs and {metadataBlobs:N0} metadata blobs; every request held {roundTripMs} ms"));

            var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(roundTripMs));
            var scale = DataBlobsAtScaleM / (double)firstRecords.Count;
            foreach (var hinted in new[] { true, false })
            {
                if (!hinted)
                {
                    Directory.Delete(Path.Combine(storePath, "hints", "placement"), recursive: true);
                }

                foreach (var (name, target) in new[] { ("middle", firstRecords[firstRecords.Count / 2]), ("last", firstRecords[^1]) })
                {
                    foreach (var width in new[] { 1, 8 })
                    {
                        using var catalogue = Catalogue.Open(Path.Combine(spool, $"{name}-{width}-{hinted}.db"), Repo);
                        using var rebuilder = new ForensicRebuilder(latent, Repo, authority.Credential) { FootersInFlight = width };
                        var started = Stopwatch.GetTimestamp();
                        var report = await rebuilder.RebuildAsync(
                            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);
                        var elapsed = Stopwatch.GetElapsedTime(started);
                        var atScaleM = hinted
                            ? string.Empty
                            : string.Create(CultureInfo.InvariantCulture, $"; at scale M's {DataBlobsAtScaleM:N0} data blobs about {elapsed.TotalSeconds * scale / 60,6:F1} min");
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"{(hinted ? "hinted" : "listed")}, target in the {name,-6} data blob, {width} at a time: {report.DataBlobsScanned,6:N0} data footers in {elapsed.TotalSeconds,7:F2} s{atScaleM}{(report.TargetSatisfied ? string.Empty : ", NOT SATISFIED")}"));
                        if (!report.TargetSatisfied)
                        {
                            return 1;
                        }
                    }
                }
            }

            return 0;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    private static CapturePolicy Policy { get; } = CapturePolicy.Default with
    {
        DedupTrustDomain = DedupTrustDomain.Device,
        SegmentSize = SegmentSize.Create(64 * 1024),
        BlobWriteProfile = BlobWriteProfile.LocalDefault with
        {
            TargetSizeBytes = 256 * 1024,
            MaximumSizeBytes = 512 * 1024,
        },
    };

    /// <summary>The first record of each data blob, in the order the store lists the blobs.</summary>
    private static async Task<List<ObjectId>> FirstRecordOfEachDataBlobAsync(LocalFileSystemObjectStore store, RepositoryKeySet keys)
    {
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        var records = new List<ObjectId>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            records.Add(reader.RecordTable[0].ObjectId);
        }

        return records;
    }
}
