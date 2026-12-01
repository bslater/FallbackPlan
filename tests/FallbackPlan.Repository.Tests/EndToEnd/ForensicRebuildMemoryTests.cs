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
/// locates (NFR-PERF-001, NFR-PERF-012). It keeps where each metadata record
/// is, and which objects the walk needs and the scan has not yet located, on
/// disk beside the catalogue, so a repository of any size rebuilds in the
/// memory a small one does.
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
        var small = await PeakLiveSetAsync("small", files: 2_000);
        var large = await PeakLiveSetAsync("large", files: 10_000);

        // Each object located was held at around a hundred bytes, and a file
        // is at least two: its manifest and its content. What is left is the
        // instrument's spread.
        var perFile = (large - small) / 8_000.0;
        Assert.IsLessThan(
            48.0,
            perFile,
            string.Create(CultureInfo.InvariantCulture, $"2 000 files read {small / 1024.0:f0} KiB live, 10 000 read {large / 1024.0:f0} KiB: {perFile:f0} B a file more."));
    }

    /// <summary>
    /// Rebuilds a repository of <paramref name="files"/> small files with every
    /// index object deleted, twice; answers the most the process held live as
    /// the second rebuild read its data footers.
    /// </summary>
    /// <remarks>
    /// The reading is not taken net of one before the rebuild. The buffers a
    /// rebuild returns to the shared pool as it ends are live then, and are
    /// let go at the next full collection, so a reading before a rebuild
    /// counts what the one before it left. The first rebuild leaves the pool
    /// as the second will, and two readings at the same point of the same
    /// work differ by what the work itself holds.
    /// </remarks>
    private async Task<long> PeakLiveSetAsync(string name, int files)
    {
        using var credential = CreateCredential();
        var store = await PublishWithoutTheIndexAsync(name, files, credential);

        var peak = 0L;
        foreach (var pass in new[] { "first", "second" })
        {
            using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + "-" + pass + ".db"), Repo);
            var sampling = new LiveSetAtDataFooters(store);
            using var rebuilder = new ForensicRebuilder(sampling, Repo, credential) { FootersInFlight = 1 };
            var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            Assert.IsTrue(report.TargetSatisfied);
            Assert.IsGreaterThan(0, sampling.Samples, "the scan read no data footer");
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
    /// Passes everything through, and at each read of a data blob takes the
    /// process's live set after a full collection, keeping the largest.
    /// </summary>
    private sealed class LiveSetAtDataFooters(IObjectStore inner) : IObjectStore
    {
        public long Peak { get; private set; }

        public int Samples { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (key.Value.StartsWith("blobs/data/", StringComparison.Ordinal))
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
            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
