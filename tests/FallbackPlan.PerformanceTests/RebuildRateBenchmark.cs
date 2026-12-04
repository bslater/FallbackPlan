using System.Diagnostics;
using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.PerformanceTests;

using Catalogue = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// NFR-PERF-012 forensic rebuild rate: a tree published, its whole index
/// plane deleted, and the repository rebuilt from recovery footers alone —
/// the E2 premise, timed. Reports blobs per second against the stated
/// >= 500 blobs/s, and beside it the ranged reads per blob and per record,
/// which is what a rate is downstream of: a scan that re-reads cannot
/// reach any rate, on any disk. On Linux it also reports what each phase
/// read and wrote, which is what the time a unit costs rises with.
/// </summary>
/// <remarks>
/// Not a BenchmarkDotNet case. It publishes a repository and deletes files
/// from it, which is setup far too heavy for an iterated micro-benchmark,
/// and the figure wanted is one end-to-end pass rather than a per-call
/// mean. Run with <c>dotnet run -c Release -- rebuild-rate [files]
/// [snapshots] [changing | percent=N] [cache=MiB]</c>: every file changed
/// before each further snapshot, or N in each hundred of them; and the page
/// cache each of the rebuild's connections is given, its default unless
/// named (ADR-0213).
/// </remarks>
public static class RebuildRateBenchmark
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    /// <summary>Publishes, deletes the index plane, and times the rebuild.</summary>
    public static async Task<int> RunAsync(int files, int snapshots = 1, int changedPercent = 0, long? pageCacheBytes = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "fbp-bench-rebuild", Guid.NewGuid().ToString("n"));
        var source = Path.Combine(root, "source");
        var store = Path.Combine(root, "store");
        var spool = Path.Combine(root, "spool");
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

            // A share of the files changed is published as the service
            // publishes, each snapshot incremental against the one before
            // through a catalogue, so a file not rewritten keeps its version
            // and its segments and a folder holding one changed file names
            // the others' versions from the snapshots that wrote them. The
            // other shapes publish each snapshot whole, as their figures in
            // phase-0 §6 were measured.
            var incremental = changedPercent is > 0 and < 100;
            using var published = incremental ? Catalogue.Open(Path.Combine(spool, "published.db"), Repo) : null;
            var orchestrator = new PublicationOrchestrator(
                CapturePolicyFor(), Repo, Writer, KeyGeneration.Zero, keys, authority.Credential, objectStore,
                new WriterSequence(new FileSequenceStateStore(Path.Combine(spool, "sequence.txt"))),
                spool,
                // The format this build creates, so what is rebuilt is what a backup writes.
                FormatLimits.FormatVersion,
                catalogue: published);

            // Each further snapshot is of the same tree, as a set whose files
            // did not change between backups leaves it; or of every file
            // rewritten, as scale M's ten versions of each file are; or of a
            // share of them rewritten, as a set changes between backups, the
            // rest left as they were so the capture keeps their versions.
            var changed = changedPercent >= 100 ? files : Math.Max(changedPercent > 0 ? 1 : 0, files * changedPercent / 100);
            var publish = Stopwatch.StartNew();
            for (var snapshot = 0; snapshot < snapshots; snapshot++)
            {
                if (changed > 0 && snapshot > 0)
                {
                    var pick = new Random(1_000 + snapshot);
                    var rewritten = changed == files
                        ? Enumerable.Range(0, files)
                        : Enumerable.Range(0, files).OrderBy(_ => pick.Next()).Take(changed).Order();
                    foreach (var index in rewritten)
                    {
                        var content = new byte[8_000];
                        random.NextBytes(content);
                        await File.WriteAllBytesAsync(Path.Combine(source, $"dir-{index / 64:D4}", $"file-{index:D6}.bin"), content);
                    }
                }

                await orchestrator.PublishAsync(
                    new SnapshotJob
                    {
                        Source = new LocalFileSystemSource(),
                        Roots = [new ScanRoot(source)],
                        DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                        BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                        SnapshotId = Enumerable.Repeat((byte)(0x11 + snapshot), 16).ToArray(),
                        PriorSnapshotId = incremental && snapshot > 0
                            ? Enumerable.Repeat((byte)(0x11 + snapshot - 1), 16).ToArray()
                            : null,
                        NowUnixMilliseconds = 1_722_600_000_000 + (ulong)snapshot,
                        DeclaredMaxDurationMs = 3_600_000,
                        ExpiryGeneration = 5,
                        ClientVersion = "fallbackplan-bench/1.0",
                    },
                    CancellationToken.None);
            }

            publish.Stop();

            // The E2 premise: every index object is gone and the footers are
            // all there is.
            foreach (var file in Directory
                .EnumerateFiles(Path.Combine(store, "index"), "*", SearchOption.AllDirectories)
                .ToList())
            {
                File.Delete(file);
            }

            var rebuild = new Stopwatch();
            var counting = new CountingObjectStore(objectStore);
            var clock = new ListingClock(counting, rebuild);
            using var rebuilder = pageCacheBytes is { } cache
                ? new ForensicRebuilder(clock, Repo, authority.Credential) { PageCacheBytes = cache }
                : new ForensicRebuilder(clock, Repo, authority.Credential);
            using var catalogue = Catalogue.Open(Path.Combine(spool, "forensic.db"), Repo);

            var ioAtStart = ProcessIo.Read();
            rebuild.Start();
            var report = await rebuilder.RebuildAsync(
                catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            rebuild.Stop();
            var ioAtEnd = ProcessIo.Read();

            var blobs = report.MetadataBlobsScanned + report.DataBlobsScanned;
            var seconds = rebuild.Elapsed.TotalSeconds;

            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Forensic rebuild rate (NFR-PERF-012) — {files:N0} files, {snapshots} snapshot(s){(changed == files ? " of every file changed" : changed > 0 ? string.Create(CultureInfo.InvariantCulture, $" of {changedPercent} % of files changed") : string.Empty)}, published in {publish.Elapsed.TotalSeconds:F1} s"));
            Console.WriteLine();
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  blobs scanned      {blobs:N0} ({report.MetadataBlobsScanned:N0} metadata, {report.DataBlobsScanned:N0} data)"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  records indexed    {report.RecordsIndexed:N0}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  page cache         {rebuilder.PageCacheBytes / (1024 * 1024):N0} MiB a connection"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"  elapsed            {seconds:F2} s"));
            if (clock.Listed("snapshots/") is { } walkStart && clock.Listed("blobs/data/") is { } dataStart)
            {
                var versions = files + ((long)changed * (snapshots - 1));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  versions           {versions:N0}"));
                var walk = dataStart - walkStart;
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  phases             metadata footers {walkStart.TotalSeconds:F2} s, walk {walk.TotalSeconds:F2} s ({walk.TotalMicroseconds / versions:F0} µs a version), data footers {(rebuild.Elapsed - dataStart).TotalSeconds:F2} s"));
                if (ioAtStart is { } start && clock.IoAt("snapshots/") is { } atWalk && clock.IoAt("blobs/data/") is { } atData && ioAtEnd is { } end)
                {
                    var walkIo = atData - atWalk;
                    Console.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  i/o by phase       metadata footers {atWalk - start}; walk {walkIo} ({walkIo.ReadBytes / 1024.0 / versions:F1} KiB read, {walkIo.WrittenBytes / 1024.0 / versions:F1} KiB written a version); data footers {end - atData}"));
                }
            }
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  records/s          {report.RecordsIndexed / Math.Max(seconds, 1e-9):N0}"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  blobs/s            {blobs / Math.Max(seconds, 1e-9):F1}  (target >= 500)"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  ranged reads       {counting.Reads:N0} ({counting.Reads / (double)Math.Max(blobs, 1):N1} per blob, "
                + $"{counting.Reads / (double)Math.Max(report.RecordsIndexed, 1):F2} per record)"));
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  prefix listings    {counting.Listings.Count} [{string.Join(", ", counting.Listings)}]"));
            Console.WriteLine();
            Console.WriteLine(
                "The blob is the wrong unit, and this run shows why: a blob holds up to 65 536 records, so");
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"blobs/s varies with how full the blobs are — {report.RecordsIndexed / (double)Math.Max(blobs, 1):N0} records per blob here."));
            Console.WriteLine(
                "The work a rebuild does is per record; records/s is the figure that carries across scales.");
            Console.WriteLine();
            Console.WriteLine(
                "scale caveat: the target is stated for local NVMe on the reference machine and a scale-M");
            Console.WriteLine(
                "repository; this is a reduced-scale pass on whatever disk it was run on.");

            return report.TargetSatisfied ? 0 : 1;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Passes everything through, and notes when each prefix was first
    /// listed: a rebuild lists the snapshots as its walk begins and the data
    /// blobs as its walk ends, so the listings divide its phases.
    /// </summary>
    private sealed class ListingClock(IObjectStore inner, Stopwatch elapsed) : IObjectStore
    {
        private readonly Dictionary<string, TimeSpan> _listed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ProcessIo> _io = new(StringComparer.Ordinal);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public TimeSpan? Listed(string prefix) => _listed.TryGetValue(prefix, out var at) ? at : null;

        public ProcessIo? IoAt(string prefix) => _io.TryGetValue(prefix, out var io) ? io : null;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            if (_listed.TryAdd(prefix.Value, elapsed.Elapsed) && ProcessIo.Read() is { } io)
            {
                _io[prefix.Value] = io;
            }

            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }

    /// <summary>
    /// What this process has read and written, by every means, as Linux
    /// counts it in <c>/proc/self/io</c>: the catalogue's and the scan's
    /// pages, their logs and checkpoints, and the store's ranged reads, which
    /// in this benchmark are local files too. Bytes and calls at the
    /// interface, whether or not the disk was touched. Elsewhere there is no
    /// such count, and nothing is reported.
    /// </summary>
    /// <param name="ReadBytes">Bytes passed to read calls (<c>rchar</c>).</param>
    /// <param name="WrittenBytes">Bytes passed to write calls (<c>wchar</c>).</param>
    /// <param name="Reads">Read calls (<c>syscr</c>).</param>
    /// <param name="Writes">Write calls (<c>syscw</c>).</param>
    private readonly record struct ProcessIo(long ReadBytes, long WrittenBytes, long Reads, long Writes)
    {
        public static ProcessIo? Read()
        {
            if (!OperatingSystem.IsLinux())
            {
                return null;
            }

            var fields = File.ReadAllLines("/proc/self/io")
                .Select(line => line.Split(':', 2))
                .ToDictionary(pair => pair[0], pair => long.Parse(pair[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);
            return new ProcessIo(fields["rchar"], fields["wchar"], fields["syscr"], fields["syscw"]);
        }

        public static ProcessIo operator -(ProcessIo later, ProcessIo earlier) => new(
            later.ReadBytes - earlier.ReadBytes,
            later.WrittenBytes - earlier.WrittenBytes,
            later.Reads - earlier.Reads,
            later.Writes - earlier.Writes);

        public override string ToString() => string.Create(
            CultureInfo.InvariantCulture,
            $"read {ReadBytes / (1024.0 * 1024):N0} MiB in {Reads:N0} calls, wrote {WrittenBytes / (1024.0 * 1024):N0} MiB in {Writes:N0}");
    }

    private static CapturePolicy CapturePolicyFor() =>
        CapturePolicy.Default with
        {
            DedupTrustDomain = DedupTrustDomain.Device,
        };
}
