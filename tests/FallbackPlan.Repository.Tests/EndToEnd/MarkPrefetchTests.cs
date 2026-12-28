using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Retention;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A retention mark whose reader knows where records are fetches each folder
/// page's records, and the page after it, before walking them, as a catalogue
/// projection does (ADR-0253): the manifests a folder names arrive in a few
/// coalesced reads rather than a read each. It reaches what a mark reading one
/// record at a time reaches, and names the same records it could not walk, so
/// what a sweep may delete is unchanged (FR-GC-002, FR-GC-005). A folder the
/// walk has already reached is not fetched again.
/// </summary>
/// <remarks>
/// The service's retention pass, for an expiry or a person's deletion, marks
/// the closure of each snapshot it keeps through a reader given the
/// catalogue's locations, as a whole-copy peer's keep-set does. Each file's
/// manifest was one read of the archive, or of the metadata copy kept here,
/// before the next was asked for.
/// </remarks>
[TestClass]
public sealed class MarkPrefetchTests : ArchiveTestHarness
{
    private const int Folders = 4;
    private const int FilesInAFolder = 12;
    private const int Files = Folders * FilesInAFolder;
    private const int Snapshots = 2;

    private static readonly byte[] KdfSalt = [.. Enumerable.Repeat((byte)0x5D, 16)];
    private static readonly WriterId Scribe = WriterId.FromBytes([.. Enumerable.Repeat((byte)0xB5, 16)]);

    [TestMethod]
    public async Task AMarkOverLocations_ReadsAFoldersRecordsInAFewReads_NotOneEach()
    {
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {
            var counted = new MetadataReads(store);
            var oneAtATime = new MetadataReads(store);

            var fetched = await MarkAsync(counted, repository, catalogue, counted: counted);
            await MarkAsync(oneAtATime, repository, catalogue: null, counted: oneAtATime);

            Assert.IsEmpty(fetched.Unwalkable, string.Join("; ", fetched.Unwalkable));
            Assert.IsGreaterThanOrEqualTo(Files, oneAtATime.Reads, $"premise: a record a read, {oneAtATime.Reads} reads");
            var blobs = (await MetadataBlobsAsync(store)).Count;
            Assert.IsLessThanOrEqualTo(
                2 * blobs + Folders, counted.Reads,
                $"{counted.Reads} reads of {blobs} metadata blobs, for {Files} files in {Folders} folders");
        }
    }

    [TestMethod]
    public async Task AMarkOverLocations_ReachesWhatAMarkOneRecordAtATimeReaches()
    {
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {

            var fetched = await MarkAsync(store, repository, catalogue);
            var oneAtATime = await MarkAsync(store, repository, catalogue: null);

            Assert.IsGreaterThan(0, fetched.PrefetchedRuns, "premise: the mark fetched");
            Assert.AreEqual(0, oneAtATime.PrefetchedRuns, "premise: a reader that knows no locations fetches nothing");
            Assert.IsEmpty(oneAtATime.Unwalkable, string.Join("; ", oneAtATime.Unwalkable));
            CollectionAssert.AreEquivalent(oneAtATime.Reachable.ToArray(), fetched.Reachable.ToArray());
            CollectionAssert.AreEqual(oneAtATime.Unwalkable.ToArray(), fetched.Unwalkable.ToArray());
        }
    }

    [TestMethod]
    public async Task AFolderWrittenAsAChain_IsFetchedAPageAhead_AndReachesWhatOneRecordAtATimeReaches()
    {
        PublicationOrchestrator.TreeShardBudget = 200;
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {
            var counted = new MetadataReads(store);

            var fetched = await MarkAsync(counted, repository, catalogue, counted: counted);
            var oneAtATime = await MarkAsync(store, repository, catalogue: null);

            Assert.IsEmpty(fetched.Unwalkable, string.Join("; ", fetched.Unwalkable));
            CollectionAssert.AreEquivalent(oneAtATime.Reachable.ToArray(), fetched.Reachable.ToArray());
            var blobs = (await MetadataBlobsAsync(store)).Count;
            Assert.IsLessThanOrEqualTo(
                2 * blobs + Folders, counted.Reads,
                $"{counted.Reads} reads of {blobs} metadata blobs, for {Files} files in {Folders} folders of pages");
        }
    }

    [TestMethod]
    public async Task ADamagedManifest_FetchedWithItsFolder_IsTheOneRecordAMarkOneRecordAtATimeCannotWalk()
    {
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {
            var victim = await VictimAsync(store, repository, catalogue);
            Damage(repository, catalogue.ResolveLocation(victim)!);

            var fetched = await MarkAsync(store, repository, catalogue);
            var oneAtATime = await MarkAsync(store, repository, catalogue: null);

            var unwalkable = Assert.ContainsSingle(fetched.Unwalkable);
            Assert.Contains(victim.ToString(), unwalkable, StringComparison.OrdinalIgnoreCase);
            CollectionAssert.AreEqual(oneAtATime.Unwalkable.ToArray(), fetched.Unwalkable.ToArray());
            CollectionAssert.AreEquivalent(oneAtATime.Reachable.ToArray(), fetched.Reachable.ToArray());
        }
    }

    [TestMethod]
    public async Task AnOlderSnapshotsWalk_FetchesOnlyTheRecordsTheNewerDidNotReach()
    {
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {
            var survey = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
            var (newer, older) = (survey.Snapshots[0], survey.Snapshots[1]);

            // A budget that holds about one folder's records, so the runs the
            // newer snapshot's walk fetched are gone by the time the older's
            // walk meets the folders the two share.
            var tight = new PrefetchPolicy { CoalesceWindowBytes = HeldBytes, BudgetBytes = HeldBytes };
            var alone = await MarkAsync(store, repository, catalogue, [newer], tight);
            var both = await MarkAsync(store, repository, catalogue, [newer, older], tight);
            var olderAlone = await MarkAsync(store, repository, catalogue, [older]);

            // What only the older snapshot reaches, as records of a metadata
            // blob: its own folder pages and the manifest of the file it holds
            // an earlier version of. Each fetched at most whole.
            var metadata = await MetadataRecordsAsync(store, repository);
            var own = olderAlone.Reachable.Except(alone.Reachable).Where(metadata.Contains).ToList();
            Assert.IsNotEmpty(own, "premise: the older snapshot holds records of its own");
            Assert.IsGreaterThan(Files, olderAlone.Reachable.Intersect(alone.Reachable).Count(), "premise: the two share folders");
            var ownBytes = own.Sum(record => RecordFraming.MaxRecordLength(catalogue.ResolveLocation(record)!.StoredLength));

            Assert.IsEmpty(both.Unwalkable, string.Join("; ", both.Unwalkable));
            Assert.IsGreaterThan(alone.PrefetchedBytes, both.PrefetchedBytes, "premise: the older snapshot's walk fetched");
            Assert.IsLessThanOrEqualTo(
                ownBytes, both.PrefetchedBytes - alone.PrefetchedBytes,
                $"the older snapshot's walk fetched {both.PrefetchedBytes - alone.PrefetchedBytes} bytes, its own {own.Count} records {ownBytes}");
        }
    }

    [TestMethod]
    public async Task AMarkThatBridgesNoGap_StillReadsAFoldersFilesInOneRead()
    {
        // No gap bridged, as between two folders' pages a repository of large
        // folders writes far apart: what joins a folder's files into one read
        // is that they were asked for, not that they lie between pages.
        var (store, repository, catalogue) = await PublishAsync();
        using (repository)
        using (catalogue)
        {
            var counted = new MetadataReads(store);

            var fetched = await MarkAsync(
                counted, repository, catalogue, policy: new PrefetchPolicy { MaximumBridgeBytes = 0 }, counted: counted);

            Assert.IsEmpty(fetched.Unwalkable, string.Join("; ", fetched.Unwalkable));
            const int pages = 2 + Folders;
            Assert.IsLessThanOrEqualTo(
                Snapshots * (pages + Folders), counted.Reads,
                $"{counted.Reads} reads for {Snapshots} snapshots of {pages} pages and {Folders} folders of {FilesInAFolder} files");
        }
    }

    /// <summary>About one folder's file manifests: each is a few hundred bytes framed.</summary>
    private const long HeldBytes = 4 * 1024;

    private sealed record Marked(
        HashSet<ObjectId> Reachable, IReadOnlyList<string> Unwalkable, int PrefetchedRuns, long PrefetchedBytes);

    /// <summary>
    /// Creates a repository and publishes two snapshots of <see cref="Folders"/>
    /// folders of <see cref="FilesInAFolder"/> small files each; the second
    /// changes one file in the first folder and holds the other folders as they
    /// were. Published into a catalogue, as a set's runs are, which then says
    /// where each record is.
    /// </summary>
    private async Task<(LocalFileSystemObjectStore Store, OpenedRepository Repository, CatalogueDb Catalogue)> PublishAsync()
    {
        var store = CreateStore();
        using var credential = CreateCredential();
        var repository = await RepositoryLifecycle.CreateAsync(
            store, credential, KdfSalt, Domain.Configuration.RepositoryCreationSettings.Default.KdfParameters,
            "mark-prefetch-tests", createdAtUnixMilliseconds: 1_722_700_000_000UL, CancellationToken.None);
        var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "published.db"), repository.RepositoryId);

        var orchestrator = new PublicationOrchestrator(
            SmallBlobPolicy, repository.RepositoryId, Scribe, repository.CurrentDataGeneration,
            repository.Keys, repository.Credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue);
        for (var snapshot = 0; snapshot < Snapshots; snapshot++)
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
                    DeviceId = Enumerable.Repeat((byte)0x2D, 16).ToArray(),
                    BackupSetId = Enumerable.Repeat((byte)0x3D, 16).ToArray(),
                    SnapshotId = Enumerable.Repeat((byte)(0x60 + snapshot), 16).ToArray(),
                    NowUnixMilliseconds = 1_722_800_000_000UL + ((ulong)snapshot * 60_000UL),
                    DeclaredMaxDurationMs = 3_600_000,
                    ExpiryGeneration = 5,
                    ClientVersion = "mark-prefetch-tests/1.0",
                },
                CancellationToken.None);
        }

        return (store, repository, catalogue);
    }

    /// <summary>
    /// Marks the closure of <paramref name="snapshots"/>, every snapshot when
    /// null, through a reader loaded with every blob, as a retention pass's
    /// reader is, and told where records are by <paramref name="catalogue"/>
    /// when there is one.
    /// </summary>
    private static async Task<Marked> MarkAsync(
        IObjectStore store,
        OpenedRepository repository,
        CatalogueDb? catalogue,
        IReadOnlyList<SurveyedSnapshot>? snapshots = null,
        PrefetchPolicy? policy = null,
        MetadataReads? counted = null)
    {
        snapshots ??= (await StagingMark.SurveyAsync(store, repository, CancellationToken.None)).Snapshots;
        using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store);
        await reader.LoadBlobsAsync(CancellationToken.None);
        if (catalogue is not null)
        {
            reader.UseLocationSource(catalogue.ResolveLocation);
        }

        if (policy is not null)
        {
            reader.UsePrefetchPolicy(policy);
        }

        counted?.Count();
        var (reachable, unwalkable) = await StagingMark.MarkAsync(reader, snapshots, CancellationToken.None);
        return new Marked(reachable, unwalkable, reader.PrefetchedRuns, reader.PrefetchedBytes);
    }

    /// <summary>A file manifest in the second folder, which both snapshots hold.</summary>
    private static async Task<ObjectId> VictimAsync(IObjectStore store, OpenedRepository repository, CatalogueDb catalogue)
    {
        using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store);
        await reader.LoadBlobsAsync(CancellationToken.None);
        reader.UseLocationSource(catalogue.ResolveLocation);
        var survey = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
        var tree = await TreeAsync(reader, survey.Snapshots[0].Manifest.RootTree, "docs");
        tree = await TreeAsync(reader, tree, "folder-1");
        var read = await reader.ReadSegmentAsync(tree, CancellationToken.None);
        return TreeManifestCodec.Decode(read.Plaintext!).Entries
            .OrderBy(entry => System.Text.Encoding.UTF8.GetString(entry.Name.Span), StringComparer.Ordinal)
            .ElementAt(FilesInAFolder / 2).ObjectId;
    }

    private static async Task<ObjectId> TreeAsync(RepositoryReader reader, ObjectId tree, string name)
    {
        var read = await reader.ReadSegmentAsync(tree, CancellationToken.None);
        return TreeManifestCodec.Decode(read.Plaintext!).Entries
            .Single(entry => System.Text.Encoding.UTF8.GetString(entry.Name.Span) == name).ObjectId;
    }

    /// <summary>Every record a metadata blob of the store holds.</summary>
    private static async Task<HashSet<ObjectId>> MetadataRecordsAsync(IObjectStore store, OpenedRepository repository)
    {
        using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, store);
        await reader.LoadBlobsAsync(CancellationToken.None);
        return
        [
            .. reader.Blobs
                .Where(blob => blob.StoreKey.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
                .SelectMany(blob => blob.Records.Select(record => record.ObjectId)),
        ];
    }

    private static async Task<List<ObjectKey>> MetadataBlobsAsync(LocalFileSystemObjectStore store)
    {
        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("blobs/meta/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        return keys;
    }

    /// <summary>Flips a byte inside the record <paramref name="location"/> names, so it frames but does not authenticate.</summary>
    private void Damage(OpenedRepository repository, ResolvedLocation location)
    {
        using var deriver = new StoreBlobKeyDeriver(repository.Keys.KeyIdKey);
        var key = BlobStoreKeys.ForBlob(BlobClass.Metadata, location.StoreBlobKey ?? deriver.Derive(location.BlobId));
        var path = Path.Combine(StoreRoot, key.Value);
        var bytes = File.ReadAllBytes(path);
        bytes[(long)location.PhysicalOffset + RecordHeader.Length + 8] ^= 0x5A;
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Counts the reads of metadata blobs once told to.</summary>
    private sealed class MetadataReads(IObjectStore inner) : IObjectStore
    {
        private int _reads;
        private bool _counting;

        public int Reads => Volatile.Read(ref _reads);

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Count() => Volatile.Write(ref _counting, true);

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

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
