using System.Diagnostics;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a targeted forensic scan waits for before the first file can be
/// restored (NFR-PERF-015): three ranged reads for each footer it opens, a
/// round trip each to an object store, and with several footers read at once
/// a fraction of the wait. These are what
/// <c>PerformanceTests/ForensicFirstFileBenchmark</c> scales to scale M.
/// </summary>
/// <remarks>
/// <para>
/// The scan's time at scale M is the number of footers it opens, times the
/// reads each costs, times a round trip, divided by how many it reads at
/// once. The first two are counted here exactly. The last is held only
/// loosely, because the wait is real time: a store that holds every read
/// a moment, and a scan eight wide, waits well under the time a scan one
/// wide does.
/// </para>
/// <para>
/// The second case measures real durations, so the class runs alone.
/// </para>
/// </remarks>
[DoNotParallelize]
[TestClass]
public sealed class ForensicScanWaitTests : ArchiveTestHarness
{
    private const int ReadsPerFooter = 3;

    [TestMethod]
    public async Task OpeningAFooter_IsThreeRangedReads_AndATargetedScanOpensNoneItDoesNotApply()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var target = await LastDataRecordInListingOrderAsync(store);
        var counting = new CountingObjectStore(store);
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "counted.db"), Repo);

        using var rebuilder = new ForensicRebuilder(counting, Repo, credential) { FootersInFlight = 1 };
        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.IsGreaterThan(8, report.DataBlobsScanned, "the target is in the last of a dozen data blobs");
        Assert.AreEqual(
            ReadsPerFooter * (report.MetadataBlobsScanned + report.DataBlobsScanned),
            counting.Reads,
            "the locator, the footer and the envelope, once for each blob");
    }

    [TestMethod]
    public async Task AScanEightWide_WaitsAFractionOfWhatAScanOneWideDoes_ThroughAStoreWithARoundTrip()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var target = await LastDataRecordInListingOrderAsync(store);
        var latent = new LatentObjectStore(store, TimeSpan.FromMilliseconds(20));

        var one = await TimeAsync(latent, credential, target, width: 1, "one");
        var eight = await TimeAsync(latent, credential, target, width: 8, "eight");

        // One wide is about fifteen footers of three round trips each, some
        // 900 ms; eight wide, about a quarter of that.
        Assert.IsLessThan(one.TotalMilliseconds * 0.6, eight.TotalMilliseconds, $"one wide {one.TotalMilliseconds:F0} ms, eight wide {eight.TotalMilliseconds:F0} ms");
    }

    private async Task<TimeSpan> TimeAsync(
        LatentObjectStore store, RepositoryWriteCredential credential, ObjectId target, int width, string name)
    {
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = width };
        var started = Stopwatch.GetTimestamp();
        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);
        var elapsed = Stopwatch.GetElapsedTime(started);
        Assert.IsTrue(report.TargetSatisfied);
        return elapsed;
    }

    /// <summary>
    /// A 3 MiB file of incompressible bytes, which small blobs cut into about
    /// a dozen data blobs, with every index object deleted.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync()
    {
        var bytes = new byte[3 * 1024 * 1024];
        new Random(20261202).NextBytes(bytes);
        var source = new FakeFileSystemSource();
        source.AddFile("big.bin", bytes);

        var store = CreateStore();
        using var keys = CreateKeys();
        var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        await orchestrator.PublishAsync(
            new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0x5D, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-wait-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return (store, credential);
    }

    /// <summary>A record of the last data blob the scan lists: the target a scan reaches last.</summary>
    private static async Task<ObjectId> LastDataRecordInListingOrderAsync(LocalFileSystemObjectStore store)
    {
        using var keys = CreateKeys();
        using var deriver = new ObjectIdDeriver(keys.ContentIdKey);
        ObjectId? last = null;
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/data/"), ListOptions.Default, CancellationToken.None))
        {
            using var reader = await BlobReader.OpenAsync(
                store, entry.Key, entry.Length, Repo, keys.DeriveClassKey, deriver, CancellationToken.None);
            last = reader.RecordTable[0].ObjectId;
        }

        return last ?? throw new InvalidOperationException("no data blob was listed");
    }
}
