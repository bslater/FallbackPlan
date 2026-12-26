using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Retention.Tests;

using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;
using static LegacyIdentityHints;

/// <summary>
/// A retention pass collects a per-file source-identity hint once its
/// snapshot is gone and no snapshot still listed would be answered by it
/// (FR-GC-017, ADR-0090 Amendment 2), judging each from its key alone, and
/// keeps every other.
/// </summary>
/// <remarks>
/// <para>
/// No publication writes a per-file hint any more; an installation from
/// before the packs left one for each version it created. A reader asks the
/// hints under a file's source key for the newest one at or before the
/// capture time of a listed snapshot. So a hint is still an answer while a
/// listed snapshot was captured at or after it and before the next hint for
/// the same file, and every part of that is in the keys.
/// </para>
/// <para>
/// The hints are listed before the journal is read, and none is judged beside
/// a backup, for the reason a pack is not (FR-GC-016): an older installation
/// still publishing writes its hints before its snapshot.
/// </para>
/// </remarks>
[TestClass]
public sealed class IdentityHintCollectionTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-identity-hint-collection-tests", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "identity-hint-collection-passphrase";

    private static readonly string SetId = new('e', 32);

    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private string ArchivesRoot => Path.Combine(_root, "archives");

    /// <summary>The vault's copy of the set's archive, where this suite reads what a pass left.</summary>
    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    private WriterId Writer => WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);

    public IdentityHintCollectionTests()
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
    /// The pass that sweeps the first two days' snapshots collects each hint
    /// no remaining snapshot is answered by: the churned file's first two,
    /// and one a millisecond older than the third day's hint for its file.
    /// It keeps the hint of the file left unchanged since the first day,
    /// which every later snapshot is answered by, the third day's, and one
    /// captured at the third snapshot's moment whose own snapshot no survey
    /// lists, since the third snapshot is answered by it. It finds them in
    /// one listing and reads none.
    /// </summary>
    [TestMethod]
    public async Task APassThatSweepsTheFirstDays_CollectsEachHintNoListedSnapshotIsAnsweredBy_FromOneListingAndNoRead()
    {
        var store = new LocalFileSystemObjectStore(await ChurnAsync());
        var snapshots = await ListedAsync(store);
        Assert.HasCount(4, snapshots, "the fixture's premise: four daily snapshots");
        var (first, second, third) = (snapshots[0], snapshots[1], snapshots[2]);
        var hints = await WriteHintsAsync(
            (Seeded(0x21), first.CapturedAt, first.Id),
            (Seeded(0x22), first.CapturedAt, first.Id),
            (Seeded(0x22), second.CapturedAt, second.Id),
            (Seeded(0x22), third.CapturedAt, third.Id),
            (Seeded(0x23), third.CapturedAt - 1, Seeded(0x77)),
            (Seeded(0x23), third.CapturedAt, third.Id),
            (Seeded(0x24), third.CapturedAt, Seeded(0x78)),
            (Seeded(0x24), third.CapturedAt + 1, Seeded(0x79)));

        TestSupport.CountingObjectStore? counted = null;
        var report = await RetainAsync(
            Day1.AddDays(3).AddMinutes(30), wrap: set => counted = new TestSupport.CountingObjectStore(set));

        CollectionAssert.AreEqual(
            snapshots.Skip(2).Select(snapshot => Convert.ToHexStringLower(snapshot.Id)).ToList(),
            (await ListedAsync(store)).Select(snapshot => Convert.ToHexStringLower(snapshot.Id)).ToList(),
            "the fixture's premise: the pass swept the first two days, and no other");
        CollectionAssert.AreEqual(
            new[] { hints[0], hints[3], hints[5], hints[6], hints[7] }.Order(StringComparer.Ordinal).ToList(),
            await KeysAsync(store),
            "the hints left are not those a remaining snapshot is answered by");
        Assert.AreEqual(3, report.IdentityHintsCollected);
        Assert.AreEqual(1, counted!.Listings.Count(IsHint), "the pass listed the hints other than once");
        Assert.IsFalse(counted.ReadKeys.Any(IsHint), "the pass read a hint");
    }

    /// <summary>
    /// A hint of a snapshot no survey lists, captured after every listed
    /// snapshot, is collected by an applying pass, and not by a dry run or a
    /// pass beside a backup. A hint whose key names a listed snapshot is kept
    /// though its time answers none, and so are a key not shaped as a hint's
    /// and a hint written once the pass had read the journal.
    /// </summary>
    [TestMethod]
    public async Task AHintIsNotJudged_BesideABackup_UnderAListedSnapshot_OrOnceTheJournalWasRead()
    {
        await BackUpAsync(Day1);
        await BackUpAsync(Day1.AddDays(1));
        var store = new LocalFileSystemObjectStore(RepoPath);
        var newest = (await ListedAsync(store))[^1];
        var later = newest.CapturedAt + 3_600_000;
        var hints = await WriteHintsAsync(
            (Seeded(0x31), later, Seeded(0x01)),
            (Seeded(0x32), later, newest.Id));
        const string NotAHint = "hints/identity/aaaa/not-a-hint";
        await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, async set => await set.PutAsync(
            ObjectKey.Parse(NotAHint),
            _ => ValueTask.FromResult<Stream>(new MemoryStream([1, 2, 3], writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None));

        var dryRun = await RetainAsync(Day1.AddDays(1).AddHours(1), apply: false);
        var beside = await RetainAsync(Day1.AddDays(1).AddHours(2), backupInFlight: true);
        Assert.AreEqual(0, dryRun.IdentityHintsCollected);
        Assert.AreEqual(0, beside.IdentityHintsCollected);
        Assert.Contains(hints[0], await KeysAsync(store), "a dry run or a pass beside a backup deleted a hint");

        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        string? late = null;
        var report = await RetainAsync(
            Day1.AddDays(1).AddHours(3),
            wrap: set => new WritesWhenTheJournalIsRead(
                set, async () => late = await LegacyIdentityHints.WriteAsync(
                    set, opened.Repository, Writer, Seeded(0x33), later, Seeded(0x03))));

        Assert.IsNotNull(late, "the pass never read the journal");
        CollectionAssert.AreEqual(
            new[] { hints[1], late, NotAHint }.Order(StringComparer.Ordinal).ToList(),
            await KeysAsync(store),
            "the pass kept a hint it should have collected, or collected one it should not have judged");
        Assert.AreEqual(1, report.IdentityHintsCollected);
    }

    private static bool IsHint(string key) => key.StartsWith("hints/identity/", StringComparison.Ordinal);

    private static async Task<List<(byte[] Id, ulong CapturedAt)>> ListedAsync(LocalFileSystemObjectStore store)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        return await SnapshotsAsync(store, opened.Repository);
    }

    /// <summary>Writes each hint through the set's store, returning their keys in the order given.</summary>
    private async Task<string[]> WriteHintsAsync(params (byte[] SourceKey, ulong CapturedAt, byte[] SnapshotId)[] hints)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(
            new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        return await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, async set =>
        {
            var keys = new string[hints.Length];
            for (var index = 0; index < hints.Length; index++)
            {
                var (sourceKey, capturedAt, snapshotId) = hints[index];
                keys[index] = await LegacyIdentityHints.WriteAsync(set, opened.Repository, Writer, sourceKey, capturedAt, snapshotId);
            }

            return keys;
        });
    }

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
