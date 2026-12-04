using System.Diagnostics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// What format 10's padding costs the pipeline
/// ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)):
/// the same data archived at format 9 and at format 10, round after round with
/// the order alternating, timed and with every record's stored length summed.
/// Run with <c>dotnet run -c Release -- padding-cost [mebibytes] [rounds]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Three shapes, chosen for what padding does to each. Mixed data at
/// <c>fixed-v1</c> compresses, so every segment is a frame copied into place
/// behind its padding. Random data at <c>fixed-v1</c> is full segments,
/// which padding leaves as they are: the control. Random data at
/// <c>cdc-v1</c> is segments of every length that do not compress, so every
/// one is framed raw and padded: the most a byte can cost.
/// </para>
/// <para>
/// The store discards what it is given, as the throughput benchmark's does:
/// this measures the writer, not a disk. The two formats share a container
/// stamp and differ only in what the writer frames, so the difference
/// between them is padding's.
/// </para>
/// </remarks>
public static class PaddingCostBenchmark
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("1112131415161718191a1b1c1d1e1f20"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("b0b1b2b3b4b5b6b7b8b9babbbcbdbebf"));

    private static readonly ushort[] Formats = [FormatVersions.UnstatedRecordLengths, FormatVersions.PaddedRecords];

    public static async Task<int> RunAsync(int mebibytes = 64, int rounds = 5)
    {
        var mixed = new byte[mebibytes * 1024 * 1024];
        var random = new Random(42);
        random.NextBytes(mixed);
        for (var offset = 0; offset + 4096 <= mixed.Length; offset += 8192)
        {
            Array.Fill(mixed, (byte)'a', offset, 4096);
        }

        var incompressible = new byte[mebibytes * 1024 * 1024];
        new Random(43).NextBytes(incompressible);

        var baseline = CapturePolicy.Default with
        {
            DedupTrustDomain = DedupTrustDomain.Device,
            BlobWriteProfile = BlobWriteProfile.LocalDefault with
            {
                TargetSizeBytes = 8 * 1024 * 1024,
                MaximumSizeBytes = 16 * 1024 * 1024,
            },
        };
        var cdc = baseline with
        {
            SegmentationProfile = Domain.Profiles.SegmentationProfile.CdcV1,
            CdcParameters = CdcParameters.Default,
        };

        (string Name, byte[] Data, CapturePolicy Policy)[] shapes =
        [
            ("mixed, fixed-v1 1 MiB", mixed, baseline),
            ("random, fixed-v1 1 MiB", incompressible, baseline),
            ("random, cdc-v1", incompressible, cdc),
        ];

        using var keys = RepositoryKeySet.FromWriteCredential(TestAuthority.Shared.Credential);
        var spool = Path.Combine(Path.GetTempPath(), "fbp-padding-cost", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(spool);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Padding cost — format 9 against format 10, {mebibytes} MiB a shape, {rounds} rounds each, order alternating, concurrency {baseline.Concurrency}, {Environment.ProcessorCount} logical cores"));
        Console.WriteLine();
        Console.WriteLine("| Shape | Format | Median MiB/s | Slowest – fastest | Stored ÷ logical | Records |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|");

        var counter = 1UL;
        try
        {
            foreach (var (name, data, policy) in shapes)
            {
                // One untimed pass at each format: JIT and allocator warm-up
                // belong to neither.
                foreach (var format in Formats)
                {
                    (counter, _) = await ArchiveAsync(data[..(4 * 1024 * 1024)], policy, keys, spool, counter, format)
                        .ConfigureAwait(false);
                }

                var rates = Formats.ToDictionary(format => format, _ => new List<double>());
                var stored = new Dictionary<ushort, (long Bytes, int Records)>();
                for (var round = 0; round < rounds; round++)
                {
                    var order = round % 2 == 0 ? Formats : [.. Formats.Reverse()];
                    foreach (var format in order)
                    {
                        var stopwatch = Stopwatch.StartNew();
                        (counter, var result) = await ArchiveAsync(data, policy, keys, spool, counter, format)
                            .ConfigureAwait(false);
                        stopwatch.Stop();
                        rates[format].Add(mebibytes / stopwatch.Elapsed.TotalSeconds);
                        stored[format] = (
                            result.Blobs.Sum(blob => blob.RecordTable.Sum(entry => (long)entry.StoredLength)),
                            result.Blobs.Sum(blob => blob.RecordCount));
                    }
                }

                foreach (var format in Formats)
                {
                    var sorted = rates[format].Order().ToList();
                    Console.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"| {name} | {format} | {sorted[sorted.Count / 2]:F1} | {sorted[0]:F1} – {sorted[^1]:F1} | {(double)stored[format].Bytes / data.Length:F4} | {stored[format].Records:N0} |"));
                }
            }
        }
        finally
        {
            if (Directory.Exists(spool))
            {
                Directory.Delete(spool, recursive: true);
            }
        }

        return 0;
    }

    private static async Task<(ulong Counter, ArchiveResult Result)> ArchiveAsync(
        byte[] data, CapturePolicy policy, RepositoryKeySet keys, string spool, ulong counter, ushort formatVersion)
    {
        var archiver = new FileArchiver(
            policy, Repo, Writer, KeyGeneration.Zero, keys, new DiscardingObjectStore(),
            new MonotonicBlobCounterAllocator(counter), spool, formatVersion);

        using var source = new MemoryStream(data);
        var result = await archiver.ArchiveAsync(source, CancellationToken.None).ConfigureAwait(false);
        return (counter + 1_000, result);
    }
}
