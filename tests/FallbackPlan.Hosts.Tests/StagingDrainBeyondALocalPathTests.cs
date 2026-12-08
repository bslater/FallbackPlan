using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A converted set whose destinations are a peer or an object store has its
/// staging archive retired once they hold what it held (ADR-0233 §2), as a
/// set beside a local path has. An object store is listed, as a local path
/// is. A peer is not listed by anything but a push, so the keys it declared
/// holding when the pass's own push to it ended, with a receipt that verified,
/// are what it is taken to hold. The retirement command makes no push, so for
/// a set beside a peer it says the pass retires the archive. Establishes
/// FR-DEST-016's automatic retirement beside a peer and an object store.
/// </summary>
[TestClass]
public sealed class StagingDrainBeyondALocalPathTests : IAsyncDisposable
{
    private const string Bucket = "family-backups";

    private readonly HostHarness _harness = new();
    private readonly string _peersRoot = Path.Combine(Path.GetTempPath(), "fbp-drain-peer", Guid.NewGuid().ToString("n"));
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly S3CompatibleTestServer _store = new();
    private LoopbackPeer? _friend;

    private CancellationToken Timeout => _timeout.Token;

    private string StagingPath => Path.Combine(_harness.ArchivesRoot, _harness.DocsSetId);

    private string Retired => $"staging-retired:{_harness.DocsSetId}";

    private LoopbackPeer Friend => _friend ?? throw new InvalidOperationException("no peer started");

    [TestMethod]
    public async Task APass_RetiresAPeerOnlySetsStagingArchive_OnceThePeerHoldsWhatItHeld()
    {
        // The first backup reached the peer while the set staged, so the
        // converting pass finds it declared there; the second it sends.
        var first = await StageABackupAsync(Destination.Peer, shipped: true);
        CollectionAssert.IsSubsetOf(first, Friend.Blobs(), "the premise: the first backup reached the peer as the set staged");
        _harness.WriteSourceFile("docs/later.bin", new string('n', 40_000));
        var staged = await StageABackupAsync(Destination.Peer);
        Assert.IsTrue(staged.Except(first).Any(), "the premise: the second backup staged blobs the peer lacks");

        await using var runtime = await StartAsync(converts: true, Destination.Peer);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsFalse(Directory.Exists(StagingPath), "a staging archive the peer holds is retired by the pass");
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Retired));
        CollectionAssert.IsSubsetOf(staged, Friend.Blobs(), "every blob staging held is at the peer");
    }

    [TestMethod]
    public async Task APass_RetiresAStoreOnlySetsStagingArchive_OnceTheStoreHoldsWhatItHeld()
    {
        var staged = await StageABackupAsync(Destination.Store);

        await using var runtime = await StartAsync(converts: true, Destination.Store);
        await StoreCredentialAsync(runtime);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsFalse(Directory.Exists(StagingPath), "a staging archive the store holds is retired by the pass");
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Retired));
        CollectionAssert.IsSubsetOf(staged, StoreBlobs(), "every blob staging held is at the store");
    }

    [TestMethod]
    public async Task AStoreThatLostABlobTheHistoryNeeds_KeepsTheStagingArchive()
    {
        var staged = await StageABackupAsync(Destination.Store);

        // A person's flip, seeded by the pass: the command is what retires it.
        WriteConfiguration(Destination.Store, directShip: true);
        await using var runtime = await StartAsync(converts: false, Destination.Store, write: false);
        await StoreCredentialAsync(runtime);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        var lost = staged.First(key => key.StartsWith("blobs/data/", StringComparison.Ordinal));
        var held = Assert.ContainsSingle(_store.KeysIn(Bucket).Where(key => key.EndsWith(lost, StringComparison.Ordinal)));
        _store.Remove(Bucket, held);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(new RetireStagingCommand("docs"), Timeout), out var refused);

        Assert.AreEqual(ServiceErrorReason.Refused, refused.Reason);
        Assert.Contains(lost, refused.Message, StringComparison.Ordinal);
        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));
    }

    [TestMethod]
    public async Task APeerThatDeclaredLessThanTheHistoryNeeds_KeepsTheStagingArchive()
    {
        var staged = await StageABackupAsync(Destination.Peer);
        WriteConfiguration(Destination.Peer, directShip: true);
        await using var runtime = await StartAsync(converts: false, Destination.Peer, write: false);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        var lost = staged.First(key => key.StartsWith("blobs/data/", StringComparison.Ordinal));
        var configuration = runtime.Configuration;
        var set = configuration.BackupSets.Single();

        var (refusal, _) = await StagingRetirement.RetireAsync(
            runtime, configuration, set,
            new Dictionary<string, IReadOnlySet<string>>
            {
                ["friend"] = Friend.Blobs().Where(key => key != lost).ToHashSet(StringComparer.Ordinal),
            },
            Timeout);

        Assert.IsNotNull(refusal, "a blob the peer did not declare is one staging may hold alone");
        Assert.Contains(lost, refusal.Message, StringComparison.Ordinal);
        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));

        var (retired, _) = await StagingRetirement.RetireAsync(
            runtime, configuration, set,
            new Dictionary<string, IReadOnlySet<string>>
            {
                ["friend"] = Friend.Blobs().ToHashSet(StringComparer.Ordinal),
            },
            Timeout);

        Assert.IsNull(retired, retired?.Message);
        Assert.IsFalse(Directory.Exists(StagingPath));
    }

    [TestMethod]
    public async Task TheRetirementCommand_SaysThePassRetiresAPeerSetsStagingArchive()
    {
        await StageABackupAsync(Destination.Peer);
        WriteConfiguration(Destination.Peer, directShip: true);
        await using var runtime = await StartAsync(converts: false, Destination.Peer, write: false);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(new RetireStagingCommand("docs"), Timeout), out var refused);

        Assert.AreEqual(ServiceErrorReason.Refused, refused.Reason);
        Assert.Contains("'friend'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("pass", refused.Message, StringComparison.Ordinal);
        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));
    }

    private enum Destination
    {
        Peer,
        Store,
    }

    /// <summary>A backup made the old way, into the staging archive.</summary>
    /// <param name="destination">Where the set ships.</param>
    /// <param name="shipped">Whether a pass of the staging set then ships it, as one did before the upgrade.</param>
    /// <returns>Each blob the staging archive holds, by its key from <c>blobs/</c> on.</returns>
    private async Task<List<string>> StageABackupAsync(Destination destination, bool shipped = false)
    {
        _harness.WriteSourceFile("docs/report.txt", "backed up while the set staged");
        _harness.WriteSourceFile("docs/large.bin", new string('l', 40_000));
        await using var before = await StartAsync(converts: false, destination);
        var outcome = await Scheduler.Enqueue(
                before, before.Configuration.BackupSets.Single(), DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        if (shipped)
        {
            var pass = await Scheduler.RunPassAsync(before, DateTimeOffset.Now.AddMinutes(2), Timeout);
            await pass.Transfers.WaitAsync(Timeout);
        }

        var blobs = Path.Combine(StagingPath, "blobs");
        List<string> staged =
        [
            .. Directory.GetFiles(blobs, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(StagingPath, path).Replace('\\', '/')),
        ];
        Assert.IsTrue(staged.Any(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)), "the premise: data was staged");
        return staged;
    }

    private async Task<ServiceRuntime> StartAsync(bool converts, Destination destination, bool write = true)
    {
        if (destination == Destination.Peer)
        {
            _friend ??= LoopbackPeer.Start("friend", Path.Combine(_peersRoot, "friend"));
        }
        else
        {
            _store.CreateBucket(Bucket);
        }

        if (write)
        {
            WriteConfiguration(destination, directShip: false);
        }

        await _harness.SetupAsync();
        if (destination == Destination.Peer)
        {
            PeerGrantStore.Open(_harness.StateDirectory).Pin(
                new PeerGrant(Friend.Identity, "friend", PeerRole.StoresForUs, PeerTerms.None, 1_722_600_000_000));
            Friend.Admit(_harness.StateDirectory);
        }

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ConvertsStagingSets = converts,
            },
            Timeout);
    }

    private void WriteConfiguration(Destination destination, bool directShip)
    {
        DestinationConfiguration declared = destination == Destination.Peer
            ? new()
            {
                Id = new string('1', 32),
                Name = "friend",
                Kind = DestinationKind.Peer,
                Fingerprint = Friend.Fingerprint,
                Endpoint = $"{Friend.Endpoint.Address}:{Friend.Endpoint.Port}",
            }
            : new()
            {
                Id = "c10dc10dc10dc10dc10dc10dc10dc10d",
                Name = "cloud",
                Kind = DestinationKind.S3,
                Endpoint = _store.Origin.ToString(),
                Bucket = Bucket,
                Region = S3CompatibleTestServer.DefaultRegion,
                Prefix = "site-a",
            };
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = [declared],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [new() { Ref = declared.Name }],
                    DirectShip = directShip,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task StoreCredentialAsync(ServiceRuntime runtime)
    {
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), Timeout), out var description);
        var envelope = WriteOnlyProvisioning.SealAccessKeySecret(
            Convert.FromHexString(description.RestoreGrantRecipient!), "cloud", _store.AccessKeyId, _store.SecretAccessKey);
        var stored = await handler.ExecuteAsync(
            new SetDestinationCredentialsCommand("cloud", _store.AccessKeyId, Convert.ToHexStringLower(envelope)), Timeout);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(stored, (stored as ServiceError)?.Message);
    }

    private List<string> StoreBlobs() =>
        [.. _store.KeysIn(Bucket)
            .Where(key => key.Contains("/blobs/", StringComparison.Ordinal))
            .Select(key => key[(key.IndexOf("/blobs/", StringComparison.Ordinal) + 1)..])];

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_friend is { } friend)
        {
            await friend.DisposeAsync();
        }

        await _store.DisposeAsync();
        _timeout.Dispose();
        _harness.Dispose();
        try
        {
            if (Directory.Exists(_peersRoot))
            {
                Directory.Delete(_peersRoot, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }
}
