using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// The survey every retention pass and every deletion begins with fetches the
/// requests and the snapshot records eight at a time (ADR-0241 Amendment 1;
/// NFR-PERF-001), and finds in them what a survey that read one at a time
/// found (FR-GC-003, FR-GC-013).
/// </summary>
/// <remarks>
/// One backup, eleven more snapshot records sealed from it, and requests for
/// ten of them: enough of each that a survey reading one at a time, or fewer
/// than eight at once, holds fewer reads at once than this asks for. The
/// requests and the snapshot records are read through stores of their own,
/// so each read is counted apart from the other.
/// </remarks>
[TestClass]
public sealed class SurveyReadAheadTests : IDisposable
{
    private const string PassphraseText = "survey-read-ahead-passphrase";

    private const int Sealed = 11;

    private const int Requested = 10;

    private static readonly string SetId = new('5', 32);

    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-survey-read-ahead-tests", Guid.NewGuid().ToString("n"));

    private string ArchivesRoot => Path.Combine(_root, "archives");

    private string RepoPath => Directory.GetDirectories(Path.Combine(_root, "vault")).Single();

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    private string SpoolDirectory => Directory.CreateDirectory(Path.Combine(_root, "spool")).FullName;

    private WriterId Writer => WriterId.FromBytes(LocalState.LoadOrCreate(StateDirectory).WriterId);

    public SurveyReadAheadTests()
    {
        Directory.CreateDirectory(StateDirectory);
        WriteOnlyInstallation.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "the one file this set holds");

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
                    Retention = new RetentionConfiguration { KeepDaily = 30, MinGenerations = 3 },
                    Destinations = [new SetDestinationReference { Ref = "vault", Retention = new RetentionConfiguration() }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    [TestMethod]
    public async Task ASurvey_HoldsEightRequestReadsAndEightSnapshotReadsAtOnce_ThroughAStoreWithARoundTrip()
    {
        await FillAsync();
        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);

        var requests = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        var records = new LatentObjectStore(store, TimeSpan.FromMilliseconds(200));
        var survey = await StagingMark.SurveyAsync(
            new RequestsApartStore(requests, records), opened.Repository, CancellationToken.None);

        Assert.AreEqual(8, requests.PeakReadsHeld, "the requests were not read eight at a time");
        Assert.AreEqual(8, records.PeakReadsHeld, "the snapshot records were not read eight at a time");
        Assert.HasCount(1 + Sealed, survey.Snapshots);
        Assert.AreEqual(Requested, survey.Snapshots.Count(snapshot => snapshot.Fact.DeletionRequest is not null));
        Assert.IsEmpty(survey.Undecodable);
    }

    [TestMethod]
    public async Task ASnapshotRecordThatWillNotOpen_IsNamedInListingOrder_AndTheRestAreSurveyedAsBefore()
    {
        await FillAsync();
        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var before = await StagingMark.SurveyAsync(store, opened.Repository, CancellationToken.None);

        var keys = new List<ObjectKey>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key);
        }

        var garbage = keys[2];
        var flipped = keys[9];
        File.WriteAllBytes(Path.Combine(RepoPath, garbage.Value), [1, 2, 3]);
        var path = Path.Combine(RepoPath, flipped.Value);
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xff;
        File.WriteAllBytes(path, bytes);

        var after = await StagingMark.SurveyAsync(
            new LatentObjectStore(store, TimeSpan.FromMilliseconds(5)), opened.Repository, CancellationToken.None);

        Assert.HasCount(2, after.Undecodable);
        Assert.StartsWith(garbage.Value, after.Undecodable[0], StringComparison.Ordinal);
        Assert.Contains(flipped.Value, after.Undecodable[1], StringComparison.Ordinal);
        CollectionAssert.AreEqual(
            before.Snapshots.Where(snapshot => snapshot.StoreKey != garbage && snapshot.StoreKey != flipped)
                .Select(snapshot => (snapshot.Fact.SnapshotId, snapshot.Fact.PublicationSequence, snapshot.Fact.DeletionRequest))
                .ToArray(),
            after.Snapshots
                .Select(snapshot => (snapshot.Fact.SnapshotId, snapshot.Fact.PublicationSequence, snapshot.Fact.DeletionRequest))
                .ToArray());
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
    /// One backup, <see cref="Sealed"/> more snapshot records sealed from its
    /// snapshot an hour apart, and a request for the newest
    /// <see cref="Requested"/>.
    /// </summary>
    private async Task FillAsync()
    {
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, Day1, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));

        var store = new LocalFileSystemObjectStore(RepoPath);
        using var opened = await WriteOnlyInstallation.OpenAsync(store, PassphraseText, CancellationToken.None);
        var repository = opened.Repository;
        var existing = (await StagingMark.SurveyAsync(store, repository, CancellationToken.None)).Snapshots[0];
        var generation = new KeyGeneration((uint)Math.Max(
            repository.CurrentDataGeneration.Value, repository.CurrentMetadataGeneration.Value));

        await using (var set = await SetArchive.OpenAsync(ArchivesRoot, StateDirectory, SetId))
        {
            var builder = new ManifestBuilder(
                repository.RepositoryId, Writer, generation, repository.Keys, set.Store,
                new MonotonicBlobCounterAllocator(9000), SpoolDirectory, BlobWriteProfile.LocalDefault,
                FormatVersions.SealedDataPlane);
            await using (builder.ConfigureAwait(false))
            {
                for (var index = 1; index <= Sealed; index++)
                {
                    var capturedAt = (ulong)DateTimeOffset
                        .FromUnixTimeMilliseconds((long)existing.Fact.CapturedAtUnixMilliseconds)
                        .AddHours(index)
                        .ToUnixTimeMilliseconds();
                    var snapshot = new SnapshotManifest
                    {
                        SnapshotId = Enumerable.Repeat((byte)index, 16).ToArray(),
                        DeviceId = existing.Manifest.DeviceId,
                        BackupSetId = existing.Manifest.BackupSetId,
                        CaptureStartedAt = capturedAt,
                        CaptureCompletedAt = capturedAt,
                        RootTree = existing.Manifest.RootTree,
                        PolicyManifest = existing.Manifest.PolicyManifest,
                        ConsistencyMethod = existing.Manifest.ConsistencyMethod,
                        CaptureStatus = existing.Manifest.CaptureStatus,
                        SourceFilesystem = existing.Manifest.SourceFilesystem,
                        PublicationGeneration = generation.Value,
                        ClientVersion = existing.Manifest.ClientVersion,
                    };

                    byte[] encoded;
                    using (var signer = RepositorySigner.Create(repository.Credential, generation))
                    {
                        encoded = SnapshotManifestCodec.Encode(
                            snapshot, signer.Sign(SnapshotManifestCodec.EncodeForSigning(snapshot)));
                    }

                    await builder.WriteStandaloneSnapshotAsync(
                        snapshot, encoded, intentSequence: 9000 + (ulong)index, CancellationToken.None);
                }
            }
        }

        var surveyed = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(
            StateDirectory, $"sequence-{Convert.ToHexStringLower(repository.RepositoryId.ToArray())}.txt")));
        await SetArchive.WithStoreAsync(ArchivesRoot, StateDirectory, SetId, set => SnapshotDeletion.RequestAsync(
            set, repository, Writer, sequence, [.. surveyed.Snapshots.Take(Requested)], "survey-read-ahead",
            (ulong)Day1.AddDays(1).ToUnixTimeMilliseconds(), CancellationToken.None, opened.Reclaim));
    }

    /// <summary>
    /// Reads under <c>tombstones/</c> through one store and every other read
    /// through another, so each counts the reads of its own.
    /// </summary>
    private sealed class RequestsApartStore(IObjectStore tombstones, IObjectStore rest) : IObjectStore
    {
        public StoreCapabilities Capabilities => rest.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            rest.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            key.Value.StartsWith("tombstones/", StringComparison.Ordinal)
                ? tombstones.OpenReadAsync(key, range, cancellationToken)
                : rest.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            rest.PutAsync(key, openContent, conditions, cancellationToken);

        public IAsyncEnumerable<ObjectEntry> ListAsync(ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
            rest.ListAsync(prefix, options, cancellationToken);

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            rest.DeleteAsync(key, conditions, cancellationToken);
    }
}
