using System.Globalization;
using BenchmarkDotNet.Running;
using FallbackPlan.PerformanceTests;

// Two entry points (F4): `-- membound [gibibytes]` runs the non-BenchmarkDotNet
// NFR-PERF-001 proof; anything else goes to the BenchmarkDotNet switcher
// (e.g. `--filter '*' --job short`).
if (args.Length > 0 && string.Equals(args[0], "membound", StringComparison.OrdinalIgnoreCase))
{
    var gibibytes = args.Length > 1 ? long.Parse(args[1], CultureInfo.InvariantCulture) : 3;
    return await MemoryBoundProof.RunAsync(gibibytes);
}

if (args.Length > 0 && string.Equals(args[0], "dedup", StringComparison.OrdinalIgnoreCase))
{
    return await DedupCorpusBenchmark.RunAsync();
}

if (args.Length > 0 && string.Equals(args[0], "throughput", StringComparison.OrdinalIgnoreCase))
{
    // ADR-0029 section 6 step 1: measure, and attribute, before optimising.
    var mebibytes = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 64;
    return await ThroughputBenchmarks.RunAsync(mebibytes);
}

if (args.Length > 0 && string.Equals(args[0], "pathlookup", StringComparison.OrdinalIgnoreCase))
{
    return PathLookupBenchmark.Run();
}

if (args.Length > 0 && string.Equals(args[0], "catalogue-size", StringComparison.OrdinalIgnoreCase))
{
    // NFR-PERF-011: what the schema costs per file version, by plane. Not a
    // BenchmarkDotNet case — it measures a file on disk, not a call.
    var versions = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 100_000;
    return CatalogueSizeBenchmark.Run(versions);
}

if (args.Length > 0 && string.Equals(args[0], "catalogue-lookups", StringComparison.OrdinalIgnoreCase))
{
    // NFR-PERF-004 and -010: each lookup timed on its own at scale M's
    // shape, warm and with the file's pages evicted, for the p99 the
    // requirements name. Defaults to scale M itself.
    var files = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 1_000_000;
    var snapshots = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 10;
    return CatalogueLookupBenchmark.Run(files, snapshots);
}

if (args.Length > 0 && string.Equals(args[0], "forensic-first-file", StringComparison.OrdinalIgnoreCase))
{
    // NFR-PERF-015: a scan targeted at one record, timed through a store that
    // holds every request a round trip, one footer at a time and eight, and
    // scaled to scale M's data blobs.
    var dataBlobs = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 1_600;
    var roundTripMs = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 30;
    return await ForensicFirstFileBenchmark.RunAsync(dataBlobs, roundTripMs);
}

if (args.Length > 0 && string.Equals(args[0], "rebuild-rate", StringComparison.OrdinalIgnoreCase))
{
    // NFR-PERF-012: one end-to-end forensic rebuild, timed, with the reads it
    // cost beside the rate. Publishing and deleting an index plane is setup
    // far too heavy for a BenchmarkDotNet case.
    var files = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 2_000;
    var snapshots = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
    var changedPercent = args.Length <= 3 ? 0
        : string.Equals(args[3], "changing", StringComparison.OrdinalIgnoreCase) ? 100
        : args[3].StartsWith("percent=", StringComparison.OrdinalIgnoreCase) ? int.Parse(args[3]["percent=".Length..], CultureInfo.InvariantCulture)
        : 0;
    long? cacheBytes = args.Skip(4).FirstOrDefault(arg => arg.StartsWith("cache=", StringComparison.OrdinalIgnoreCase)) is { } cache
        ? long.Parse(cache["cache=".Length..], CultureInfo.InvariantCulture) * 1024 * 1024
        : null;
    return await RebuildRateBenchmark.RunAsync(files, snapshots, changedPercent, cacheBytes);
}

if (args.Length > 0 && string.Equals(args[0], "restore-rate", StringComparison.OrdinalIgnoreCase))
{
    // A whole snapshot of many small files restored, timed: what a format's
    // per-record work costs a restore. One end-to-end pass, as rebuild-rate is.
    var files = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 8_000;
    var format = args.Length > 2 ? ushort.Parse(args[2], CultureInfo.InvariantCulture) : FallbackPlan.Domain.FormatLimits.FormatVersion;
    var concurrency = args.Length > 3
        ? int.Parse(args[3], CultureInfo.InvariantCulture)
        : FallbackPlan.Domain.Configuration.CapturePolicy.DefaultConcurrency;
    var parts = !args.Skip(4).Any(arg => string.Equals(arg, "no-parts", StringComparison.OrdinalIgnoreCase));
    int? window = args.Skip(4).FirstOrDefault(arg => arg.StartsWith("window=", StringComparison.OrdinalIgnoreCase)) is { } given
        ? int.Parse(given["window=".Length..], CultureInfo.InvariantCulture)
        : null;
    return await RestoreRateBenchmark.RunAsync(files, format, concurrency, parts, window);
}

if (args.Length > 0 && string.Equals(args[0], "sync-pass", StringComparison.OrdinalIgnoreCase))
{
    // One replication pass over an archive of scale M's object count, with
    // the newest run's objects to carry: what a pass costs in listings,
    // requests, time and memory (NFR-PERF-016).
    var dataBlobs = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 80_000;
    var runs = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1_000;
    var deltaPercent = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 0.01;
    return await SyncPassBenchmark.RunAsync(dataBlobs, runs, deltaPercent);
}

if (args.Length > 0 && string.Equals(args[0], "sync-pass-local", StringComparison.OrdinalIgnoreCase))
{
    // The same passes between two local stores laid out on disk: what a
    // local store holds while it answers a pass's listings (NFR-PERF-016).
    var dataBlobs = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 80_000;
    var runs = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1_000;
    var deltaPercent = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 0.01;
    return await SyncPassBenchmark.RunAtLocalStoresAsync(dataBlobs, runs, deltaPercent);
}

if (args.Length > 0 && string.Equals(args[0], "metadata-size", StringComparison.OrdinalIgnoreCase))
{
    // Q4's encoding-size half: what canonical CBOR costs against the two
    // alternatives ADR-0003 rejected partly on size.
    return MetadataEncodingBenchmark.Run();
}

if (args.Length > 0 && string.Equals(args[0], "hash-throughput", StringComparison.OrdinalIgnoreCase))
{
    // Q6: the content hash against the alternative ADR-0004 deferred, and
    // against the stages that share its core.
    return HashThroughputBenchmark.Run();
}

if (args.Length > 0 && string.Equals(args[0], "padding-cost", StringComparison.OrdinalIgnoreCase))
{
    // ADR-0224: what format 10's padding costs the writer, format 9 against
    // format 10 on the same data, interleaved.
    var mebibytes = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 64;
    var rounds = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 5;
    return await PaddingCostBenchmark.RunAsync(mebibytes, rounds);
}

if (args.Length > 0 && string.Equals(args[0], "padding-model", StringComparison.OrdinalIgnoreCase))
{
    // Q10: what each padding scheme adds to a store's bytes, and what a
    // record's stored length still tells a store once it is padded.
    return PaddingModelBenchmark.Run();
}

BenchmarkSwitcher.FromAssembly(typeof(MemoryBoundProof).Assembly).Run(args);
return 0;
