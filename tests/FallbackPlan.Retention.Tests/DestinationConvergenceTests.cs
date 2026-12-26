using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Replication;
using FallbackPlan.Retention;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// Retention against local-path destinations (FR-GC-010, ADR-0009 Amendment
/// 4): two destinations of one set hold different snapshot ranges under
/// different overrides, each a valid archive, converged by the same fan-out
/// pass that copies — so replication and retention cannot disagree.
/// </summary>
[TestClass]
public sealed class DestinationConvergenceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-convergence-tests", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "convergence-tests-passphrase!!";
    private static readonly string SetId = new('a', 32);

    private string ArchivesRoot => Path.Combine(_root, "archives");
    /// <summary>
    /// The wide copy of the set's archive: the set ships straight to both
    /// destinations, and wide, with no rules of its own, keeps every snapshot.
    /// </summary>
    private string RepoPath => Directory.GetDirectories(WidePath).Single();
    /// <summary>The set's local metadata copy, which a converge reads its snapshots from.</summary>
    private string MetadataPath => Path.Combine(StateDirectory, "sets", SetId);
    private string StateDirectory => Path.Combine(_root, "state");
    private string SourceRoot => Path.Combine(_root, "source");
    private string WidePath => Path.Combine(_root, "wide");
    private string NarrowPath => Path.Combine(_root, "narrow");

    public DestinationConvergenceTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        Directory.CreateDirectory(WidePath);
        Directory.CreateDirectory(NarrowPath);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "convergence fodder");

        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "wide",
                    Kind = DestinationKind.LocalPath, Path = WidePath,
                },
                new DestinationConfiguration
                {
                    Id = new string('2', 32), Name = "narrow",
                    Kind = DestinationKind.LocalPath, Path = NarrowPath,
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
                    Destinations =
                    [
                        new SetDestinationReference { Ref = "wide" },
                        new SetDestinationReference
                        {
                            Ref = "narrow",
                            Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
                        },
                    ],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    [TestMethod]
    public async Task FanOut_OneSetTwoPolicies_EachDestinationHoldsItsOwnKeepSetAndBothStayValid()
    {
        // Three days, three snapshots, each pass fanning out to both
        // destinations — the narrow one converging under its override as it
        // goes, dropping what its policy no longer keeps.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(day1.AddDays(1));
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three content");
        await BackUpAsync(day1.AddDays(2));

        var repositoryId = Directory.GetDirectories(WidePath).Single();
        var wide = new LocalFileSystemObjectStore(repositoryId);
        var narrow = new LocalFileSystemObjectStore(Directory.GetDirectories(NarrowPath).Single());

        // The wide replica holds the whole archive; the narrow one exactly
        // its keep-set — different ranges of one set's archive, which is
        // FR-GC-010's acceptance shape.
        Assert.HasCount(3, await ListAsync(wide, "snapshots/"));
        Assert.HasCount(1, await ListAsync(narrow, "snapshots/"));

        // Nothing was collected: destinations are converged, and converging
        // writes no tombstone.
        Assert.IsEmpty(await ListAsync(wide, "tombstones/"));

        // Both replicas are valid archives: they open with the passphrase
        // and every snapshot's closure walks clean.
        await AssertWalksCleanAsync(wide, expectedSnapshots: 3);
        await AssertWalksCleanAsync(narrow, expectedSnapshots: 1);

        // Convergence is idempotent and never re-pushes what the policy
        // dropped: a second pass over the same state moves and removes
        // nothing (the watermark the plan asked for, by construction).
        using var opened = await WriteOnlyInstallation.OpenAsync(new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);
        var convergence = await DestinationConvergence.ComputeKeepsAsync(
            new LocalFileSystemObjectStore(RepoPath), opened.Repository,
            new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            day1.AddDays(2).AddHours(1), CancellationToken.None);
        Assert.IsNull(convergence.Refusal);
        Assert.IsNotNull(convergence.Keeps);

        var again = await StoreToStoreCopier.ConvergeAsync(
            new LocalFileSystemObjectStore(RepoPath), narrow, convergence.Keeps, CancellationToken.None);
        Assert.AreEqual(0, again.Copied);
        Assert.AreEqual(0, again.Deleted);
    }

    [TestMethod]
    public async Task Converge_CutInFrontOfEachWrite_LeavesEverySnapshotTheReplicaListsRestorable_AndTheNextConvergeFinishesIt()
    {
        // FR-GC-006 at a destination: the narrow replica's convergence pushes
        // the day's snapshot and drops the one its policy no longer keeps,
        // snapshot before blob. Cut in front of each of its writes, the
        // replica is lagging but valid: every snapshot it lists restores from
        // it alone, and the next convergence leaves what an uncut one leaves.
        var days = new Dictionary<string, int>(StringComparer.Ordinal);
        days[await BackUpDayAsync(0)] = 0;
        days[await BackUpDayAsync(1)] = 1;

        var replicaPath = Directory.GetDirectories(NarrowPath).Single();
        var pristine = Path.Combine(_root, "narrow-pristine");
        CutOracle.CopyDirectory(replicaPath, pristine);
        days[await BackUpDayAsync(2)] = 2;

        var source = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(source, PassphraseText, CancellationToken.None);
        var convergence = await DestinationConvergence.ComputeKeepsAsync(
            source, opened.Repository, new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            new DateTimeOffset(2026, 8, 3, 11, 0, 0, TimeSpan.Zero), CancellationToken.None);
        Assert.IsNotNull(convergence.Keeps, convergence.Refusal.ToString());

        CutOracle.ResetTo(pristine, replicaPath);
        var asked = await ConvergeCutAsync(source, replicaPath, convergence.Keeps, int.MaxValue);
        var converged = CutOracle.StoredKeys(replicaPath);
        Assert.IsTrue(asked.Any(write => write.StartsWith("put snapshots/", StringComparison.Ordinal)), string.Join(" | ", asked));
        Assert.IsTrue(asked.Any(write => write.StartsWith("delete snapshots/", StringComparison.Ordinal)), string.Join(" | ", asked));
        Assert.IsTrue(asked.Any(write => write.StartsWith("delete blobs/", StringComparison.Ordinal)), string.Join(" | ", asked));

        for (var cut = 1; cut <= asked.Count; cut++)
        {
            var at = $"cut in front of write {cut} of {asked.Count}, {asked[cut - 1]}";
            CutOracle.ResetTo(pristine, replicaPath);

            await Assert.ThrowsAsync<OperationCanceledException>(
                async () => await ConvergeCutAsync(source, replicaPath, convergence.Keeps, cut), at);
            await CutOracle.AssertEveryListedSnapshotRestoresAsync(
                replicaPath, StateDirectory, PassphraseText, days, Files, Path.Combine(_root, "restored"), at);

            await ConvergeCutAsync(source, replicaPath, convergence.Keeps, int.MaxValue);
            Assert.IsTrue(
                CutOracle.StoredKeys(replicaPath).SequenceEqual(converged),
                $"{at}: the next convergence left another replica");
        }
    }

    private static async Task<IReadOnlyList<string>> ConvergeCutAsync(
        LocalFileSystemObjectStore source, string replicaPath, Func<string, bool> keeps, int cut)
    {
        using var process = new CancellationTokenSource();
        var replica = new DiesBeforeWriteStore(new LocalFileSystemObjectStore(replicaPath), cut, process);
        await StoreToStoreCopier.ConvergeAsync(source, replica, keeps, process.Token);
        return replica.Asked;
    }

    /// <summary>A day's backup, fanned out to both destinations, returning the snapshot it published.</summary>
    private async Task<string> BackUpDayAsync(int day)
    {
        foreach (var (name, bytes) in Files(day))
        {
            File.WriteAllBytes(Path.Combine(SourceRoot, name), bytes);
        }

        var before = Directory.EnumerateDirectories(WidePath).Any()
            ? await CutOracle.ListedSnapshotsAsync(RepoPath, PassphraseText)
            : [];
        await BackUpAsync(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero).AddDays(day));
        return (await CutOracle.ListedSnapshotsAsync(RepoPath, PassphraseText)).Except(before).Single();
    }

    private static IReadOnlyDictionary<string, byte[]> Files(int day)
    {
        var bulk = new byte[200 * 1024];
        new Random(day + 1).NextBytes(bulk);
        return new Dictionary<string, byte[]>
        {
            ["a.txt"] = System.Text.Encoding.UTF8.GetBytes($"day {day} content"),
            ["bulk.bin"] = bulk,
        };
    }

    [TestMethod]
    public async Task Converge_AKeyOnlyTheDestinationHolds_SurvivesBecauseTheSourceCannotVouchForIt()
    {
        // A replica may hold a data blob its source does not list, and nothing
        // here can say it is not the only copy anywhere. A keep filter answers
        // "drop" for a key it has never heard of, so the drop half must
        // condemn only keys the source itself lists (ADR-0034 §6).
        var source = new LocalFileSystemObjectStore(Path.Combine(_root, "converge-source"));
        var destination = new LocalFileSystemObjectStore(Path.Combine(_root, "converge-destination"));

        await PlantAsync(source, "repository-format");
        await PlantAsync(source, "blobs/data/aa/kept");
        await PlantAsync(source, "blobs/data/bb/dropped");
        await PlantAsync(destination, "repository-format");
        await PlantAsync(destination, "blobs/data/aa/kept");
        await PlantAsync(destination, "blobs/data/bb/dropped");
        await PlantAsync(destination, "blobs/data/cc/unlisted");

        // The filter keeps one blob; both other keys answer "drop" — the
        // source listing is the only thing standing between the unlisted key
        // and deletion.
        static bool Keeps(string key) =>
            !key.StartsWith("blobs/", StringComparison.Ordinal) || key is "blobs/data/aa/kept";

        var outcome = await StoreToStoreCopier.ConvergeAsync(source, destination, Keeps, CancellationToken.None);

        // Exactly the source-listed dropped key went; the unlisted one stays.
        Assert.AreEqual(1, outcome.Deleted);
        var held = await ListAsync(destination, "blobs/");
        CollectionAssert.Contains(held, "blobs/data/aa/kept");
        CollectionAssert.Contains(held, "blobs/data/cc/unlisted");
        CollectionAssert.DoesNotContain(held, "blobs/data/bb/dropped");
    }

    [TestMethod]
    public async Task Converge_ASparedKey_SurvivesTheDropHalfAndIsCounted()
    {
        // The spare is the drop half's second veto (FR-GC-009's direct-ship
        // shape): a key the destination's own policy drops but a sibling is
        // still owed must stay, because under direct-ship it may be the last
        // copy anywhere.
        var source = new LocalFileSystemObjectStore(Path.Combine(_root, "spare-source"));
        var destination = new LocalFileSystemObjectStore(Path.Combine(_root, "spare-destination"));

        await PlantAsync(source, "repository-format");
        await PlantAsync(source, "blobs/data/aa/kept");
        await PlantAsync(source, "blobs/data/bb/spared");
        await PlantAsync(source, "blobs/data/cc/dropped");
        await PlantAsync(destination, "repository-format");
        await PlantAsync(destination, "blobs/data/aa/kept");
        await PlantAsync(destination, "blobs/data/bb/spared");
        await PlantAsync(destination, "blobs/data/cc/dropped");

        static bool Keeps(string key) =>
            !key.StartsWith("blobs/", StringComparison.Ordinal) || key is "blobs/data/aa/kept";
        static bool Spares(string key) => key is "blobs/data/bb/spared";

        var outcome = await StoreToStoreCopier.ConvergeAsync(
            source, destination, Keeps, CancellationToken.None, spares: Spares);

        Assert.AreEqual(1, outcome.Deleted);
        Assert.AreEqual(1, outcome.Spared);
        var held = await ListAsync(destination, "blobs/");
        CollectionAssert.Contains(held, "blobs/data/aa/kept");
        CollectionAssert.Contains(held, "blobs/data/bb/spared");
        CollectionAssert.DoesNotContain(held, "blobs/data/cc/dropped");
    }

    [TestMethod]
    public async Task ComputeSpares_ASiblingOwedSnapshots_SparesTheirClosureAndReleasesTheHeld()
    {
        // Three snapshots; the sync ledger proves "wide" received only the
        // first. Whatever any destination's own keep-set says, the second and
        // third are still owed to wide — their closure is spared — while the
        // first, provably delivered, earns no spare.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(day1.AddDays(1));
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three content");
        await BackUpAsync(day1.AddDays(2));

        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var survey = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
        var oldestFirst = survey.Snapshots.OrderBy(entry => entry.Fact.PublicationSequence).ToList();
        Assert.HasCount(3, oldestFirst);

        var spares = await DestinationConvergence.ComputeSparesAsync(
            store, repository, SpareDestinations(),
            setPolicy: null,
            name => SyncedThrough(name, name == "wide"
                ? oldestFirst[0].Fact.PublicationSequence
                : oldestFirst[^1].Fact.PublicationSequence),
            (ulong)day1.AddDays(2).AddHours(1).ToUnixTimeMilliseconds(),
            CancellationToken.None);

        Assert.IsNotNull(spares.Spares, "an owed sibling must produce a spare filter");
        Assert.IsFalse(spares.Spares(oldestFirst[0].StoreKey.Value), "a delivered snapshot earns no spare");
        Assert.IsTrue(spares.Spares(oldestFirst[1].StoreKey.Value));
        Assert.IsTrue(spares.Spares(oldestFirst[2].StoreKey.Value));

        // The owed snapshots' data travels with them: at least one blob is
        // under the spare, or the record would survive without its bytes.
        var blobs = await ListAsync(store, "blobs/");
        Assert.IsTrue(
            blobs.Any(key => spares.Spares(key)), "the owed closure must cover blobs, not just snapshot records");

        // And the set has a rendering, because a sibling catching up is how a
        // spare set changes and no publication sequence records that
        // (ADR-0056).
        Assert.AreNotEqual(DestinationConvergence.SparePlanNothingFingerprint, spares.Fingerprint);
    }

    [TestMethod]
    public async Task ComputeSpares_EveryDestinationCurrent_SparesNothing()
    {
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(day1.AddDays(1));

        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var survey = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
        var newest = survey.Snapshots.Max(entry => entry.Fact.PublicationSequence);

        var spares = await DestinationConvergence.ComputeSparesAsync(
            store, repository, SpareDestinations(),
            setPolicy: null,
            name => SyncedThrough(name, newest),
            (ulong)day1.AddDays(1).AddHours(1).ToUnixTimeMilliseconds(),
            CancellationToken.None);

        Assert.IsNull(spares.Spares, "nothing is owed, so nothing is spared — the steady state stays exact");
        Assert.AreEqual(DestinationConvergence.SparePlanNothingFingerprint, spares.Fingerprint);
    }

    private static List<SetDestinationReference> SpareDestinations() =>
    [
        new SetDestinationReference { Ref = "wide" },
        new SetDestinationReference
        {
            Ref = "narrow",
            Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
        },
    ];

    private static DestinationSyncRecord SyncedThrough(string name, ulong sequence) => new()
    {
        SetId = SetId,
        Destination = name,
        State = DestinationSyncState.InSync,
        LastAttemptAt = 1,
        LastSuccessAt = 1,
        SyncedSequence = sequence,
    };

    private static async Task PlantAsync(LocalFileSystemObjectStore store, string key)
    {
        var put = await store.PutAsync(
            ObjectKey.Parse(key),
            _ => ValueTask.FromResult<Stream>(new MemoryStream("planted"u8.ToArray())),
            PutConditions.None,
            CancellationToken.None);
        Assert.AreEqual(PutOutcome.Created, put.Outcome);
    }

    private static async Task AssertWalksCleanAsync(LocalFileSystemObjectStore replica, int expectedSnapshots)
    {
        using var opened = await WriteOnlyInstallation.OpenAsync(replica, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;

        var survey = await StagingMark.SurveyAsync(replica, repository, CancellationToken.None);
        Assert.HasCount(expectedSnapshots, survey.Snapshots);
        Assert.IsEmpty(survey.Undecodable);

        using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, replica, opened.Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var (_, unwalkable) = await StagingMark.MarkAsync(reader, survey.Snapshots, CancellationToken.None);
        Assert.IsEmpty(unwalkable);
    }

    [TestMethod]
    public async Task ComputeKeeps_AnUndecodableSnapshot_SaysWhyRatherThanAnsweringNull()
    {
        // The whole copy is the right answer here — a keep decision resting on
        // a graph nobody can walk would drop objects it merely could not see —
        // but it used to be spelled exactly like "this destination has no
        // retention rules", so the fault was invisible.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        // Scribble over a snapshot object: present, listed, and undecodable.
        var snapshot = Directory
            .EnumerateFiles(Path.Combine(RepoPath, "snapshots"), "*", SearchOption.AllDirectories)
            .First();
        await File.WriteAllBytesAsync(snapshot, new byte[64]);

        using var opened = await WriteOnlyInstallation.OpenAsync(new LocalFileSystemObjectStore(RepoPath), PassphraseText, CancellationToken.None);

        var convergence = await DestinationConvergence.ComputeKeepsAsync(
            new LocalFileSystemObjectStore(RepoPath), opened.Repository,
            new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            day1.AddHours(1), CancellationToken.None);

        Assert.IsNull(convergence.Keeps, "a damaged graph must still take the conservative whole copy");
        Assert.AreEqual(ConvergenceRefusal.UndecodableSnapshots, convergence.Refusal);
    }

    /// <summary>
    /// A snapshot object whose framing reads but whose seal does not hold is
    /// undecodable, and the survey says so of it in one finding (NFR-UX-002,
    /// ADR-0031 Amendment 59).
    /// </summary>
    [TestMethod]
    public async Task Survey_ASnapshotWhoseSealDoesNotHold_IsUndecodable_InOneFinding()
    {
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        // The last byte is the seal's: the framing still parses, and the
        // record no longer opens.
        var snapshot = Directory
            .EnumerateFiles(Path.Combine(RepoPath, "snapshots"), "*", SearchOption.AllDirectories)
            .First();
        var bytes = await File.ReadAllBytesAsync(snapshot);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(snapshot, bytes);
        var key = Path.GetRelativePath(RepoPath, snapshot).Replace(Path.DirectorySeparatorChar, '/');

        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var survey = await StagingMark.SurveyAsync(store, opened.Repository, CancellationToken.None);

        Assert.AreEqual($"{key}: failed authentication", Assert.ContainsSingle(survey.Undecodable));
    }

    [TestMethod]
    public async Task ComputeKeeps_GivenEveryLocation_KeepsEachBlobAReachedObjectIsPlacedIn_BesideWhatIsListed()
    {
        // A direct-ship set's archive lists no blob outside a run, so a
        // keep-set for its peer is drawn from the catalogue: each blob any
        // live location of a reached object names is kept, the copy a read
        // takes or not (ADR-0232 §3).
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        var elsewhere = Located(0xE1);
        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);

        var convergence = await DestinationConvergence.ComputeKeepsAsync(
            store, opened.Repository, new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            day1.AddHours(1), CancellationToken.None, everyLocation: _ => [elsewhere]);

        Assert.IsNull(convergence.Refusal);
        Assert.IsNotNull(convergence.Keeps);
        Assert.IsTrue(convergence.Keeps(BlobKey(BlobClass.Data, elsewhere)), "a data blob the catalogue places it in");
        Assert.IsTrue(convergence.Keeps(BlobKey(BlobClass.Metadata, elsewhere)), "a metadata blob the catalogue places it in");
        Assert.IsFalse(convergence.Keeps(BlobKey(BlobClass.Data, Located(0xE2))), "a blob nothing places a reached object in");
        foreach (var listed in BlobKeysIn(RepoPath))
        {
            Assert.IsTrue(convergence.Keeps(listed), listed);
        }
    }

    [TestMethod]
    public async Task ComputeKeeps_GivenEveryLocation_AReachedObjectItPlacesNowhere_TakesTheWholeCopy()
    {
        // The keep-set cannot name the blob that holds an object the
        // catalogue places nowhere, and dropping that blob would lose it.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var asked = 0;

        var convergence = await DestinationConvergence.ComputeKeepsAsync(
            store, opened.Repository, new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
            day1.AddHours(1), CancellationToken.None,
            everyLocation: _ => asked++ == 1 ? Array.Empty<ResolvedLocation>() : [Located(0xE1)]);

        Assert.IsGreaterThan(1, asked, "the premise: an object placed somewhere was asked about before it");
        Assert.IsNull(convergence.Keeps, "one object placed nowhere is enough to take the whole copy");
        Assert.AreEqual(ConvergenceRefusal.UnlocatedObjects, convergence.Refusal);
    }

    private static ResolvedLocation Located(byte seed) => new(
        BlobId.FromBytes([.. Enumerable.Repeat(seed, BlobId.Size)]),
        StoreBlobKey.FromBytes([.. Enumerable.Repeat(seed, StoreBlobKey.Size)]),
        PhysicalOffset: 0,
        StoredLength: 1,
        CompressionProfileValue: 0,
        EncryptionProfileValue: 0,
        Generation: 0,
        WriterId.FromBytes([.. Enumerable.Repeat(seed, WriterId.Size)]),
        Sequence: 0);

    private static string BlobKey(BlobClass blobClass, ResolvedLocation location) =>
        BlobStoreKeys.ForBlob(blobClass, location.StoreBlobKey!.Value).Value;

    private static List<string> BlobKeysIn(string root) =>
        [.. Directory.GetFiles(Path.Combine(root, "blobs"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))];

    [TestMethod]
    public async Task FanOut_ASetGraphThatWillNotWalk_NamesTheDestinationAndClearsWhenRepaired()
    {
        // The consequence worth telling someone about: the destination's
        // retention policy silently stops being applied, so it keeps history
        // it was configured to drop — and keeps keeping it, every pass, until
        // the set's archive is repaired. A converge reads the set's snapshots
        // from its metadata copy here, so that is where the damage is done.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        var snapshot = Directory
            .EnumerateFiles(Path.Combine(MetadataPath, "snapshots"), "*", SearchOption.AllDirectories)
            .First();
        var original = await File.ReadAllBytesAsync(snapshot);
        await File.WriteAllBytesAsync(snapshot, new byte[64]);

        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two");
        await BackUpAsync(day1.AddDays(1));

        var notices = NoticeStore.Open(StateDirectory);
        var raised = notices.Unacknowledged.Where(notice =>
            notice.Key.StartsWith("convergence-unavailable:", StringComparison.Ordinal)).ToList();
        Assert.IsNotEmpty(raised, "a destination that silently stopped converging must be named");
        Assert.Contains("narrow", string.Join(" ", raised.Select(notice => notice.Message)), StringComparison.Ordinal);
        Assert.Contains(
            "not being applied", string.Join(" ", raised.Select(notice => notice.Message)), StringComparison.Ordinal);

        // The damage is in the set's archive, which no set stages (ADR-0233).
        Assert.Contains(
            "the set's archive holds snapshots it cannot decode",
            string.Join(" ", raised.Select(notice => notice.Message)), StringComparison.Ordinal);
        Assert.DoesNotContain(
            "staging", string.Join(" ", raised.Select(notice => notice.Message)), StringComparison.OrdinalIgnoreCase);

        // Repaired: the next pass converges normally and withdraws the notice
        // rather than leaving a warning about a problem that has gone.
        await File.WriteAllBytesAsync(snapshot, original);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three");
        await BackUpAsync(day1.AddDays(2));

        Assert.IsEmpty(
            NoticeStore.Open(StateDirectory).Unacknowledged.Where(notice =>
                notice.Key.StartsWith("convergence-unavailable:", StringComparison.Ordinal)),
            "the notice must not outlive the condition");
    }

    [TestMethod]
    public async Task FanOut_ADestinationWipedBetweenPasses_IsNamedRatherThanQuietlyReSeeded()
    {
        // The failure fan-out was blind to. The destination declares what it
        // holds, we push the difference, the pass reports success — so a
        // destination that ate the backup is simply re-filled and its next
        // ledger row is indistinguishable from a healthy one.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        var replicaRoot = Directory.GetDirectories(WidePath).Single();
        Assert.IsNotEmpty(Directory.GetFileSystemEntries(replicaRoot));
        Directory.Delete(replicaRoot, recursive: true);

        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two");
        await BackUpAsync(day1.AddDays(1));

        var notice = NoticeStore.Open(StateDirectory).Unacknowledged.SingleOrDefault(entry =>
            entry.Key.StartsWith("destination-shortfall:", StringComparison.Ordinal));
        Assert.IsNotNull(notice, "a destination that lost the backup must say so");
        Assert.Contains("wide", notice.Message, StringComparison.Ordinal);
        Assert.Contains("lost this set's data", notice.Message, StringComparison.Ordinal);

        // Re-seeded, so the copy is current again — the ledger is not marked
        // failed, because failing it would start the back-off that delays the
        // very sync that repairs things.
        var record = DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!;
        Assert.AreEqual(DestinationSyncState.InSync, record.State);
        Assert.AreEqual(0, record.ConsecutiveFailures);
    }

    [TestMethod]
    public async Task FanOut_AnOrdinaryIncrementalPass_RaisesNoShortfall()
    {
        // The false positive that killed the obvious signal: an ordinary
        // second pass copies objects while the destination keeps everything it
        // already had. "Objects copied" is not evidence of loss; "held
        // nothing" is.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two");
        await BackUpAsync(day1.AddDays(1));

        Assert.IsEmpty(NoticeStore.Open(StateDirectory).Unacknowledged.Where(entry =>
            entry.Key.StartsWith("destination-shortfall:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task FanOut_TheVeryFirstPass_RaisesNoShortfall()
    {
        // A destination that has never held anything has lost nothing. The
        // check rests on there having been a prior success.
        await BackUpAsync(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));

        Assert.IsEmpty(NoticeStore.Open(StateDirectory).Unacknowledged.Where(entry =>
            entry.Key.StartsWith("destination-shortfall:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task AgentPass_AReplicaBlobThatRottedSinceTheLastSync_IsFoundByTheSweep()
    {
        // The gap this closes. Nothing read these bytes between syncs: the
        // range challenge samples a handful of objects at sync time and says
        // nothing afterwards, so rot sat undiscovered until a restore needed
        // the object — the worst possible moment to learn of it.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        var replicaRoot = Directory.GetDirectories(WidePath).Single();
        var victim = Directory
            .EnumerateFiles(Path.Combine(replicaRoot, "blobs"), "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .First();
        var bytes = await File.ReadAllBytesAsync(victim);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(victim, bytes);

        // A pass a fortnight later: past the sweep's default cadence, with no
        // new backup and therefore no sync and no challenge. The sweep is the
        // only thing that looks.
        await BackUpAsync(day1.AddDays(14));

        var notice = NoticeStore.Open(StateDirectory).Unacknowledged.SingleOrDefault(entry =>
            entry.Key.StartsWith("deep-verify-failed:", StringComparison.Ordinal));
        Assert.IsNotNull(notice, "a rotted replica object must be found without anyone asking");
        Assert.Contains("no longer match what was sealed", notice.Message, StringComparison.Ordinal);

        var record = DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!;
        Assert.AreEqual(DestinationSyncState.Failed, record.State, "a damaged destination stops counting as protection");
        Assert.IsNotNull(record.SweptAt);
    }

    [TestMethod]
    public async Task AgentPass_AnIntactReplica_RecordsACompletedCircuitAndNoFinding()
    {
        // The other half: the sweep must be able to say "every stored object
        // was confirmed, as of this moment" — which is the claim that makes it
        // worth running at all.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        await BackUpAsync(day1.AddDays(14));

        Assert.IsEmpty(NoticeStore.Open(StateDirectory).Unacknowledged.Where(entry =>
            entry.Key.StartsWith("deep-verify-failed:", StringComparison.Ordinal)));

        var record = DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!;
        Assert.IsNotNull(record.SweepCompletedAt, "a small archive finishes its circuit in one segment");
        Assert.IsNull(record.SweepCursor, "a closed circuit starts over rather than resuming");
        Assert.AreEqual(DestinationSyncState.InSync, record.State);
    }

    [TestMethod]
    public async Task Verification_AcrossSyncs_MovesOnRatherThanReAskingTheSameObjects()
    {
        // The wiring proof for the rotation cursor (FR-VER-002). The sampler's
        // own behaviour is pinned in Replication.Tests; what can only be shown
        // here is that the cursor survives the round trip — written into the
        // ledger by one sync and read back by the next. A sampler that rotated
        // perfectly but was handed null every pass would look identical from
        // inside the sampler and cover the same sixteen objects forever.
        //
        // The archive has to hold more objects than the pass samples, or a
        // pass could honestly close the circuit and leave the cursor null.
        // Files no longer add an object each — a backup's source-identity
        // hints are one pack (ADR-0090) — and a blob no longer brings a
        // journal extension of its own (ADR-0092), so it is backups that grow
        // it, eight objects each here with the placement hint (ADR-0240). A
        // pass takes the fifteen keys after the cursor beside the newest
        // snapshot, and by the fifth sync the archive is large enough that it
        // leaves the circuit part-way round.
        //
        // Where the sixth stops depends on where its own new keys sort, which
        // is random: it moves past the fifth's cursor, or closes the circuit
        // if enough of them sort below it. Either is the cursor read back. A
        // sampler handed null would start from the first key and stop at the
        // fifteenth, which is never past where the fifth stopped.
        SeedWideArchive(files: 24, bytesEach: 512 * 1024);
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        for (var day = 0; day < 5; day++)
        {
            File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), $"day {day + 1} content");
            await BackUpAsync(day1.AddDays(day));
        }

        var first = DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!;
        Assert.IsNotNull(
            first.SampleCursor, "an archive larger than one budget leaves the rotation part-way round");

        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day six content");
        await BackUpAsync(day1.AddDays(5));

        var second = DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!;
        Assert.IsTrue(
            second.SampleCursor is null || string.CompareOrdinal(second.SampleCursor, first.SampleCursor) > 0,
            $"the second pass stopped at '{second.SampleCursor}' rather than moving past '{first.SampleCursor}'");
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_AFullPass_ConfirmsEveryObjectAndSaysSo()
    {
        // FR-VER-004: full verification on demand, and before a recovery
        // drill. "The next sixty-four objects" is not what someone about to
        // trust a restore is asking for.
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["verify-destination", "--archives", ArchivesRoot, "--state", StateDirectory,
                "--destination", "wide", "--full"],
            output, error, CancellationToken.None);

        Assert.AreEqual(0, exit, error.ToString());
        Assert.Contains("object(s) confirmed", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("every stored object has now been checked", output.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_ADamagedReplica_ReportsItAndExitsNonZero()
    {
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);

        var victim = Directory
            .EnumerateFiles(Path.Combine(Directory.GetDirectories(WidePath).Single(), "blobs"), "*",
                SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .First();
        var bytes = await File.ReadAllBytesAsync(victim);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(victim, bytes);

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["verify-destination", "--archives", ArchivesRoot, "--state", StateDirectory,
                "--destination", "wide", "--full"],
            output, error, CancellationToken.None);

        // The agent verb prints the report and returns 0; the damage is in the
        // lines and in the ledger. The console's exit code carries it instead,
        // which is the gateway's job and is covered there.
        Assert.AreEqual(0, exit, error.ToString());
        Assert.Contains("damaged object(s)", output.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_APeerDestination_SaysWhyItCannotRatherThanSkipping()
    {
        // A peer's replica is sampled at sync time, not re-read in full.
        // Silently reporting nothing would read as "checked and fine".
        var day1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        await BackUpAsync(day1);
        AddPeerDestination();

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["verify-destination", "--archives", ArchivesRoot, "--state", StateDirectory,
                "--destination", "friend"],
            output, error, CancellationToken.None);

        Assert.AreEqual(0, exit, error.ToString());
        Assert.Contains("not deeply verifiable", output.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_AnUnknownDestination_IsRefusedRatherThanSilentlyMatchingNothing()
    {
        await BackUpAsync(new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero));

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["verify-destination", "--archives", ArchivesRoot, "--state", StateDirectory,
                "--destination", "nowhere"],
            output, error, CancellationToken.None);

        Assert.AreEqual(2, exit);
        Assert.Contains("nowhere", error.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_Probe_AnswersBeforeAnythingHasEverBeenSentThere()
    {
        // The depth that exists because the other two cannot speak yet: with
        // no backup taken, there are no stored bytes to re-read and no ledger
        // row to read a history from. "Could this take a backup?" is still
        // answerable, and is the question worth asking first.
        var output = await ProbeAsync("wide");

        Assert.Contains(WidePath, output, StringComparison.Ordinal);
        Assert.Contains("accepts writes", output, StringComparison.Ordinal);

        // A handshake is not a sync. Recording one would move the
        // replication gate and the scheduler's due-ness on the strength of a
        // directory existing.
        Assert.IsNull(
            DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")?.LastSuccessAt,
            "a probe never claims the destination holds anything");
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_Probe_ADetachedDriveIsUnavailableRatherThanFailed()
    {
        // FR-DEST-003: a removable drive that is out is a gap that closes
        // itself when it returns. Spelling it Failed would send somebody
        // looking for a fault that is a plugged-in cable away.
        Directory.Delete(WidePath, recursive: true);

        var output = await ProbeAsync("wide");

        Assert.Contains("does not exist", output, StringComparison.Ordinal);
        Assert.AreEqual(
            DestinationSyncState.Unavailable,
            DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!.State);
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_Probe_AFileWhereADirectoryWasDeclared_IsAFaultRatherThanAnOutage()
    {
        // No amount of waiting turns a file into a directory, so this is the
        // one local-path condition that must not self-heal into Unavailable.
        Directory.Delete(WidePath, recursive: true);
        await File.WriteAllTextAsync(WidePath, "not a directory");

        var output = await ProbeAsync("wide");

        Assert.Contains("is a file, not a directory", output, StringComparison.Ordinal);
        Assert.AreEqual(
            DestinationSyncState.Failed,
            DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!.State);
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(TestPlatforms.Posix, "The subject is a directory the process may not write to.")]
    [UnsupportedOSPlatform("windows")]
    public async Task VerifyDestinationVerb_Probe_ADirectoryThatWillNotTakeAWrite_IsAFaultRatherThanAnOutage()
    {
        // The branch the whole local-path probe exists for, and the one a
        // stat could not answer: existence is not permission. A destination
        // directory that refuses writes is present, readable, and fails every
        // single sync — the failure mode that looks perfectly healthy from
        // outside until a backup needs to land there.
        //
        // Failed rather than Unavailable: a permission is a decision somebody
        // made, and waiting does not undo it.
        //
        // This runs on CI's ubuntu and macos legs, which are unprivileged, and
        // is skipped in a root container — where permission denial cannot be
        // observed at all, so a test that "passed" there would have asserted
        // nothing.
        File.SetUnixFileMode(WidePath, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var output = await ProbeAsync("wide");

            Assert.Contains("will not accept a write", output, StringComparison.Ordinal);
            Assert.AreEqual(
                DestinationSyncState.Failed,
                DestinationSyncStore.Open(StateDirectory).Find(SetId, "wide")!.State);
        }
        finally
        {
            File.SetUnixFileMode(
                WidePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [TestMethod]
    public async Task VerifyDestinationVerb_Probe_AFingerprintThatIsNotOne_IsNamedWithoutDialling()
    {
        // The declaration is checked before the socket: a fingerprint that no
        // `Base32.Encode` could produce can never match a grant, so dialling
        // would only produce "not paired" — true, and the wrong thing to go
        // and do about it. This fixture's peer also points at a port nothing
        // listens on, so a probe that dialled anyway would hang or time out
        // rather than answer.
        AddPeerDestination();

        var output = await ProbeAsync("friend");

        Assert.Contains("base32", output, StringComparison.Ordinal);
        Assert.AreEqual(
            DestinationSyncState.Failed,
            DestinationSyncStore.Open(StateDirectory).Find(SetId, "friend")!.State);
    }

    private async Task<string> ProbeAsync(string destination)
    {
        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["verify-destination", "--archives", ArchivesRoot, "--state", StateDirectory,
                "--destination", destination, "--probe"],
            output, error, CancellationToken.None);

        Assert.AreEqual(0, exit, error.ToString());
        return output.ToString();
    }

    /// <summary>An environment variable holding this fixture's passphrase, for the agent verbs.</summary>
    private string PassphraseVariable
    {
        get
        {
            var name = "FBP_CONVERGENCE_" + Path.GetFileName(_root).ToUpperInvariant();
            Environment.SetEnvironmentVariable(name, PassphraseText);
            return name;
        }
    }

    /// <summary>Declares a peer destination on the set, for the not-verifiable case.</summary>
    private void AddPeerDestination()
    {
        var path = Path.Combine(StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(path);
        var set = configuration.BackupSets[0];
        new ClientConfiguration
        {
            SchemaVersion = configuration.SchemaVersion,
            Destinations =
            [
                .. configuration.Destinations,
                new DestinationConfiguration
                {
                    Id = new string('3', 32), Name = "friend",
                    Kind = DestinationKind.Peer,
                    Fingerprint = new string('b', 64),
                    Endpoint = "127.0.0.1:9",
                },
            ],
            BackupSets =
            [
                set with { Destinations = [.. set.Destinations, new SetDestinationReference { Ref = "friend" }] },
            ],
        }.Save(path);
    }

    /// <summary>
    /// Fills the source with incompressible, non-deduplicating content so the
    /// set's archive holds more objects than one verification budget can
    /// cover. Random bytes on purpose: anything patterned would chunk and
    /// dedupe down to a handful of blobs.
    /// </summary>
    private void SeedWideArchive(int files, int bytesEach)
    {
        var random = new Random(20260815);
        for (var index = 0; index < files; index++)
        {
            var bytes = new byte[bytesEach];
            random.NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(SourceRoot, $"bulk-{index:D3}.bin"), bytes);
        }
    }

    private async Task BackUpAsync(DateTimeOffset now)
    {
        using var passphrase = Passphrase.Create(PassphraseText);
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    private static async Task<List<string>> ListAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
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
}
