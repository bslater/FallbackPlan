using System.Globalization;
using System.Numerics;
using FallbackPlan.Domain;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// Q10's padding options modelled: what each scheme adds to a store's bytes,
/// and what a record's stored length still tells a store once it is padded.
/// Run with <c>dotnet run -c Release -- padding-model</c>.
/// </summary>
/// <remarks>
/// <para>
/// From format 9 a record's stored length is all a store reads of its size
/// (ADR-0223): the compressed size of a record that compressed, and the
/// plaintext length of one stored uncompressed. The model takes every record
/// as stored uncompressed, the case in which that length is exact; a record
/// that compressed is a shorter length put through the same function.
/// </para>
/// <para>
/// The first half needs no corpus: for each band of lengths, how many stored
/// lengths a scheme leaves and what it adds, each length weighted as if
/// lengths were spread evenly over their logarithm within the band. The
/// second takes scale M's million files, cut into the default 1 MiB
/// <c>fixed-v1</c> segments, and counts how many files share what a store
/// sees of each: its record count and its last record's stored length.
/// Every other record is a full segment, and stored uncompressed it is the
/// same length as every other full segment, so it needs no padding.
/// </para>
/// <para>
/// The corpus's shape is an assumption. File sizes are log-normal with the
/// mean scale M states, 5 TB over a million files; the median, which nothing
/// in the requirements pins, is run at three values. A store is taken to know
/// which records are one file's, which consecutive writing makes likely.
/// </para>
/// </remarks>
public static class PaddingModelBenchmark
{
    private const int Files = 1_000_000;
    private const double MeanFileBytes = 5e12 / Files;

    private static readonly long SegmentBytes = SegmentSize.Default.Bytes;

    private static readonly (string Name, Func<long, long> Pad)[] Schemes =
    [
        ("none", length => length),
        ("power of two", length => (long)BitOperations.RoundUpToPowerOf2((ulong)length)),
        ("Padmé", Padme),
        ("4 KiB granule", length => RoundUp(length, 4 * 1024)),
        ("64 KiB granule", length => RoundUp(length, 64 * 1024)),
        ("segment size", length => RoundUp(length, SegmentBytes)),
    ];

    private static readonly (string Name, long From, long To)[] Bands =
    [
        ("1 B – 1 KiB", 1, 1024),
        ("1 – 4 KiB", 1024, 4 * 1024),
        ("4 – 16 KiB", 4 * 1024, 16 * 1024),
        ("16 – 64 KiB", 16 * 1024, 64 * 1024),
        ("64 – 256 KiB", 64 * 1024, 256 * 1024),
        ("256 KiB – 1 MiB", 256 * 1024, 1024 * 1024),
    ];

    public static int Run()
    {
        Console.WriteLine("Padding model — Q10: what each scheme adds, and what a stored length still tells a store");
        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Segment size {SegmentBytes:N0} B (fixed-v1 default); every record taken as stored uncompressed."));
        Console.WriteLine();

        WriteBands();
        WriteFullSegment();

        var corpus = 0;
        foreach (var medianBytes in new long[] { 4 * 1024, 16 * 1024, 64 * 1024 })
        {
            WriteCorpus(medianBytes, seed: 20261204 + corpus++);
        }

        return 0;
    }

    /// <summary>
    /// Padmé (Nikitin et al., PETS 2019): keep a length's top
    /// ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits and round the rest up, so a length leaks
    /// O(log log L) bits for at most 12 % more.
    /// </summary>
    internal static long Padme(long length)
    {
        if (length <= 2)
        {
            return length;
        }

        var exponent = BitOperations.Log2((ulong)length);
        var kept = BitOperations.Log2((ulong)exponent) + 1;
        var mask = (1L << (exponent - kept)) - 1;
        return (length + mask) & ~mask;
    }

    private static long RoundUp(long length, long granule) => (length + granule - 1) / granule * granule;

    private static void WriteBands()
    {
        Console.WriteLine("## Lengths by band (no corpus)");
        Console.WriteLine();
        Console.WriteLine("Distinct stored lengths a band's lengths are padded to (the bits a stored length can carry are log₂ of it):");
        Console.WriteLine();
        WriteBandTable((band, pad) => Distinct(band, pad).ToString("N0", CultureInfo.InvariantCulture));

        Console.WriteLine("Mean bytes added, as a share of the length, lengths spread evenly over their logarithm within the band:");
        Console.WriteLine();
        WriteBandTable((band, pad) => Percent(MeanOverhead(band, pad)));

        Console.WriteLine("Most bytes added, as a share of the length, over the band:");
        Console.WriteLine();
        WriteBandTable((band, pad) => Percent(MaximumOverhead(band, pad)));
    }

    private static void WriteBandTable(Func<(string Name, long From, long To), Func<long, long>, string> cell)
    {
        Console.WriteLine("| Length | " + string.Join(" | ", Schemes.Select(scheme => scheme.Name)) + " |");
        Console.WriteLine("|---|" + string.Concat(Schemes.Select(_ => "---:|")));
        foreach (var band in Bands)
        {
            Console.WriteLine($"| {band.Name} | " + string.Join(" | ", Schemes.Select(scheme => cell(band, scheme.Pad))) + " |");
        }

        Console.WriteLine();
    }

    private static long Distinct((string Name, long From, long To) band, Func<long, long> pad)
    {
        // Every scheme is monotonic, so a new padded length is a change from
        // the one before.
        var distinct = 0L;
        var previous = -1L;
        for (var length = band.From; length < band.To; length++)
        {
            var padded = pad(length);
            if (padded != previous)
            {
                distinct++;
                previous = padded;
            }
        }

        return distinct;
    }

    private static double MeanOverhead((string Name, long From, long To) band, Func<long, long> pad)
    {
        double weighted = 0, weights = 0;
        for (var length = band.From; length < band.To; length++)
        {
            var weight = 1.0 / length;
            weighted += weight * (pad(length) - length) / length;
            weights += weight;
        }

        return weighted / weights;
    }

    private static double MaximumOverhead((string Name, long From, long To) band, Func<long, long> pad)
    {
        var most = 0.0;
        for (var length = band.From; length < band.To; length++)
        {
            most = Math.Max(most, (double)(pad(length) - length) / length);
        }

        return most;
    }

    private static void WriteFullSegment()
    {
        Console.WriteLine("A full segment stored uncompressed is one length for every file, so it needs no padding. Any byte a padding");
        Console.WriteLine("profile's framing added to it would carry it to the next stored length above the segment size:");
        Console.WriteLine();
        Console.WriteLine("| Scheme | Next stored length above 1 MiB | Added to every full segment |");
        Console.WriteLine("|---|---:|---:|");
        foreach (var (name, pad) in Schemes.Skip(1))
        {
            var next = pad(SegmentBytes + 1);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {next:N0} B | {Percent((double)(next - SegmentBytes) / SegmentBytes)} |"));
        }

        Console.WriteLine();
    }

    private static void WriteCorpus(long medianBytes, int seed)
    {
        var mu = Math.Log(medianBytes);
        var sigma = Math.Sqrt(2 * Math.Log(MeanFileBytes / medianBytes));
        var random = new Random(seed);

        var records = new long[Files];
        var last = new long[Files];
        double totalBytes = 0;
        long oneRecord = 0;
        double oneRecordBytes = 0;
        long totalRecords = 0;
        for (var i = 0; i < Files; i++)
        {
            var size = (long)Math.Clamp(Math.Round(Math.Exp(mu + (sigma * Normal(random)))), 1, 1L << 50);
            records[i] = (size + SegmentBytes - 1) / SegmentBytes;
            last[i] = size - ((records[i] - 1) * SegmentBytes);
            totalBytes += size;
            totalRecords += records[i];
            if (records[i] == 1)
            {
                oneRecord++;
                oneRecordBytes += size;
            }
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"## Scale M's million files, median {medianBytes / 1024:N0} KiB"));
        Console.WriteLine();
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Log-normal, μ = ln {medianBytes:N0}, σ = {sigma:F2}, seed {seed}. Sampled mean {totalBytes / Files / 1e6:F2} MB a file against 5.00 MB; {(double)totalRecords / Files:F2} records a file; {(double)oneRecord / Files:P1} of files are one record."));
        Console.WriteLine();
        Console.WriteLine("| Scheme | Added a file, mean | Over scale M, each file stored once | Added to files of one record | Files alone in what a store sees | Of files of one record | Median files sharing it, one record |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");

        foreach (var (name, pad) in Schemes)
        {
            var seen = new Dictionary<(long Records, long Stored), int>();
            double added = 0, addedOneRecord = 0;
            for (var i = 0; i < Files; i++)
            {
                var stored = pad(last[i]);
                added += stored - last[i];
                if (records[i] == 1)
                {
                    addedOneRecord += stored - last[i];
                }

                var key = (records[i], stored);
                seen[key] = seen.GetValueOrDefault(key) + 1;
            }

            long alone = 0, aloneOneRecord = 0;
            var sharingOneRecord = new List<int>((int)oneRecord);
            for (var i = 0; i < Files; i++)
            {
                var sharing = seen[(records[i], pad(last[i]))];
                if (sharing == 1)
                {
                    alone++;
                }

                if (records[i] == 1)
                {
                    sharingOneRecord.Add(sharing);
                    if (sharing == 1)
                    {
                        aloneOneRecord++;
                    }
                }
            }

            sharingOneRecord.Sort();
            var median = sharingOneRecord.Count == 0 ? 0 : sharingOneRecord[sharingOneRecord.Count / 2];
            var meanAdded = added / Files;
            var atScaleM = meanAdded * Files;
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {name} | {meanAdded / 1024:N1} KiB | {atScaleM / 1e9:N0} GB, {Percent(atScaleM / 5e12)} of 5 TB | {Percent(addedOneRecord / oneRecordBytes)} | {Percent((double)alone / Files)} | {Percent((double)aloneOneRecord / oneRecord)} | {median:N0} |"));
        }

        Console.WriteLine();
    }

    private static double Normal(Random random)
    {
        // Box–Muller, one of the pair: deterministic for a seed, which is all
        // the model needs.
        var u = 1.0 - random.NextDouble();
        var v = random.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v);
    }

    private static string Percent(double share) => share switch
    {
        0 => "0 %",
        < 0.001 => share.ToString("P3", CultureInfo.InvariantCulture),
        < 10 => share.ToString("P1", CultureInfo.InvariantCulture),
        _ => share.ToString("N0", CultureInfo.InvariantCulture) + "×",
    };
}
