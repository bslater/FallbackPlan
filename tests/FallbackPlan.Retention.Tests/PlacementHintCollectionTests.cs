using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Retention.Tests;

using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

/// <summary>
/// A retention pass collects a placement hint part once every blob it names
/// is gone (FR-GC-015, ADR-0240 Amendment 2), and keeps every other.
/// </summary>
/// <remarks>
/// <para>
/// A part is advisory, so a part collected too early costs a later forensic
/// rebuild an order and never a backup. The bound that matters is the other
/// one: a pass that kept every part would leave a targeted rebuild reading one
/// part for every publication the repository ever made.
/// </para>
/// <para>
/// The rule rests on an order. A part is written after the blobs it names are
/// durable, and a replicator copies <c>blobs/</c> before <c>hints/</c>, so a
/// pass that lists the parts before it lists the blobs finds every blob a
/// listed part names unless a sweep has taken it. A part written after the
/// blob listing is not among those the pass listed, and is not judged.
/// </para>
/// </remarks>
[TestClass]
public sealed class PlacementHintCollectionTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-placement-collection-tests", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "placement-collection-passphrase";

    private static readonly string SetId = new('a', 32);

    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private string ArchivesRoot => Path.Combine(_root, "archives");

    /// <summary>The vault's copy of the set's archive, where this suite reads what a pass left.</summary>
    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    public PlacementHintCollectionTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        File.WriteAllText(Path.Combine(SourceRoot, "steady.txt"), new string('s', 200_000));
        File.WriteAllText(Path.Combine(SourceRoot, "churn.txt"), new string('1', 200_000));

        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('d', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = Directory.CreateDirectory(Path.Combine(_root, "vault")).FullName,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = SetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = SourceRoot }],
                    Schedule = "every 4h",
                    Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
                    Destinations = [new SetDestinationReference { Ref = "vault", Retention = new RetentionConfiguration() }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    /// <summary>
    /// After a sweep, a part is there exactly when a blob it names is: the
    /// second day's part, whose one blob the sweep took, is gone, and the
    /// parts naming a blob still stored are kept.
    /// </summary>
    [TestMethod]
    public async Task ASweepingPass_CollectsEachPartWhoseEveryBlobIsGone_AndKeepsEachThatNamesAStoredBlob()
    {
        var store = new LocalFileSystemObjectStore(await ChurnAsync());
        var before = await PartsAsync(store);

        var report = await RetainAsync(Day1.AddDays(3).AddMinutes(30));

        var stored = (await StoredBlobIdsAsync(store)).ToHashSet();
        var after = (await PartsAsync(store)).Keys.ToHashSet(StringComparer.Ordinal);
        var collected = before.Where(part => !part.Value.Any(stored.Contains)).Select(part => part.Key).ToList();
        var kept = before.Where(part => part.Value.Any(stored.Contains)).Select(part => part.Key).ToList();

        Assert.IsNotEmpty(collected, "the fixture's premise: the sweep took every blob of some part");
        Assert.IsNotEmpty(kept, "the fixture's premise: some part still names a stored blob");
        Assert.IsTrue(collected.All(key => !after.Contains(key)), "a part naming no stored blob was kept");
        Assert.IsTrue(kept.All(after.Contains), "a part naming a stored blob was collected");
        Assert.AreEqual(collected.Count, report.PlacementPartsCollected);
    }

    /// <summary>
    /// A part naming only blobs no store holds is collected by an applying
    /// pass and not by a dry run. One written once the pass had listed the
    /// blobs is not among the parts it listed, and is kept, though the blob it
    /// names is in no listing either.
    /// </summary>
    [TestMethod]
    public async Task APartNamingNoStoredBlob_IsCollected_ButNotOneWrittenOnceTheBlobsWereListed()
    {
        await BackUpAsync(Day1);
        await BackUpAsync(Day1.AddDays(1));
        var store = new LocalFileSystemObjectStore(RepoPath);
        var orphan = await SetArchive.WithStoreAsync(
            ArchivesRoot, StateDirectory, SetId, set => new ValueTask<ObjectKey>(WritePartAsync(set, store, seed: 0x01)));

        var dryRun = await RetainAsync(Day1.AddDays(1).AddHours(1), apply: false);
        Assert.AreEqual(0, dryRun.PlacementPartsCollected);
        Assert.IsTrue((await PartsAsync(store)).ContainsKey(orphan.Value), "a dry run deleted a part");

        ObjectKey? late = null;
        var report = await RetainAsync(
            Day1.AddDays(1).AddHours(2),
            wrap: set => new WritesWhenBlobsAreListed(set, async () => late = await WritePartAsync(set, store, seed: 0x02)));

        Assert.IsNotNull(late, "the pass never listed the blobs");
        var parts = await PartsAsync(store);
        Assert.IsFalse(parts.ContainsKey(orphan.Value), "a part naming only blobs no store holds was kept");
        Assert.IsTrue(parts.ContainsKey(late.Value.Value), "a part written once the blobs were listed was judged against that listing");
        Assert.AreEqual(1, report.PlacementPartsCollected);
    }

    /// <summary>
    /// A part's body is read once: the blobs it names are kept in the
    /// catalogue, so a second pass judges every part without opening one.
    /// </summary>
    [TestMethod]
    public async Task WithACatalogue_EachPartIsReadOnce()
    {
        await BackUpAsync(Day1);
        await BackUpAsync(Day1.AddDays(1));
        var store = new LocalFileSystemObjectStore(RepoPath);
        var parts = await PartsAsync(store);
        Assert.IsNotEmpty(parts);

        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        using var catalogue = CatalogueDb.Open(Path.Combine(_root, "pass-catalogue.db"), opened.Repository.RepositoryId);

        TestSupport.CountingObjectStore? first = null;
        await RetainAsync(Day1.AddDays(1).AddHours(1), catalogue: catalogue, wrap: set => first = new TestSupport.CountingObjectStore(set));
        TestSupport.CountingObjectStore? second = null;
        await RetainAsync(Day1.AddDays(1).AddHours(2), catalogue: catalogue, wrap: set => second = new TestSupport.CountingObjectStore(set));

        CollectionAssert.AreEquivalent(
            parts.Keys.ToList(),
            first!.ReadKeys.Where(key => key.StartsWith("hints/placement/", StringComparison.Ordinal)).Distinct().ToList(),
            "the first pass opens each part to learn what it names");
        Assert.IsFalse(
            second!.ReadKeys.Any(key => key.StartsWith("hints/placement/", StringComparison.Ordinal)),
            "the second pass opened a part the catalogue already answered for");
    }

    /// <summary>
    /// Three daily backups, the churned file different in each, the pass that
    /// expires the first two days and tombstones what only the second held,
    /// and a fourth backup, after which the grace has run out: the next pass
    /// sweeps the second day's one data blob.
    /// </summary>
    private async Task<string> ChurnAsync()
    {
        await BackUpAsync(Day1);
        File.WriteAllText(Path.Combine(SourceRoot, "churn.txt"), new string('2', 200_000));
        await BackUpAsync(Day1.AddDays(1));
        File.WriteAllText(Path.Combine(SourceRoot, "churn.txt"), new string('3', 200_000));
        await BackUpAsync(Day1.AddDays(2));

        await RetainAsync(Day1.AddDays(2).AddHours(1));
        await BackUpAsync(Day1.AddDays(3));
        return RepoPath;
    }

    /// <summary>
    /// Writes through the set's store a part naming one blob that no store
    /// holds, filed under a publication of its own.
    /// </summary>
    private async Task<ObjectKey> WritePartAsync(IObjectStore set, LocalFileSystemObjectStore vault, byte seed)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(vault, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var publicationId = Enumerable.Repeat(seed, 16).ToArray();
        var hint = new PlacementHint
        {
            PublicationId = publicationId,
            Part = 0,
            Placements =
            [
                new Placement(
                    ObjectId.FromBytes([.. Enumerable.Repeat(seed, 32)]),
                    new PlacedBlob(BlobId.FromBytes([.. Enumerable.Repeat((byte)(seed | 0x80), 16)]), 4_096)),
            ],
        };

        var encoded = PlacementHintCodec.Encode(hint);
        using var objectIds = new ObjectIdDeriver(repository.Credential.ContentIdKey);
        var metadataKey = repository.Credential.DeriveMetadataKey(repository.CurrentMetadataGeneration);
        var sealedObject = StandaloneRecordCipher.Seal(
            repository.RepositoryId,
            metadataKey,
            repository.CurrentMetadataGeneration,
            WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId),
            1,
            ObjectType.PlacementHint,
            objectIds.Derive(ObjectType.PlacementHint, ContentHasher.Hash(encoded)),
            encoded);

        var key = MetadataStoreKeys.PlacementHint(publicationId, 0);
        await set.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
        return key;
    }

    /// <summary>Every part on the store, with the blobs it names.</summary>
    private static async Task<Dictionary<string, List<BlobId>>> PartsAsync(LocalFileSystemObjectStore store)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var parts = new Dictionary<string, List<BlobId>>(StringComparer.Ordinal);
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.PlacementHintsPrefix, ListOptions.Default, CancellationToken.None))
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory, CancellationToken.None);

            var record = StandaloneRecordFraming.Parse(memory.ToArray());
            var metadataKey = opened.Repository.Credential.DeriveMetadataKey(record.KeyGeneration);
            Assert.IsTrue(
                StandaloneRecordCipher.TryOpen(record, opened.Repository.RepositoryId, metadataKey, out var plaintext),
                $"the part {entry.Key} did not open");
            parts[entry.Key.Value] =
                [.. PlacementHintCodec.Decode(plaintext).Placements.Select(placement => placement.Blob.BlobId).Distinct()];
        }

        return parts;
    }

    private static async Task<List<BlobId>> StoredBlobIdsAsync(LocalFileSystemObjectStore store)
    {
        var ids = new List<BlobId>();
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
        {
            var envelope = new byte[Math.Min(BlobEnvelope.MaxLength, entry.Length)];
            using var read = await store.OpenReadAsync(
                entry.Key, new ObjectRange(0, envelope.Length), CancellationToken.None);
            await read.Content!.ReadExactlyAsync(envelope);
            ids.Add(BlobEnvelope.Parse(envelope).BlobId);
        }

        return ids;
    }

    // Each backup is preceded by what a filesystem that moves access times on
    // every read would have done since the last, so what this class asserts
    // does not depend on how a machine mounted its temp directory.
    private async Task BackUpAsync(DateTimeOffset now)
    {
        var read = DateTime.UtcNow;
        foreach (var file in Directory.EnumerateFiles(SourceRoot, "*", SearchOption.AllDirectories))
        {
            File.SetLastAccessTimeUtc(file, read);
        }

        foreach (var folder in Directory.EnumerateDirectories(SourceRoot, "*", SearchOption.AllDirectories)
            .Append(SourceRoot))
        {
            Directory.SetLastAccessTimeUtc(folder, read);
        }

        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    private async Task<RetentionReport> RetainAsync(
        DateTimeOffset now,
        bool apply = true,
        CatalogueDb? catalogue = null,
        Func<IObjectStore, IObjectStore>? wrap = null)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var writer = WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);
        var sync = DestinationSyncStore.Open(StateDirectory);
        return await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, set => RetentionRunner.RunAsync(
            wrap is null ? set : wrap(set), opened.Repository, new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            [new SetDestinationReference { Ref = "vault" }],
            name => sync.Find(SetId, name),
            writer, apply,
            (ulong)now.ToUnixTimeMilliseconds(), CancellationToken.None, reclaim: opened.Reclaim,
            catalogue: catalogue));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    /// <summary>Runs <c>onBlobListing</c> the first time the blobs are listed, before the listing starts.</summary>
    private sealed class WritesWhenBlobsAreListed(IObjectStore inner, Func<Task> onBlobListing) : IObjectStore
    {
        private int _fired;

        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key, Func<CancellationToken, ValueTask<Stream>> openContent, PutConditions conditions, CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix,
            ListOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (prefix.Value.StartsWith("blobs/", StringComparison.Ordinal) && Interlocked.Exchange(ref _fired, 1) == 0)
            {
                await onBlobListing();
            }

            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken))
            {
                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
