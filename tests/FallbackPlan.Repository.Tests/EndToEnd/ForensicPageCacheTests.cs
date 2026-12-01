using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A forensic rebuild gives its catalogue and its scan a page cache of a
/// configured size, and gives the catalogue its own back when it ends
/// (NFR-PERF-012, NFR-PERF-001; ADR-0213). Each connection cached SQLite's
/// default of about two mebibytes of its file, while a rebuild inserts at
/// random places in tables that grow past that from the first footers.
/// </summary>
/// <remarks>
/// The size is a bound the rebuild is configured with, as the footers it
/// reads at once are, and the catalogue keeps it only for the rebuild: a
/// capture's memory is what it was. A scan resumed caches what it is given,
/// as one begun does.
/// </remarks>
[TestClass]
public sealed class ForensicPageCacheTests : ArchiveTestHarness
{
    private const long Mebibyte = 1024 * 1024;

    private static readonly byte[] SnapshotId = [.. Enumerable.Repeat((byte)0x5c, 16)];

    [TestMethod]
    public async Task ARebuild_GivesTheCatalogueAndTheScanItsPageCache_AndGivesTheCatalogueItsOwnBack()
    {
        var store = await PublishWithoutTheIndexAsync();
        using var credential = CreateCredential();
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "cache.db"), Repo);
        var before = catalogue.PageCacheBytes;
        var watched = new WalkWatch(store, catalogue);

        using (var rebuilder = new ForensicRebuilder(watched, Repo, credential) { PageCacheBytes = 8 * Mebibyte })
        {
            var report = await rebuilder.RebuildAsync(catalogue, new ForensicTarget.Everything(), CancellationToken.None);
            Assert.IsTrue(report.TargetSatisfied);
            Assert.AreEqual(8 * Mebibyte, rebuilder.ScanPageCacheBytes);
        }

        Assert.AreEqual(8 * Mebibyte, watched.CachedAsTheWalkBegan);
        Assert.AreEqual(before, catalogue.PageCacheBytes);
        Assert.AreNotEqual(8 * Mebibyte, before);
    }

    [TestMethod]
    public void AScan_CachesWhatItIsGiven()
    {
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "scan.db"), Repo);
        using var scan = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 8 * Mebibyte);

        Assert.AreEqual(8 * Mebibyte, scan.PageCacheBytes);
    }

    [TestMethod]
    public void AScanResumed_CachesWhatItIsGiven()
    {
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "resumed.db"), Repo);
        using (ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144))
        {
        }

        using var resumed = ForensicScan.Begin(catalogue, "everything", footersPerCheckpoint: 64, writesPerCommit: 262_144, pageCacheBytes: 8 * Mebibyte);

        Assert.IsTrue(resumed.Resumed);
        Assert.AreEqual(8 * Mebibyte, resumed.PageCacheBytes);
    }

    [TestMethod]
    public void ARebuilder_CachesThirtyTwoMebibytesAConnection_UnlessToldOtherwise_AndRefusesLessThanNothing()
    {
        using var credential = CreateCredential();
        using var rebuilder = new ForensicRebuilder(CreateStore(), Repo, credential);

        Assert.AreEqual(32 * Mebibyte, rebuilder.PageCacheBytes);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ForensicRebuilder(CreateStore(), Repo, credential) { PageCacheBytes = -1 });
    }

    /// <summary>Publishes a folder of a few files, then deletes every index object.</summary>
    private async Task<LocalFileSystemObjectStore> PublishWithoutTheIndexAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var source = new FakeFileSystemSource();
        for (var file = 0; file < 20; file++)
        {
            source.AddFile(string.Create(CultureInfo.InvariantCulture, $"folder/f{file:D2}.bin"), BitConverter.GetBytes(file));
        }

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
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "forensic-page-cache-tests/1.0",
            },
            CancellationToken.None);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(StoreRoot, "index"), "*", SearchOption.AllDirectories).ToList())
        {
            File.Delete(file);
        }

        return store;
    }

    /// <summary>Passes everything through, and reads the catalogue's page cache as the walk begins.</summary>
    private sealed class WalkWatch(IObjectStore inner, CatalogueDb catalogue) : IObjectStore
    {
        public long? CachedAsTheWalkBegan { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken)
        {
            if (prefix.Value == "snapshots/")
            {
                CachedAsTheWalkBegan = catalogue.PageCacheBytes;
            }

            return inner.ListAsync(prefix, options, cancellationToken);
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
