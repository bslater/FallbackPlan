using FallbackPlan.Agent;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A catalogue projection whose reader knows where records are fetches each
/// folder page's records, and the page after it, before reading them, as a
/// restore fetches a file's segments (ADR-0251): the manifests a folder
/// names arrive in a few coalesced reads rather than a read each. It records
/// what a projection reading one record at a time records, findings
/// included, in the same order (FR-MAN-002), and a blob the copy lost is not
/// asked for at each record the index places in it.
/// </summary>
/// <remarks>
/// A catalogue is projected over a destination whenever it is rebuilt there:
/// for a restore source, an adoption or a heal. Each file's manifest was one
/// read, one round trip, before the next was asked for.
/// </remarks>
[TestClass]
public sealed class ProjectionPrefetchTests : ArchiveTestHarness
{
    private const int Folders = 4;
    private const int FilesInAFolder = 12;
    private const int Files = Folders * FilesInAFolder;

    private static readonly byte[] Device = Enumerable.Repeat((byte)0x2C, 16).ToArray();
    private static readonly byte[] Set = Enumerable.Repeat((byte)0x3C, 16).ToArray();

    [TestMethod]
    public async Task AProjectionOverLocations_ReadsAFoldersManifestsInAFewReads_NotOneEach()
    {
        var store = await PublishAsync();
        var counted = new MetadataReads(store);
        using var catalogue = await IndexedAsync(store, "fetched");

        var report = await ProjectAsync(counted, catalogue, locations: true, counted);

        Assert.AreEqual(Files + FilesInAFolder, report.FileVersions, "every file of the first snapshot, and the folder the second changed");
        Assert.AreEqual(0, report.Missing);
        var blobs = (await MetadataBlobsAsync(store)).Count;
        Assert.IsLessThanOrEqualTo(
            2 * blobs + Folders, counted.Reads,
            $"{counted.Reads} reads of {blobs} metadata blobs, for {Files} files in {Folders} folders");
    }

    [TestMethod]
    public async Task AProjectionOverLocations_RecordsWhatAProjectionOneRecordAtATimeRecords()
    {
        var store = await PublishAsync();
        using var fetched = await IndexedAsync(store, "fetched");
        using var oneAtATime = await IndexedAsync(store, "one-at-a-time");

        var fetchedReport = await ProjectAsync(store, fetched, locations: true);
        var oneAtATimeReport = await ProjectAsync(store, oneAtATime, locations: false);

        Assert.AreEqual(oneAtATimeReport, fetchedReport);
        Assert.IsGreaterThan(0, fetchedReport.FoldersHeld, "premise: the second snapshot holds folders the first projected whole");
        CollectionAssert.AreEqual(Said(oneAtATime), Said(fetched));
    }

    [TestMethod]
    public async Task AFolderWrittenAsAChain_IsFetchedAPageAhead_AndRecordedAsOneRecordAtATimeRecordsIt()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var store = await PublishAsync();
        var counted = new MetadataReads(store);
        using var fetched = await IndexedAsync(store, "fetched");
        using var oneAtATime = await IndexedAsync(store, "one-at-a-time");

        var fetchedReport = await ProjectAsync(counted, fetched, locations: true, counted);
        var oneAtATimeReport = await ProjectAsync(store, oneAtATime, locations: false);

        Assert.AreEqual(oneAtATimeReport, fetchedReport);
        CollectionAssert.AreEqual(Said(oneAtATime), Said(fetched));
        var blobs = (await MetadataBlobsAsync(store)).Count;
        Assert.IsLessThanOrEqualTo(
            2 * blobs + Folders, counted.Reads,
            $"{counted.Reads} reads of {blobs} metadata blobs, for {Files} files in {Folders} folders of pages");
    }

    [TestMethod]
    public async Task ADamagedManifest_FetchedWithItsFolder_IsTheFindingAProjectionOneRecordAtATimeMakes()
    {
        var store = await PublishAsync();
        ObjectId victim;
        using (var probe = await IndexedAsync(store, "probe"))
        {
            await ProjectAsync(store, probe, locations: false);
            victim = Leaves(probe).Where(leaf => leaf.Path.StartsWith("docs/folder-1/", StringComparison.Ordinal))
                .OrderBy(leaf => leaf.Path, StringComparer.Ordinal).ElementAt(FilesInAFolder / 2).ObjectId;
            Damage(probe.ResolveLocation(victim)!);
        }

        using var fetched = await IndexedAsync(store, "fetched");
        using var oneAtATime = await IndexedAsync(store, "one-at-a-time");
        var fetchedReport = await ProjectAsync(store, fetched, locations: true);
        var oneAtATimeReport = await ProjectAsync(store, oneAtATime, locations: false);

        Assert.AreEqual(oneAtATimeReport, fetchedReport);
        Assert.AreEqual(Files + FilesInAFolder - 1, fetchedReport.FileVersions, "every version walked but the damaged one");
        var finding = Assert.ContainsSingle(fetched.Findings());
        Assert.Contains(victim.ToString(), finding.Detail, StringComparison.OrdinalIgnoreCase);
        CollectionAssert.AreEqual(oneAtATime.Findings().ToArray(), fetched.Findings().ToArray());
        CollectionAssert.AreEqual(Said(oneAtATime), Said(fetched));
    }

    [TestMethod]
    public async Task ABlobTheCopyLost_IsNotAskedForAtEachRecordTheIndexPlacesInIt_AndTheProjectionIsAsOneRecordAtATime()
    {
        var store = await PublishAsync();
        var counted = new MetadataReads(store);
        using var fetched = await IndexedAsync(store, "fetched");
        using var oneAtATime = await IndexedAsync(store, "one-at-a-time");
        using (var probe = await IndexedAsync(store, "probe"))
        {
            await ProjectAsync(store, probe, locations: false);
            var first = Leaves(probe).First(leaf => leaf.Path.StartsWith("docs/folder-1/", StringComparison.Ordinal));
            Lose(probe.ResolveLocation(first.ObjectId)!);
        }

        var fetchedReport = await ProjectAsync(counted, fetched, locations: true, counted);
        var oneAtATimeReport = await ProjectAsync(store, oneAtATime, locations: false);

        Assert.AreEqual(oneAtATimeReport, fetchedReport);
        Assert.IsGreaterThan(0, fetchedReport.Missing, "premise: the lost blob held records only it held");
        Assert.AreEqual(Files, fetchedReport.FileVersions, "premise: the first snapshot's files are still in the blob it published");
        CollectionAssert.AreEqual(oneAtATime.Findings().ToArray(), fetched.Findings().ToArray());
        CollectionAssert.AreEqual(Said(oneAtATime), Said(fetched));
        var blobs = (await MetadataBlobsAsync(store)).Count;
        Assert.IsLessThanOrEqualTo(
            2 * blobs, counted.Asks,
            $"{counted.Asks} asks after blobs, {blobs} of them left, {fetchedReport.FileVersions} versions read");
    }

    /// <summary>
    /// Publishes two snapshots of <see cref="Folders"/> folders of
    /// <see cref="FilesInAFolder"/> small files each; the second changes one
    /// file in the first folder and holds the other folders as they were.
    /// </summary>
    private async Task<LocalFileSystemObjectStore> PublishAsync()
    {
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane);

        for (var snapshot = 0; snapshot < 2; snapshot++)
        {
            var source = new FakeFileSystemSource();
            for (var folder = 0; folder < Folders; folder++)
            {
                for (var file = 0; file < FilesInAFolder; file++)
                {
                    var changed = snapshot == 1 && folder == 0 && file == 0;
                    source.AddFile(
                        $"docs/folder-{folder}/file-{file:D2}.txt",
                        Enumerable.Repeat((byte)((folder * FilesInAFolder) + file + (changed ? 100 : 0)), 1024).ToArray());
                }
            }

            await orchestrator.PublishAsync(
                new SnapshotJob
                {
                    Source = source,
                    Roots = [new ScanRoot("/")],
                    DeviceId = Device,
                    BackupSetId = Set,
                    SnapshotId = Enumerable.Repeat((byte)(0x50 + snapshot), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_800_000_000UL + ((ulong)snapshot * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "projection-prefetch-tests/1.0",
                },
                CancellationToken.None);
        }

        return store;
    }

    /// <summary>A catalogue holding the repository's index plane, as a rebuild has it before the projection.</summary>
    private async Task<CatalogueDb> IndexedAsync(LocalFileSystemObjectStore store, string name)
    {
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, name + ".db"), Repo);
        using var credential = CreateCredential();
        await new CatalogueRebuilder(new IndexLoader(store, Repo, credential)).RebuildAsync(
            catalogue, currentGeneration: 0, IndexLoader.GapPatienceGenerations, isSequenceAccountedAsync: null,
            CancellationToken.None);
        return catalogue;
    }

    /// <summary>
    /// Projects through a reader loaded with the metadata blobs, as a rebuild's
    /// reader is, and told the locations a rebuild tells it where
    /// <paramref name="locations"/> says so.
    /// </summary>
    private static async Task<CatalogueProjector.ProjectionReport> ProjectAsync(
        IObjectStore store, CatalogueDb catalogue, bool locations, MetadataReads? counted = null)
    {
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(await MetadataBlobsAsync(store), CancellationToken.None);
        if (locations)
        {
            reader.UseLocationSource(CatalogueRebuild.LocationsOfLoadedRecords(catalogue, reader));
        }

        counted?.Count();
        return await CatalogueProjector.ProjectAsync(catalogue, reader, store, Repo, keys, credential, CancellationToken.None);
    }

    private static async Task<List<ObjectKey>> MetadataBlobsAsync(IObjectStore store)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    private static IReadOnlyList<CatalogueTreeEntry> Leaves(CatalogueDb catalogue) =>
        [.. catalogue.EnumerateSnapshots().SelectMany(snapshot => catalogue.EnumerateLeaves(snapshot.SnapshotId.Span))];

    /// <summary>What a catalogue says of every snapshot's files and folders, in the order it says it.</summary>
    private static string[] Said(CatalogueDb catalogue) =>
    [
        .. catalogue.EnumerateSnapshots().SelectMany(snapshot =>
            catalogue.EnumerateLeaves(snapshot.SnapshotId.Span)
                .Concat(Folder(catalogue, snapshot.SnapshotId.ToArray(), string.Empty))
                .Select(entry => string.Join(
                    " ", Convert.ToHexString(snapshot.SnapshotId.Span), entry.Path, entry.EntryKind, entry.ObjectId,
                    entry.LogicalLength, entry.ModifiedAt))),
    ];

    private static IEnumerable<CatalogueTreeEntry> Folder(CatalogueDb catalogue, byte[] snapshotId, string path)
    {
        foreach (var entry in catalogue.ListDirectory(snapshotId, path))
        {
            yield return entry;
            if (entry.EntryKind == EntryKind.DirectoryPlaceholder)
            {
                foreach (var below in Folder(catalogue, snapshotId, entry.Path))
                {
                    yield return below;
                }
            }
        }
    }

    /// <summary>Flips a byte inside the record <paramref name="location"/> names, so it frames but does not authenticate.</summary>
    private void Damage(ResolvedLocation location)
    {
        using var keys = CreateKeys();
        using var deriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        var key = BlobStoreKeys.ForBlob(BlobClass.Metadata, location.StoreBlobKey ?? deriver.Derive(location.BlobId));
        var path = Path.Combine(StoreRoot, key.Value);
        var bytes = File.ReadAllBytes(path);
        bytes[(long)location.PhysicalOffset + RecordHeader.Length + 8] ^= 0x5A;
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Deletes the blob holding the record <paramref name="location"/> names, as a copy that lost it would be.</summary>
    private void Lose(ResolvedLocation location)
    {
        using var keys = CreateKeys();
        using var deriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        var key = BlobStoreKeys.ForBlob(BlobClass.Metadata, location.StoreBlobKey ?? deriver.Derive(location.BlobId));
        File.Delete(Path.Combine(StoreRoot, key.Value));
    }

    /// <summary>Counts the reads of metadata blobs, and the asks after any blob, once told to.</summary>
    private sealed class MetadataReads(IObjectStore inner) : IObjectStore
    {
        private int _reads;
        private int _asks;
        private bool _counting;

        public int Reads => Volatile.Read(ref _reads);

        public int Asks => Volatile.Read(ref _asks);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Count() => Volatile.Write(ref _counting, true);

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _counting) && key.Value.StartsWith("blobs/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _asks);
            }

            return inner.GetMetadataAsync(key, cancellationToken);
        }

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (Volatile.Read(ref _counting) && key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _reads);
            }

            return inner.OpenReadAsync(key, range, cancellationToken);
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
