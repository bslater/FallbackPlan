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
        // The pass that first seeds the peer leaves the archive standing, a
        // run being live. Every run fails before it publishes, so no backup
        // joins the history the archive is checked against. The peer loses
        // one blob staging held, so the next pass's push finds the rest
        // declared there and sends that one: the archive goes on what the
        // peer held and what it was sent.
        var staged = await StageABackupAsync(Destination.Peer);
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        var held = 0;
        await using var runtime = await StartAsync(
            converts: true,
            Destination.Peer,
            enteredScanning: async (_, token) =>
            {
                if (Interlocked.Exchange(ref held, 1) == 0)
                {
                    entered.Release();
                    await release.WaitAsync(token);
                }

                throw new IOException("the source went away under the run");
            });
        var run = Scheduler.Enqueue(
            runtime, runtime.Configuration.BackupSets.Single(), DateTimeOffset.Now, userInitiated: true);
        try
        {
            await entered.WaitAsync(Timeout);
            var seeding = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
            await seeding.Transfers.WaitAsync(Timeout);
            CollectionAssert.IsSubsetOf(staged, Friend.Blobs(), "the premise: the first pass seeded the peer");
            Assert.IsTrue(Directory.Exists(StagingPath), "the premise: the live run held the archive back");
        }
        finally
        {
            release.Release();
        }

        Assert.AreNotEqual("ran", (await run.WaitAsync(Timeout)).Outcome, "the premise: the run published nothing");
        Friend.Lose(staged.First(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)));

        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(3), Timeout);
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

    /// <summary>A backup an older build made into the staging archive.</summary>
    /// <param name="destination">Where the set ships.</param>
    /// <returns>Each blob the staging archive holds, by its key from <c>blobs/</c> on.</returns>
    private async Task<List<string>> StageABackupAsync(Destination destination)
    {
        _harness.WriteSourceFile("docs/report.txt", "backed up while the set staged");
        _harness.WriteSourceFile("docs/large.bin", new string('l', 40_000));
        await PrepareAsync(destination, write: true);
        var staged = await OlderBuildStaging.BackUpAsync(_harness);
        Assert.IsTrue(staged.Any(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)), "the premise: data was staged");
        return staged;
    }

    private async Task PrepareAsync(Destination destination, bool write)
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
    }

    private async Task<ServiceRuntime> StartAsync(
        bool converts,
        Destination destination,
        bool write = true,
        Func<string, CancellationToken, ValueTask>? enteredScanning = null)
    {
        await PrepareAsync(destination, write);
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ConvertsStagingSets = converts,
                EnteredScanning = enteredScanning,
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
