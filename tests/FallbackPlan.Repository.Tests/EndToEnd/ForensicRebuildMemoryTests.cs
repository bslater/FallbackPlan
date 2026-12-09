using System.Globalization;
using System.Runtime.CompilerServices;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a forensic rebuild holds in memory does not grow with the objects it
/// locates, nor its walk with the files a snapshot holds (NFR-PERF-001,
/// NFR-PERF-012). It keeps where each metadata record is, and which objects
/// the walk needs and the scan has not yet located, on disk beside the
/// catalogue, and its walk records each folder as it finishes it, so a
/// repository of any size rebuilds in the memory a small one does.
/// </summary>
/// <remarks>
/// <para>
/// A rebuild kept both in memory: a map from every object its footers named
/// to the blob holding it, and a set of every object the walk needed. At
/// scale M that is some sixty million entries, several gigabytes, and each
/// data footer applied walked the whole map again to strike off what it had
/// located.
/// </para>
/// <para>
/// The measurement is the process's live set after a full compacting
/// collection, taken as the scan reads each data footer, in a second rebuild
/// of the same repository, and compared across two sizes of it. One footer
/// is read at a time, so the footers in flight do not grow with the
/// repository either. It runs alone because the live set is the process's.
/// </para>
/// </remarks>
[TestClass]
[DoNotParallelize] // Reads the process's live set, which a test running beside it would move.
public sealed class ForensicRebuildMemoryTests : ArchiveTestHarness
{
    /// <summary>
    /// Blobs small enough that both sizes of repository read many full data
    /// footers, so the footer being applied as a reading is taken is alike in
    /// both and not a part of the difference.
    /// </summary>
    private static CapturePolicy ManyBlobsPolicy { get; } = SmallBlobPolicy with
    {
        BlobWriteProfile = SmallBlobPolicy.BlobWriteProfile with { TargetSizeBytes = 32 * 1024 },
    };

    [TestMethod]
    public async Task FiveTimesTheFiles_HoldNoMoreThanAFewBytesAFileMore()
    {
        // Each object located was held at around a hundred bytes, and a file
        // is at least two: its manifest and its content. What is left is the
        // instrument's spread.
        var (perFile, readings) = await PerFileMoreAsync("", Sampled.DataFooters);
        Assert.IsLessThan(48.0, perFile, $"2 000 files and 10 000 read, in KiB live: {readings}.");
    }

    [TestMethod]
    public async Task FiveTimesTheFilesInOneSnapshot_WalkHoldingNoMoreThanAFewBytesAFileMore()
    {
        // A walk that held each folder's entries until the snapshot's end
        // would hold every file's name and version, about a hundred bytes
        // each. One that records each folder as it finishes it holds one
        // folder's, a hundred files here at either size.
        var (perFile, readings) = await PerFileMoreAsync("-walk", Sampled.Walk);
        Assert.IsLessThan(48.0, perFile, $"walking 2 000 files and 10 000 read, in KiB live: {readings}.");
    }

    /// <summary>
    /// The bytes a file more that the larger repository's rebuild holds than
    /// the smaller's: the median of three measurements, each of both sizes,
    /// stopping once two of them fall on the same side of the bound the tests
    /// hold it to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reading is the whole process's live set at one moment, so it carries
    /// what else the process holds then, which differs from run to run: one
    /// build measured six times on one machine read from 20 to 40 bytes a
    /// file more, and once on a CI runner 50. A cost the rebuild holds for
    /// each file is in every measurement, so one reading off the run of the
    /// others does not decide the median.
    /// </para>
    /// <para>
    /// Not the least of them: the measurements share a process, and a
    /// rebuild that leaked what it located would leave it in a collection
    /// whose capacity grows by doubling, so a later measurement of the
    /// smaller size can start where an earlier one grew it to and read
    /// little more at the larger. The first two still read the leak, and
    /// carry the median.
    /// </para>
    /// </remarks>
    private async Task<(double PerFile, string Readings)> PerFileMoreAsync(string suffix, Sampled sampled)
    {
        const double Bound = 48.0;
        var perFiles = new List<double>();
        var readings = new List<string>();
        for (var measurement = 1;
            measurement <= 3 && perFiles.Count(perFile => perFile < Bound) < 2 && perFiles.Count(perFile => perFile >= Bound) < 2;
            measurement++)
        {
            var small = await PeakLiveSetAsync(
                string.Create(CultureInfo.InvariantCulture, $"small{suffix}-{measurement}"), files: 2_000, sampled);
            var large = await PeakLiveSetAsync(
                string.Create(CultureInfo.InvariantCulture, $"large{suffix}-{measurement}"), files: 10_000, sampled);
            var perFile = (large - small) / 8_000.0;
            perFiles.Add(perFile);
            readings.Add(string.Create(
                CultureInfo.InvariantCulture, $"{small / 1024.0:f0} and {large / 1024.0:f0}, {perFile:f0} B a file more"));
        }

        // Two on one side of the bound put the median of three there, and
        // the nearer of the two to the bound stands for it.
        var median = perFiles.Count == 3
            ? perFiles.Order().ElementAt(1)
            : perFiles.TrueForAll(perFile => perFile < Bound) ? perFiles.Max() : perFiles.Min();
        return (median, string.Join("; ", readings));
    }

    /// <summary>Where in a rebuild the live set is read.</summary>
    private enum Sampled
    {
        /// <summary>At each data footer the scan reads.</summary>
        DataFooters,

        /// <summary>
        /// At every tenth read the walk makes of a metadata blob: a few a
        /// folder, as it reads a folder's manifests together (ADR-0210).
        /// </summary>
        Walk,
    }

    /// <summary>
    /// Rebuilds a repository of <paramref name="files"/> small files with every
    /// index object deleted, twice; answers the most the process held live
    /// where <paramref name="sampled"/> says, in the second rebuild.
    /// </summary>
    /// <remarks>
    /// The reading is not taken net of one before the rebuild. The buffers a
    /// rebuild returns to the shared pool as it ends are live then, and are
    /// let go at the next full collection, so a reading before a rebuild
    /// counts what the one before it left. The first rebuild leaves the pool
    /// as the second will, and two readings at the same point of the same
    /// work differ by what the work itself holds.
    /// </remarks>
    private async Task<long> PeakLiveSetAsync(string name, int files, Sampled sampled)
    {
        using var credential = CreateCredential();
        var store = await PublishWithoutTheIndexAsync(name, files, credential);

        var peak = 0L;
        foreach (var pass in new[] { "first", "second" })
        {
            using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + "-" + pass + ".db"), Repo);
            var sampling = new LiveSetSampler(store, sampled);
            using var rebuilder = new ForensicRebuilder(sampling, Repo, credential) { FootersInFlight = 1 };
            var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            Assert.IsTrue(report.TargetSatisfied);
            Assert.IsGreaterThan(0, sampling.Samples, "nothing was read where the live set is sampled");
            peak = sampling.Peak;
        }

        return peak;
    }

    /// <summary>
    /// Publishes <paramref name="files"/> small files in folders of a hundred,
    /// then deletes every index object. Everything the publication held is
    /// let go of when this returns.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishWithoutTheIndexAsync(string name, int files, RepositoryWriteCredential credential)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(SpoolDirectory, name + "-store"));
        using var keys = CreateKeys();

        var source = new FakeFileSystemSource();
        for (var file = 0; file < files; file++)
        {
            source.AddFile(
                string.Create(CultureInfo.InvariantCulture, $"d{file / 100:D3}/f{file:D5}.bin"),
                BitConverter.GetBytes((long)file).Concat(BitConverter.GetBytes((long)files)).ToArray());
        }

        var orchestrator = new PublicationOrchestrator(
            ManyBlobsPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, name + "-sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);
        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x44, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-memory-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(SpoolDirectory, name + "-store", "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return store;
    }

    /// <summary>
    /// The process's live set: what a full, blocking, compacting collection
    /// keeps, once whatever waits on a finalizer has been let go.
    /// </summary>
    private static long LiveSet()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        return GC.GetGCMemoryInfo(GCKind.FullBlocking).PromotedBytes;
    }

    /// <summary>
    /// Passes everything through, and where <paramref name="sampled"/> says
    /// takes the process's live set after a full collection, keeping the
    /// largest. The walk is what reads metadata blobs between the listing of
    /// snapshots and the listing of data blobs.
    /// </summary>
    private sealed class LiveSetSampler(IObjectStore inner, Sampled sampled) : IObjectStore
    {
        private bool _walking;
        private int _walkReads;

        public long Peak { get; private set; }

        public int Samples { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            var sample = sampled switch
            {
                Sampled.DataFooters => key.Value.StartsWith("blobs/data/", StringComparison.Ordinal),
                _ => _walking && key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal) && ++_walkReads % 10 == 0,
            };

            if (sample)
            {
                Samples++;
                Peak = Math.Max(Peak, LiveSet());
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix, ListOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _walking = prefix.Value switch
            {
                "snapshots/" => true,
                "blobs/data/" => false,
                _ => _walking,
            };

            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
