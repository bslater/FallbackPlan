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
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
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
/// how often and for how long it asked the catalogue where a record is,
/// and how many key agreements the restore grant made to open the sealed
/// keys: one a record below format 12, and from it one a data blob whose
/// agreement the grant keeps (ADR-0235 Amendment 4); how many padded
/// records it copied out of their raw frames without the decoder (ADR-0224
/// Amendment 1); and how many records' shares its read ahead found, and for
/// how many it found the key held already, asking by object (ADR-0228
/// Amendment 1).
/// Of the publish, it reports the processor time beside the elapsed too, and
/// how much of the elapsed went to the publication's last step, projecting
/// what was published into the live catalogue, as the engine times it. Of
/// the walk inside it, it reports the elapsed and processor time, and the
/// records and data blobs it wrote. Of what was stored, it reports how many
/// ephemeral public keys the data records' shares carry, which is how many
/// key agreements sealed them: one a record below format 12, one a data blob
/// from it (ADR-0235). Of the publish and of the restore each, it reports
/// what the collector did: its collections, how long it paused the process,
/// and how many bytes were allocated (ADR-0235 Amendment 5).
/// </summary>
/// <remarks>
/// Not a BenchmarkDotNet case: the setup is a published repository and the
/// figure wanted is one end-to-end pass. Run with <c>dotnet run -c Release
/// -- restore-rate [files] [format] [concurrency] [parts|no-parts]
/// [window=N]</c>; the format defaults to the one this build creates, the
/// concurrency to the policy's default, and the window, how many small files
/// the restore writes at once (ADR-0230 §2), to the executor's own. A restore assembles each file in a part kept in a folder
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
    public static async Task<int> RunAsync(
        int files, ushort formatVersion, int concurrency, bool parts = true, int? window = null)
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
            var walk = new WalkClock();
            var orchestrator = new PublicationOrchestrator(
                CapturePolicyFor(concurrency), Repo, Writer, KeyGeneration.Zero, keys, authority.Credential, objectStore,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool,
                formatVersion,
                observer: walk,
                catalogue: catalogue);

            // The engine's own timing of step 9, which runs after the walk
            // and is not spread across the concurrency setting, and its counts
            // of the data blobs sealed and the records written, which come
            // from every file in flight at once.
            var projection = 0d;
            var dataBlobsSealed = 0L;
            var recordsWritten = 0L;
            using var projectionListener = new MeterListener();
            projectionListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == EngineDiagnostics.Name &&
                    instrument.Name is "fallbackplan.catalogue.projection_duration" or "fallbackplan.blob.sealed"
                        or "fallbackplan.archive.segments")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            projectionListener.SetMeasurementEventCallback<double>((_, seconds, _, _) => projection += seconds);
            projectionListener.SetMeasurementEventCallback<long>((instrument, count, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (instrument.Name == "fallbackplan.blob.sealed" && tag is { Key: "class", Value: "data" })
                    {
                        Interlocked.Add(ref dataBlobsSealed, count);
                    }
                    else if (instrument.Name == "fallbackplan.archive.segments" && tag is { Key: "reused", Value: "false" })
                    {
                        Interlocked.Add(ref recordsWritten, count);
                    }
                }
            });
            projectionListener.Start();

            var publishCollector = CollectorSpan.Start();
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
            var publishCollected = publishCollector.Stop();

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

            var restoreCollector = CollectorSpan.Start();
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
                    SmallFilesAtOnce = window,
                },
                CancellationToken.None);
            restore.Stop();
            var processor = Process.GetCurrentProcess().TotalProcessorTime - processorBefore;
            var restoreCollected = restoreCollector.Stop();

            var census = await ShareCensus.TakeAsync(keys, objectStore, authority);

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
                $"  walk               {walk.Elapsed.TotalSeconds:F2} s elapsed, {walk.Processor.TotalSeconds:F2} s processor, {walk.Processor / walk.Elapsed:F2} cores, {walk.Processor.TotalMicroseconds / files:F0} µs a file"));
            Console.WriteLine("  collector          " + publishCollected.Describe(files));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  sealed             {recordsWritten:N0} records written into {dataBlobsSealed:N0} data blobs"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  shares             {census.Describe()}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  assembled          {(parts ? "in a part of the run's, as the service and direct mode do" : "in the engine's own spool, as no product does")}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  in flight          {(window is { } given ? $"at most {given} small files at once, as given" : "as many small files at once as the executor takes")}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  outcome            {receipt.Outcome}, {restored:N0} items restored, the files and their folders"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  elapsed            {restore.Elapsed.TotalSeconds:F2} s"));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  processor          {processor.TotalSeconds:F2} s"));
            Console.WriteLine("  collector          " + restoreCollected.Describe(files));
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
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  shares ahead       {reader.RecordSharesFoundAhead:N0} found in the bytes read ahead, {reader.RecordKeysFoundHeldAhead:N0} records' keys found held by object"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  agreements         {reader.KeyAgreementsMade:N0} made by the grant to open sealed keys"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  raw frames         {reader.RawFramesCopied:N0} padded records copied out without the decoder"));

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

    /// <summary>
    /// The walk's span, as the publication's own steps mark it: from the
    /// write intent being durable to the last file in flight recorded, before
    /// the session's last data blob is sealed. The processor beside it is the
    /// whole process's, which during the walk is the walk's.
    /// </summary>
    private sealed class WalkClock : IPublicationObserver
    {
        private long _startedAt;
        private long _endedAt;
        private TimeSpan _processorAtStart;
        private TimeSpan _processorAtEnd;

        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedAt, _endedAt);

        public TimeSpan Processor => _processorAtEnd - _processorAtStart;

        public void AfterStep(PublicationStep completedStep)
        {
            if (completedStep == PublicationStep.PublishIntent)
            {
                _processorAtStart = Process.GetCurrentProcess().TotalProcessorTime;
                _startedAt = Stopwatch.GetTimestamp();
            }
            else if (completedStep == PublicationStep.ScanSource)
            {
                _endedAt = Stopwatch.GetTimestamp();
                _processorAtEnd = Process.GetCurrentProcess().TotalProcessorTime;
            }
        }
    }

    /// <summary>
    /// What the collector did between two points: its collections, counted
    /// as the runtime counts them, so a collection of generation 1 or 2 is
    /// counted at generation 0 too; how long it paused the process; and how
    /// many bytes were allocated, to within what each thread had been handed
    /// and not yet used. The whole process's, which across a publish or a
    /// restore is theirs.
    /// </summary>
    private readonly record struct CollectorSpan(
        int Generation0, int Generation1, int Generation2, TimeSpan Paused, long Allocated)
    {
        public static CollectorSpan Start() => Now();

        public CollectorSpan Stop()
        {
            var now = Now();
            return new CollectorSpan(
                now.Generation0 - Generation0,
                now.Generation1 - Generation1,
                now.Generation2 - Generation2,
                now.Paused - Paused,
                now.Allocated - Allocated);
        }

        public string Describe(int files) => string.Create(
            CultureInfo.InvariantCulture,
            $"{Generation0:N0} collections, {Generation1:N0} reaching generation 1 and {Generation2:N0} generation 2, {Paused.TotalSeconds:F2} s paused, {Allocated / (1024.0 * 1024):N0} MiB allocated, {Allocated / 1024.0 / files:F1} KiB a file");

        private static CollectorSpan Now() => new(
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            GC.GetTotalPauseDuration(),
            GC.GetTotalAllocatedBytes(precise: false));
    }

    /// <summary>
    /// The data records' sealed keys as the store holds them, read after the
    /// restore and outside every timing: how many data blobs of which stamps,
    /// how many records carry a share, and how many distinct ephemeral public
    /// keys those shares carry, which is how many key agreements sealed them.
    /// A format-2 data blob seals one key in its envelope and its records
    /// carry none.
    /// </summary>
    private sealed record ShareCensus(long Records, int Blobs, string Stamps, int EphemeralKeys)
    {
        public string Describe() => Records == 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"none: {Blobs:N0} data blobs, stamped {Stamps}, each with one key sealed in its envelope")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Records:N0} in {Blobs:N0} data blobs, stamped {Stamps}, carrying {EphemeralKeys:N0} ephemeral keys");

        public static async Task<ShareCensus> TakeAsync(
            RepositoryKeySet keys, LocalFileSystemObjectStore objectStore, RepositoryReadAuthority authority)
        {
            using var reader = new RepositoryReader(Repo, keys, objectStore, authority);
            await reader.LoadBlobsAsync(CancellationToken.None);

            var records = 0L;
            var blobs = 0;
            var stamps = new SortedSet<ushort>();
            var ephemeral = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (storeKey, _, entries) in reader.Blobs)
            {
                if (BlobStoreKeys.ClassOf(storeKey) != BlobClass.Data)
                {
                    continue;
                }

                using var opened = await objectStore.OpenReadAsync(storeKey, null, CancellationToken.None);
                using var bytes = new MemoryStream();
                await opened.Content!.CopyToAsync(bytes);
                var blob = bytes.GetBuffer().AsMemory(0, (int)bytes.Length);

                blobs++;
                var stamp = BlobEnvelope.Parse(blob.Span).FormatVersion;
                stamps.Add(stamp);
                if (!FormatVersions.SealsContentPerRecord(stamp, dataClass: true))
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    records++;
                    var share = (int)entry.PhysicalOffset + RecordHeader.Length + RecordFraming.SealedKeyOffset;
                    ephemeral.Add(Convert.ToHexString(blob.Span.Slice(share, 32)));
                }
            }

            return new ShareCensus(records, blobs, string.Join(" and ", stamps), ephemeral.Count);
        }
    }
}
