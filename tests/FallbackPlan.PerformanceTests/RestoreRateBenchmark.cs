using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// The rate a whole snapshot of many small files restores at: a tree of
/// 8 000-byte files published as one snapshot through a catalogue, planned
/// from that catalogue and restored through the restore executor, as a
/// person's restore of a folder is, reading each record from where the
/// catalogue says it is, as the service's restore does. Reports the
/// restore's elapsed time, files a second, the processor time it took
/// beside the elapsed, which says how much of it ran on more than one core,
/// and how often and for how long it asked the catalogue where a record is.
/// Of the publish, it reports the processor time beside the elapsed too, and
/// how much of the elapsed went to the publication's last step, projecting
/// what was published into the live catalogue, as the engine times it.
/// </summary>
/// <remarks>
/// Not a BenchmarkDotNet case: the setup is a published repository and the
/// figure wanted is one end-to-end pass. Run with <c>dotnet run -c Release
/// -- restore-rate [files] [format] [concurrency] [parts|no-parts]</c>; the
/// format defaults to the one this build creates, and the concurrency to the
/// policy's default. A restore assembles each file in a part kept in a folder
/// of the run's, as the service and direct mode do (ADR-0129, ADR-0135);
/// <c>no-parts</c> restores as no product does, assembling each file in the
/// engine's own spool instead, which is what this measured before.
/// The publish reads small files several at a time up to the concurrency
/// (ADR-0229), and at 1 one at a time. No requirement states a restore rate for small files; this
/// measures what a format's per-record work costs a restore, as
/// <see cref="RebuildRateBenchmark"/> measured what it costs a publish.
/// Everything it writes is under the system's temporary folder. Where that
/// is a disk that holds back a burst of small writes, runs drift slower one
/// after another and the disk is what is measured; point TMPDIR at memory
/// to see the restore's own work.
/// </remarks>
public static class RestoreRateBenchmark
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0x11, 16).ToArray();

    /// <summary>
    /// Publishes <paramref name="files"/> small files at <paramref name="formatVersion"/>
    /// and <paramref name="concurrency"/>, and times their restore.
    /// </summary>
    public static async Task<int> RunAsync(int files, ushort formatVersion, int concurrency, bool parts = true)
    {
        var root = Path.Combine(Path.GetTempPath(), "fbp-bench-restore", Guid.NewGuid().ToString("n"));
        var source = Path.Combine(root, "source");
        var store = Path.Combine(root, "store");
        var spool = Path.Combine(root, "spool");
        var output = Path.Combine(root, "output");
        var partsDirectory = Path.Combine(root, "parts");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(store);
        Directory.CreateDirectory(spool);

        try
        {
            var random = new Random(11);
            for (var index = 0; index < files; index++)
            {
                var content = new byte[8_000];
                random.NextBytes(content);
                var full = Path.Combine(source, $"dir-{index / 64:D4}", $"file-{index:D6}.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllBytesAsync(full, content);
            }

            var objectStore = new LocalFileSystemObjectStore(store);
            using var authority = TestAuthority.Create();
            using var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
            using var catalogue = Catalogue.Open(Path.Combine(spool, "published.db"), Repo);
            var orchestrator = new PublicationOrchestrator(
                CapturePolicyFor(concurrency), Repo, Writer, KeyGeneration.Zero, keys, authority.Credential, objectStore,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool,
                formatVersion,
                catalogue: catalogue);

            // The engine's own timing of step 9, which runs after the walk
            // and is not spread across the concurrency setting.
            var projection = 0d;
            using var projectionListener = new MeterListener();
            projectionListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == EngineDiagnostics.Name &&
                    instrument.Name == "fallbackplan.catalogue.projection_duration")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            projectionListener.SetMeasurementEventCallback<double>((_, seconds, _, _) => projection += seconds);
            projectionListener.Start();

            var publishProcessorBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var publish = Stopwatch.StartNew();
            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = new LocalFileSystemSource(),
                    Roots = [new ScanRoot(source)],
                    DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                    SnapshotId = SnapshotId,
                    NowUnixMilliseconds = 1_722_600_000_000,
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "fallbackplan-bench/1.0",
                },
                CancellationToken.None);
            publish.Stop();
            var publishProcessor = Process.GetCurrentProcess().TotalProcessorTime - publishProcessorBefore;

            var target = RestoreTargetProfile.ForLocalPlatform();
            var plan = RestorePlanner.Plan(catalogue, SnapshotId, string.Empty, target);

            // As the service's restore reads: from where the catalogue says
            // each record is, coalesced and read ahead, with no blob loaded
            // through its footer unless a record read from there fails.
            using var reader = new RepositoryReader(Repo, keys, objectStore, authority);
            // Timed, because where each record is comes from a catalogue
            // query and a restore asks it more than once a record.
            var resolveTicks = 0L;
            var resolves = 0L;
            reader.UseLocationSource(objectId =>
            {
                var asked = Stopwatch.GetTimestamp();
                try
                {
                    return catalogue.ResolveLocation(objectId);
                }
                finally
                {
                    Interlocked.Add(ref resolveTicks, Stopwatch.GetTimestamp() - asked);
                    Interlocked.Increment(ref resolves);
                }
            });

            var processorBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var restore = Stopwatch.StartNew();
            var receipt = await new RestoreExecutor(reader, target).ExecuteAsync(
                plan,
                output,
                new RestoreExecutionOptions
                {
                    DestinationMode = RestoreDestinationMode.InPlace,
                    RunId = "restore-rate",
                    NowUnixMilliseconds = 1_722_700_000_000,
                    PartsDirectory = parts ? partsDirectory : null,
                },
                CancellationToken.None);
            restore.Stop();
            var processor = Process.GetCurrentProcess().TotalProcessorTime - processorBefore;

            var restored = receipt.Items.Count(item => item.Outcome == "restored");
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Restore rate — {files:N0} files of 8 000 bytes at format {formatVersion}, published at concurrency {concurrency} in {publish.Elapsed.TotalSeconds:F1} s"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  publish            {publish.Elapsed.TotalSeconds:F2} s elapsed, {publishProcessor.TotalSeconds:F2} s processor, {publishProcessor / publish.Elapsed:F2} cores of {Environment.ProcessorCount}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  of which           {projection:F2} s projecting it into the live catalogue, {projection / publish.Elapsed.TotalSeconds:P0} of the publish"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  assembled          {(parts ? "in a part of the run's, as the service and direct mode do" : "in the engine's own spool, as no product does")}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  outcome            {receipt.Outcome}, {restored:N0} items restored, the files and their folders"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  elapsed            {restore.Elapsed.TotalSeconds:F2} s"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  processor          {processor.TotalSeconds:F2} s"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  files/s            {files / restore.Elapsed.TotalSeconds:N0}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  per file           {restore.Elapsed.TotalMicroseconds / files:F0} µs"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  reads              {reader.PrefetchedRuns:N0} coalesced, {reader.PrefetchedBytes / (1024.0 * 1024):N0} MiB, {reader.LocationFallbacks:N0} through a footer"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  locations          {resolves:N0} asked of the catalogue in {Stopwatch.GetElapsedTime(0, resolveTicks).TotalSeconds:F2} s"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  record keys        {reader.RecordKeysAnsweredAhead:N0} opened ahead of their reads"));

            return receipt.Outcome == RestoreOutcome.Complete && restored >= files ? 0 : 1;
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static CapturePolicy CapturePolicyFor(int concurrency) =>
        CapturePolicy.Default with
        {
            DedupTrustDomain = DedupTrustDomain.Device,
            Concurrency = concurrency,
        };
}
