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
/// A retention pass collects a source-identity pack once the snapshot that
/// wrote it is gone and no version it names is held by a snapshot the pass
/// protects (FR-GC-016, ADR-0090 Amendment 1), and keeps every other.
/// </summary>
/// <remarks>
/// <para>
/// The snapshot's going is not enough. A pack names the versions its
/// publication created, and a file left unchanged keeps that version in every
/// later snapshot without being named again, so the first backup's pack is
/// what answers for it long after the first snapshot is pruned.
/// </para>
/// <para>
/// A pack is written before its snapshot, under a write intent retired after
/// it, so a pass lists the packs before it reads the journal and judges none
/// beside a backup in flight. A pack listed then whose publication had retired
/// its intent has its snapshot in the survey; one whose intent was live holds
/// the pass; and one written later is not among those listed.
/// </para>
/// </remarks>
[TestClass]
public sealed class IdentityPackCollectionTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-identity-pack-collection-tests", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "identity-pack-collection-passphrase";

    private static readonly string SetId = new('b', 32);

    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private string ArchivesRoot => Path.Combine(_root, "archives");

    /// <summary>The vault's copy of the set's archive, where this suite reads what a pass left.</summary>
    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    public IdentityPackCollectionTests()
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
    /// The pass that sweeps the first two days' snapshots collects the
    /// second day's pack, whose one version no snapshot still holds. It keeps
    /// the first day's, which names the unchanged file every later snapshot
    /// holds, and the third day's, whose snapshot is still listed.
    /// </summary>
    [TestMethod]
    public async Task APassThatSweepsAPrunedSnapshot_CollectsItsPackOnceNoVersionItNamesIsHeld_AndKeepsTheRest()
    {
        var store = new LocalFileSystemObjectStore(await ChurnAsync());
        var before = await PacksAsync(store);
        Assert.IsGreaterThanOrEqualTo(3, before.Count, "the fixture's premise: a pack for each of the first three days");
        Assert.IsGreaterThanOrEqualTo(2, before[0].Entries, "the fixture's premise: the first day's pack names both files");
        Assert.AreEqual(1, before[1].Entries, "the fixture's premise: the second day's pack names the churned file alone");

        var report = await RetainAsync(Day1.AddDays(3).AddMinutes(30));

        Assert.IsGreaterThanOrEqualTo(2, report.Swept!.DeletedSnapshots.Count, "the fixture's premise: the pass swept the first two days");
        var after = (await PacksAsync(store)).Select(pack => pack.Key).ToList();
        CollectionAssert.AreEqual(
            before.Select(pack => pack.Key).Where(key => key != before[1].Key).ToList(),
            after,
            "only the second day's pack should have gone");
        Assert.AreEqual(1, report.IdentityPacksCollected);
    }

    /// <summary>
    /// A pack whose snapshot no survey lists and whose one version nothing
    /// holds is collected by an applying pass, and not by a dry run or a pass
    /// beside a backup. A pack under a listed snapshot is kept, whatever it
    /// names, and so is one written once the pass had read the journal.
    /// </summary>
    [TestMethod]
    public async Task APackIsNotJudged_BesideABackup_UnderAListedSnapshot_OrOnceTheJournalWasRead()
    {
        await BackUpAsync(Day1);
        await BackUpAsync(Day1.AddDays(1));
        var store = new LocalFileSystemObjectStore(RepoPath);
        var listed = (await PacksAsync(store))[^1];
        var orphan = await SetArchive.WithStoreAsync(
            ArchivesRoot, StateDirectory, SetId, set => new ValueTask<ObjectKey>(WritePackAsync(set, store, Seeded(0x01), part: 0, seed: 0x01)));
        var underListed = await SetArchive.WithStoreAsync(
            ArchivesRoot, StateDirectory, SetId, set => new ValueTask<ObjectKey>(WritePackAsync(set, store, listed.SnapshotId, part: 7, seed: 0x02)));

        var dryRun = await RetainAsync(Day1.AddDays(1).AddHours(1), apply: false);
        var beside = await RetainAsync(Day1.AddDays(1).AddHours(2), backupInFlight: true);
        Assert.AreEqual(0, dryRun.IdentityPacksCollected);
        Assert.AreEqual(0, beside.IdentityPacksCollected);
        Assert.IsTrue((await PacksAsync(store)).Any(pack => pack.Key == orphan.Value), "a dry run or a pass beside a backup deleted a pack");

        ObjectKey? late = null;
        var report = await RetainAsync(
            Day1.AddDays(1).AddHours(3),
            wrap: set => new WritesWhenTheJournalIsRead(
                set, async () => late = await WritePackAsync(set, store, Seeded(0x03), part: 0, seed: 0x03)));

        Assert.IsNotNull(late, "the pass never read the journal");
        var keys = (await PacksAsync(store)).Select(pack => pack.Key).ToHashSet(StringComparer.Ordinal);
        Assert.IsFalse(keys.Contains(orphan.Value), "a pack of no listed snapshot, naming no held version, was kept");
        Assert.IsTrue(keys.Contains(underListed.Value), "a pack under a listed snapshot was collected");
        Assert.IsTrue(keys.Contains(late.Value.Value), "a pack written once the journal was read was judged");
        Assert.AreEqual(1, report.IdentityPacksCollected);
    }

    /// <summary>
    /// A pack kept for a version still held is not read again while that
    /// version is held: the catalogue keeps the version as the pack's
    /// witness. A pack under a listed snapshot is never read.
    /// </summary>
    [TestMethod]
    public async Task WithACatalogue_APackKeptForAHeldVersion_IsReadOnce()
    {
        var store = new LocalFileSystemObjectStore(await ChurnAsync());
        var before = await PacksAsync(store);

        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        using var catalogue = CatalogueDb.Open(Path.Combine(_root, "pass-catalogue.db"), opened.Repository.RepositoryId);

        TestSupport.CountingObjectStore? first = null;
        await RetainAsync(Day1.AddDays(3).AddMinutes(30), catalogue: catalogue, wrap: set => first = new TestSupport.CountingObjectStore(set));
        TestSupport.CountingObjectStore? second = null;
        await RetainAsync(Day1.AddDays(3).AddHours(1), catalogue: catalogue, wrap: set => second = new TestSupport.CountingObjectStore(set));

        CollectionAssert.AreEquivalent(
            new[] { before[0].Key, before[1].Key },
            first!.ReadKeys.Where(IsPack).Distinct().ToList(),
            "the first pass reads the packs of the snapshots it swept, and no other");
        Assert.IsFalse(second!.ReadKeys.Any(IsPack), "the second pass read a pack its witness answered for");
    }

    private static bool IsPack(string key) => key.StartsWith("hints/identity-pack/", StringComparison.Ordinal);

    private static byte[] Seeded(byte seed) => [.. Enumerable.Repeat(seed, 16)];

    /// <summary>
    /// Three daily backups, the churned file different in each, the pass that
    /// expires the first two days, and a fourth backup, after which the grace
    /// has run out: the next pass sweeps the first two days' snapshots.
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
    /// Writes through the set's store a pack under <paramref name="snapshotId"/>
    /// naming one version no snapshot holds.
    /// </summary>
    private async Task<ObjectKey> WritePackAsync(
        IObjectStore set, LocalFileSystemObjectStore vault, ReadOnlyMemory<byte> snapshotId, uint part, byte seed)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(vault, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var deviceId = Seeded((byte)(seed | 0x40));
        const ulong CapturedAt = 1_000;
        var pack = new SourceIdentityPack
        {
            DeviceId = deviceId,
            SnapshotId = snapshotId,
            CapturedAt = CapturedAt,
            Part = part,
            Entries =
            [
                new SourceIdentityPackEntry
                {
                    SourceKey = Seeded((byte)(seed | 0x20)),
                    ObjectId = ObjectId.FromBytes([.. Enumerable.Repeat(seed, ObjectId.Size)]),
                },
            ],
        };

        var encoded = SourceIdentityPackCodec.Encode(pack);
        using var objectIds = new ObjectIdDeriver(repository.Credential.ContentIdKey);
        var metadataKey = repository.Credential.DeriveMetadataKey(repository.CurrentMetadataGeneration);
        var sealedObject = StandaloneRecordCipher.Seal(
            repository.RepositoryId,
            metadataKey,
            repository.CurrentMetadataGeneration,
            WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId),
            1,
            ObjectType.SourceIdentityPack,
            objectIds.Derive(ObjectType.SourceIdentityPack, ContentHasher.Hash(encoded)),
            encoded);

        var key = MetadataStoreKeys.SourceIdentityPack(deviceId, CapturedAt, snapshotId.Span, part);
        await set.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
        return key;
    }

    /// <summary>Every pack on the store in key order, with the snapshot it names and how many versions.</summary>
    private static async Task<List<(string Key, ReadOnlyMemory<byte> SnapshotId, int Entries)>> PacksAsync(
        LocalFileSystemObjectStore store)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var packs = new List<(string Key, ReadOnlyMemory<byte> SnapshotId, int Entries)>();
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.SourceIdentityPacksPrefix, ListOptions.Default, CancellationToken.None))
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory, CancellationToken.None);

            var record = StandaloneRecordFraming.Parse(memory.ToArray());
            var metadataKey = opened.Repository.Credential.DeriveMetadataKey(record.KeyGeneration);
            Assert.IsTrue(
                StandaloneRecordCipher.TryOpen(record, opened.Repository.RepositoryId, metadataKey, out var plaintext),
                $"the pack {entry.Key} did not open");
            var pack = SourceIdentityPackCodec.Decode(plaintext);
            packs.Add((entry.Key.Value, pack.SnapshotId, pack.Entries.Count));
        }

        return [.. packs.OrderBy(pack => pack.Key, StringComparer.Ordinal)];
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
        bool backupInFlight = false,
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
            backupInFlight: backupInFlight,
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

    /// <summary>Runs <c>onJournalRead</c> the first time the journal is listed, before the listing starts.</summary>
    private sealed class WritesWhenTheJournalIsRead(IObjectStore inner, Func<Task> onJournalRead) : IObjectStore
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
            if (prefix.Value.StartsWith("journal/", StringComparison.Ordinal) && Interlocked.Exchange(ref _fired, 1) == 0)
            {
                await onJournalRead();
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
