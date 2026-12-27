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
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

using static LegacyIdentityHints;

/// <summary>
/// A pass reads eight placement hint parts and eight identity packs at a
/// time, and deletes eight of each, and eight per-file identity hints, at a
/// time (ADR-0247 Amendment 1). What it collects is what FR-GC-015, FR-GC-016
/// and FR-GC-017 say it collects, counted once each, and a pass that stops
/// leaves nothing running.
/// </summary>
/// <remarks>
/// The world is two daily backups and, beside them, a dozen of each kind
/// that a pass collects: parts naming blobs no store holds, packs of
/// snapshots no survey lists naming versions none holds, and hints captured
/// after every listed snapshot under snapshots no survey lists.
/// </remarks>
[TestClass]
public sealed class CollectorDeleteAheadTests : IDisposable
{
    private const int EachKind = 12;
    private const string PassphraseText = "collector-delete-ahead-passphrase";
    private static readonly string SetId = new('c', 32);
    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly string[] Kinds =
    [
        MetadataStoreKeys.PlacementHintsPrefix.Value,
        MetadataStoreKeys.SourceIdentityPacksPrefix.Value,
        MetadataStoreKeys.SourceIdentityHintsPrefix.Value,
    ];

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-collector-delete-ahead-tests", Guid.NewGuid().ToString("n"));

    public CollectorDeleteAheadTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), new string('a', 200_000));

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

    private string ArchivesRoot => Path.Combine(_root, "archives");

    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    private WriterId Writer => WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);

    [TestMethod]
    public async Task APass_ReadsEightPartsAndPacksAtOnce_AndDeletesEightOfEachKindAtOnce()
    {
        var written = await ArmedAsync();
        HeldStore? gauge = null;

        var report = await RetainAsync(set => gauge = new HeldStore(set, TimeSpan.FromMilliseconds(60)));

        Assert.AreEqual(8, gauge!.PeakReads(MetadataStoreKeys.PlacementHintsPrefix.Value), "part reads");
        Assert.AreEqual(8, gauge.PeakReads(MetadataStoreKeys.SourceIdentityPacksPrefix.Value), "pack reads");
        foreach (var kind in Kinds)
        {
            Assert.AreEqual(8, gauge.PeakDeletes(kind), $"deletes under {kind}");
        }

        Assert.AreEqual(EachKind, report.PlacementPartsCollected);
        Assert.AreEqual(EachKind, report.IdentityPacksCollected);
        Assert.AreEqual(EachKind, report.IdentityHintsCollected);
        Assert.IsEmpty(await LeftAsync(written));
    }

    [TestMethod]
    public async Task ADeleteThatFails_LeavesItsObject_AndIsNotCounted_ThoughTheRestGo()
    {
        var written = await ArmedAsync();
        var failing = written.Select(keys => keys[3]).ToHashSet(StringComparer.Ordinal);
        DeleteFaultingObjectStore? faulting = null;

        var report = await RetainAsync(set =>
        {
            faulting = new DeleteFaultingObjectStore(set);
            faulting.ArmThrow(failing.Contains);
            return new HeldStore(faulting, TimeSpan.FromMilliseconds(20));
        });

        Assert.AreEqual(EachKind - 1, report.PlacementPartsCollected);
        Assert.AreEqual(EachKind - 1, report.IdentityPacksCollected);
        Assert.AreEqual(EachKind - 1, report.IdentityHintsCollected);
        CollectionAssert.AreEquivalent(failing.ToList(), await LeftAsync(written));
    }

    [TestMethod]
    public async Task ACancelledPass_LeavesNoReadOrDeleteRunning()
    {
        await ArmedAsync();
        using var cancellation = new CancellationTokenSource();
        HeldStore? gauge = null;

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RetainAsync(
            set => gauge = new HeldStore(
                set, TimeSpan.FromMilliseconds(200), onFirstDelete: cancellation.Cancel),
            cancellation.Token));

        Assert.IsGreaterThan(0, gauge!.Asked, "the premise: the pass sent a delete before it stopped");
        Assert.AreEqual(0, gauge.Held, "every read and delete sent is answered before the pass returns");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    /// <summary>
    /// Two backups, then a dozen parts, packs and hints for a pass to
    /// collect, written through the set's store.
    /// </summary>
    /// <returns>The keys written: parts, then packs, then hints.</returns>
    private async Task<string[][]> ArmedAsync()
    {
        await BackUpAsync(Day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), new string('b', 200_000));
        await BackUpAsync(Day1.AddDays(1));

        var vault = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(vault, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var later = (await SnapshotsAsync(vault, repository)).Max(snapshot => snapshot.CapturedAt) + 3_600_000;
        return await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, async set =>
        {
            var parts = new string[EachKind];
            var packs = new string[EachKind];
            var hints = new string[EachKind];
            for (var index = 0; index < EachKind; index++)
            {
                var seed = (byte)(0x10 + index);
                parts[index] = (await WritePartAsync(set, repository, seed)).Value;
                packs[index] = (await WritePackAsync(set, repository, seed)).Value;
                hints[index] = await LegacyIdentityHints.WriteAsync(
                    set, repository, Writer, Seeded(seed), later, Seeded((byte)(seed | 0x80)));
            }

            return new[] { parts, packs, hints };
        });
    }

    private async Task<ObjectKey> WritePartAsync(IObjectStore set, OpenedRepository repository, byte seed)
    {
        var publicationId = Seeded(seed);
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

        var key = MetadataStoreKeys.PlacementHint(publicationId, 0);
        await PutSealedAsync(set, repository, key, ObjectType.PlacementHint, PlacementHintCodec.Encode(hint));
        return key;
    }

    private async Task<ObjectKey> WritePackAsync(IObjectStore set, OpenedRepository repository, byte seed)
    {
        var deviceId = Seeded((byte)(seed | 0x40));
        var snapshotId = Seeded((byte)(seed | 0x80));
        const ulong CapturedAt = 1_000;
        var pack = new SourceIdentityPack
        {
            DeviceId = deviceId,
            SnapshotId = snapshotId,
            CapturedAt = CapturedAt,
            Part = 0,
            Entries =
            [
                new SourceIdentityPackEntry
                {
                    SourceKey = Seeded((byte)(seed | 0x20)),
                    ObjectId = ObjectId.FromBytes([.. Enumerable.Repeat(seed, ObjectId.Size)]),
                },
            ],
        };

        var key = MetadataStoreKeys.SourceIdentityPack(deviceId, CapturedAt, snapshotId, 0);
        await PutSealedAsync(set, repository, key, ObjectType.SourceIdentityPack, SourceIdentityPackCodec.Encode(pack));
        return key;
    }

    private async Task PutSealedAsync(
        IObjectStore set, OpenedRepository repository, ObjectKey key, ObjectType type, byte[] encoded)
    {
        using var objectIds = new ObjectIdDeriver(repository.Credential.ContentIdKey);
        var sealedObject = StandaloneRecordCipher.Seal(
            repository.RepositoryId,
            repository.Credential.DeriveMetadataKey(repository.CurrentMetadataGeneration),
            repository.CurrentMetadataGeneration,
            Writer,
            1,
            type,
            objectIds.Derive(type, ContentHasher.Hash(encoded)),
            encoded);
        await set.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
    }

    /// <summary>The parts, packs and hints of <paramref name="written"/> the vault still holds.</summary>
    private async Task<List<string>> LeftAsync(string[][] written)
    {
        var vault = new LocalFileSystemObjectStore(RepoPath);
        var left = new List<string>();
        foreach (var key in written.SelectMany(keys => keys))
        {
            if ((await vault.GetMetadataAsync(ObjectKey.Parse(key), CancellationToken.None)).Found)
            {
                left.Add(key);
            }
        }

        return left;
    }

    private async Task BackUpAsync(DateTimeOffset now)
    {
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    private async Task<RetentionReport> RetainAsync(
        Func<IObjectStore, IObjectStore> wrap, CancellationToken cancellationToken = default)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var sync = DestinationSyncStore.Open(StateDirectory);
        return await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, set => RetentionRunner.RunAsync(
            wrap(set), opened.Repository, new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            [new SetDestinationReference { Ref = "vault" }],
            name => sync.Find(SetId, name),
            Writer, apply: true,
            (ulong)Day1.AddDays(1).AddHours(1).ToUnixTimeMilliseconds(), cancellationToken, reclaim: opened.Reclaim));
    }

    /// <summary>
    /// Holds each read and delete of a part, pack or hint for a time, and
    /// counts how many of each kind are held at once.
    /// </summary>
    private sealed class HeldStore(IObjectStore inner, TimeSpan hold, Action? onFirstDelete = null) : IObjectStore
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, (int Held, int Peak)> _reads = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (int Held, int Peak)> _deletes = new(StringComparer.Ordinal);
        private int _asked;
        private int _held;

        public int Asked
        {
            get
            {
                lock (_gate)
                {
                    return _asked;
                }
            }
        }

        public int Held
        {
            get
            {
                lock (_gate)
                {
                    return _held;
                }
            }
        }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public int PeakReads(string kind)
        {
            lock (_gate)
            {
                return _reads.GetValueOrDefault(kind).Peak;
            }
        }

        public int PeakDeletes(string kind)
        {
            lock (_gate)
            {
                return _deletes.GetValueOrDefault(kind).Peak;
            }
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            if (KindOf(key) is not { } kind)
            {
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }

            Enter(_reads, kind, delete: false);
            try
            {
                await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
                return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Leave(_reads, kind);
            }
        }

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            inner.ListAsync(prefix, options, cancellationToken);

        public async ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            if (KindOf(key) is not { } kind)
            {
                return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            }

            var first = Enter(_deletes, kind, delete: true);
            try
            {
                if (first)
                {
                    onFirstDelete?.Invoke();
                }

                await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
                return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Leave(_deletes, kind);
            }
        }

        private static string? KindOf(ObjectKey key) =>
            Array.Find(Kinds, kind => key.Value.StartsWith(kind, StringComparison.Ordinal));

        private bool Enter(Dictionary<string, (int Held, int Peak)> counts, string kind, bool delete)
        {
            lock (_gate)
            {
                var (held, peak) = counts.GetValueOrDefault(kind);
                counts[kind] = (held + 1, Math.Max(peak, held + 1));
                _held++;
                if (!delete)
                {
                    return false;
                }

                return _asked++ == 0;
            }
        }

        private void Leave(Dictionary<string, (int Held, int Peak)> counts, string kind)
        {
            lock (_gate)
            {
                var (held, peak) = counts[kind];
                counts[kind] = (held - 1, peak);
                _held--;
            }
        }
    }
}
