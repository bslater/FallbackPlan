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
/// restored (NFR-PERF-015): three ranged reads for each footer it opens, in
/// two round trips to an object store, since the envelope is asked for beside
/// the footer (ADR-0257), and with several footers read at once a fraction of
/// the wait. These are what
/// <c>PerformanceTests/ForensicFirstFileBenchmark</c> scales to scale M.
/// </summary>
/// <remarks>
/// <para>
/// The scan's time at scale M is the number of footers it opens, times the
/// round trips each costs, times a round trip's length, divided by how many
/// it reads at once. Each is counted here exactly: the reads by a counting store, and how
/// many are read at once by the most reads a store with a round trip holds
/// together. A count is the same on a loaded machine, which a timed wait is
/// not.
/// </para>
/// <para>
/// A backup's placement hint names the blob each data object it made is in
/// (ADR-0240), and with it the scan opens the one data footer that holds its
/// target, after one read of each part of the hint. Without it, as in a
/// repository written before the hint or one whose hints are gone, the scan
/// opens data footers in listing order until the target is located, and the
/// target here is in the last.
/// </para>
/// </remarks>
[TestClass]
public sealed class ForensicScanWaitTests : ArchiveTestHarness
{
    private const int ReadsPerFooter = 3;

    [TestMethod]
    public async Task WithItsHint_ATargetInTheLastBlobListed_OpensThatFooterAlone_AfterOneReadOfTheHint()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync(keepTheHints: true);
        using var _credential = credential;
        var target = await LastDataRecordInListingOrderAsync(store);
        var counting = new TestSupport.CountingObjectStore(store);
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "hinted.db"), Repo);

        using var rebuilder = new ForensicRebuilder(counting, Repo, credential) { FootersInFlight = 1 };
        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);

        Assert.IsTrue(report.TargetSatisfied);
        Assert.AreEqual(1, report.DataBlobsScanned);
        var hint = Assert.ContainsSingle(counting.ReadKeys.Where(key => key.StartsWith("hints/", StringComparison.Ordinal)));
        Assert.StartsWith("hints/placement/", hint, StringComparison.Ordinal);
        Assert.AreEqual(
            ReadsPerFooter * (report.MetadataBlobsScanned + report.DataBlobsScanned) + 1,
            counting.Reads,
            "three reads for each footer and one for the hint's one part");
    }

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
    public async Task AScanEightWide_HoldsEightReadsAtOnce_ThroughAStoreWithARoundTrip_AndOneWideOne()
    {
        var (store, credential) = await PublishWithoutTheIndexAsync();
        using var _credential = credential;
        var target = await LastDataRecordInListingOrderAsync(store);

        // The scan starts a footer's first read as it lists the blob, so the
        // eight it starts are all held long before the first is let go, and
        // each then holds its footer and envelope together (ADR-0257).
        var one = new LatentObjectStore(store, TimeSpan.FromMilliseconds(5));
        await ScanAsync(one, credential, target, width: 1, "one");
        var eight = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        await ScanAsync(eight, credential, target, width: 8, "eight");

        Assert.AreEqual(2, one.PeakReadsHeld, "a scan one wide reads one footer at a time, with its envelope");
        Assert.AreEqual(16, eight.PeakReadsHeld, "a scan eight wide reads eight footers at once, each with its envelope");
    }

    private async Task ScanAsync(
        LatentObjectStore store, RepositoryWriteCredential credential, ObjectId target, int width, string name)
    {
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);
        using var rebuilder = new ForensicRebuilder(store, Repo, credential) { FootersInFlight = width };
        var report = await rebuilder.RebuildAsync(
            catalogue, new ForensicTarget.Objects(new HashSet<ObjectId> { target }), CancellationToken.None);
        Assert.IsTrue(report.TargetSatisfied);
    }

    /// <summary>
    /// A 3 MiB file of incompressible bytes, which small blobs cut into about
    /// a dozen data blobs, with every index object deleted, and the placement
    /// hint too unless <paramref name="keepTheHints"/>.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, RepositoryWriteCredential Credential)> PublishWithoutTheIndexAsync(
        bool keepTheHints = false)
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

        if (!keepTheHints)
        {
            Directory.Delete(Path.Combine(StoreRoot, "hints", "placement"), recursive: true);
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
