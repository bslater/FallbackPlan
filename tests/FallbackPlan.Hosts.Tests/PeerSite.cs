using System.Net;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Protocol;
using FallbackPlan.Recovery;
using FallbackPlan.Repository;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// One household in a test of several: a live service over its own
/// <see cref="HostHarness"/>, a listener serving invites, commands and
/// replication on one socket as <c>AgentHost</c> wires it, and the local
/// command surface its operator uses. Pairing goes by spoken invite and
/// configuration over the contract, so nothing the sites share is anything
/// the product would not have them share.
/// </summary>
internal sealed class PeerSite : IAsyncDisposable
{
    private readonly PeerKeypair _keypair;
    private readonly PeerGrantStore _grants;
    private readonly ServiceCommandHandler _remote;
    private readonly CancellationToken _cancellationToken;
    private RemoteServiceListener? _listener;

    private PeerSite(HostHarness harness, ServiceRuntime runtime, CancellationToken cancellationToken)
    {
        Harness = harness;
        Runtime = runtime;
        _cancellationToken = cancellationToken;
        _keypair = PeerKeypairStore.Open(harness.StateDirectory);
        _grants = PeerGrantStore.Open(harness.StateDirectory);
        _listener = Listen(new IPEndPoint(IPAddress.Loopback, 0));
        Port = _listener.Endpoint.Port;

        var binding = RemoteBindingState.On(_listener.Endpoint.ToString());
        _remote = new ServiceCommandHandler(runtime, binding, CallerScope.Remote);
        Operator = new ServiceCommandHandler(runtime, binding, CallerScope.Local);
        _listener.Bind(_remote);
    }

    public HostHarness Harness { get; }

    public ServiceRuntime Runtime { get; }

    /// <summary>The command surface this site's own operator reaches over the local binding.</summary>
    public ServiceCommandHandler Operator { get; }

    /// <summary>The loopback port the listener holds, kept across an outage so peers find it again.</summary>
    public int Port { get; }

    public string Fingerprint => _keypair.Identity.Fingerprint;

    /// <summary>
    /// Sets the installation up and starts its service and listener. The
    /// "docs" set's repository is made at its first backup, as a new set's
    /// is: it ships straight to its destinations and stages nothing
    /// (ADR-0233).
    /// </summary>
    public static async Task<PeerSite> StartAsync(
        HostHarness harness, CancellationToken cancellationToken, int? checkpointThreshold = null)
    {
        await harness.SetupAsync();
        var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = harness.ArchivesRoot,
                StateDirectory = harness.StateDirectory,
                CheckpointThresholdOverride = checkpointThreshold,
            },
            cancellationToken);
        return new PeerSite(harness, runtime, cancellationToken);
    }

    /// <summary>
    /// Pairs this site to store at <paramref name="destination"/>: the
    /// destination's operator issues an invite, this site's enters it, and the
    /// pairing result becomes a peer destination named <paramref name="name"/>.
    /// </summary>
    public async Task PairToStoreAtAsync(PeerSite destination, string name)
    {
        Assert.IsInstanceOfType<PairingInviteResult>(
            await destination.Operator.ExecuteAsync(
                new CreatePairingInviteCommand($"guest of {name}", "stores-here", QuotaBytes: null, TimeToLiveMinutes: 60),
                _cancellationToken),
            out var invite);
        Assert.IsInstanceOfType<PairingCompletedResult>(
            await Operator.ExecuteAsync(
                new PairWithInviteCommand(invite.Code, "127.0.0.1", destination.Port, name), _cancellationToken),
            out var paired);
        Assert.AreEqual(destination.Fingerprint, paired.Fingerprint);

        Assert.IsInstanceOfType<AcknowledgedResult>(await Operator.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                Id: null, Name: name, Kind: "peer", Path: null,
                Fingerprint: paired.Fingerprint, Endpoint: $"127.0.0.1:{destination.Port}")),
            _cancellationToken));
    }

    /// <summary>
    /// Declares the "docs" set over this site's sources, copied to
    /// <paramref name="destinations"/>. Saving it queues its first capture
    /// (ADR-0047), and a completed capture fans out on its own.
    /// </summary>
    public async Task DeclareDocsAsync(params string[] destinations) =>
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await Operator.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                Harness.DocsSetId, "docs", Harness.SourceRoot, Schedule: null, [], [], destinations)),
            _cancellationToken));

    public Task WaitForFirstBackupAsync() => WaitForAsync(() => Runtime.Jobs.Jobs.Any(job =>
        job.BackupSetId == Harness.DocsSetId && job.State == JobState.Complete));

    /// <summary>
    /// Waits until <paramref name="destination"/> holds, and has proved it
    /// holds, a publication later than <paramref name="after"/>.
    /// </summary>
    public async Task<DestinationSyncRecord> WaitForProvenAsync(string destination, ulong after = 0)
    {
        // The verification stamps land with the in-sync write, so the wait
        // watches for the proven state, not merely the synced one.
        //
        // A backup's own fan-out is coalesced away when the pair's previous
        // sync has stamped the ledger and not yet let the pair go, and the
        // scheduler's next pass is what catches that up. This harness runs no
        // pass, so once no sync of the pair has been queued or running for a
        // while, the wait asks for the one the pass would.
        var job = FanOut.JobIdFor(Harness.DocsSetId, destination);
        var idlePolls = 0;
        while (!(Runtime.DestinationSync.Find(Harness.DocsSetId, destination) is
            { State: DestinationSyncState.InSync, VerifiedAt: not null } row
            && row.SyncedSequence > after
            && row.VerifiedSequence == row.SyncedSequence))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            idlePolls = Runtime.Queue.IsActive(job) ? 0 : idlePolls + 1;
            if (idlePolls == CatchUpAfterIdlePolls)
            {
                await Operator.ExecuteAsync(new SyncCommand("docs", destination), _cancellationToken);
                idlePolls = 0;
            }

            await Task.Delay(50, _cancellationToken);
        }

        return Runtime.DestinationSync.Find(Harness.DocsSetId, destination)!;
    }

    /// <summary>
    /// How many polls with no sync of the pair queued or running pass before
    /// <see cref="WaitForProvenAsync"/> asks for one: long enough that a
    /// backup's own fan-out has been queued if it is going to be.
    /// </summary>
    private const int CatchUpAfterIdlePolls = 40;

    /// <summary>Commands a backup of "docs" and waits for the job to complete.</summary>
    public async Task RunBackupAsync()
    {
        // Subscribed before the backup is commanded, so the completion cannot
        // pass unseen between the command and the watch.
        var progress = Runtime.Progress.WatchAsync(_cancellationToken);
        var watching = Task.Run(
            async () =>
            {
                await foreach (var observation in progress)
                {
                    if (observation.Progress.State == JobState.Complete)
                    {
                        return;
                    }
                }
            },
            _cancellationToken);

        Assert.IsInstanceOfType<JobAcceptedResult>(
            await Operator.ExecuteAsync(new RunBackupCommand("docs", Full: false), _cancellationToken));
        await watching;
    }

    /// <summary>Takes the listener away, as a site that has gone offline.</summary>
    public async Task GoOfflineAsync()
    {
        Assert.IsNotNull(_listener, "the site is already offline");
        await _listener.DisposeAsync();
        _listener = null;
    }

    /// <summary>Brings the listener back on the port the site's peers paired with.</summary>
    public void ComeBackOnline()
    {
        Assert.IsNull(_listener, "the site is already online");
        _listener = Listen(new IPEndPoint(IPAddress.Loopback, Port));
        _listener.Bind(_remote);
    }

    /// <summary>The replica this site holds of <paramref name="owner"/>'s "docs" set.</summary>
    /// <remarks>
    /// Which directory holds which owner is the listener's business (03 §8);
    /// the replica of a set is the one holding its descriptor, byte for byte,
    /// as the set's metadata store holds it.
    /// </remarks>
    public string ReplicaOf(PeerSite owner)
    {
        var descriptor = File.ReadAllBytes(Path.Combine(owner.Harness.MetadataPath, RepositoryLifecycle.DescriptorKey.Value));
        return Assert.ContainsSingle(Replicas().Where(replica =>
            File.Exists(Path.Combine(replica, RepositoryLifecycle.DescriptorKey.Value))
            && File.ReadAllBytes(Path.Combine(replica, RepositoryLifecycle.DescriptorKey.Value)).AsSpan().SequenceEqual(descriptor)));
    }

    /// <summary>Every replica this site holds for others.</summary>
    public IReadOnlyList<string> Replicas()
    {
        var root = Path.Combine(Harness.StateDirectory, "replicas");
        return Directory.Exists(root) ? Directory.GetDirectories(root) : [];
    }

    /// <summary>
    /// The snapshots the recovery tool lists in <paramref name="replicaPath"/>
    /// under this site's passphrase, or the failed invocation's exit code.
    /// </summary>
    public async Task<(int ExitCode, IReadOnlyList<string> Snapshots, string Error)> ListSnapshotsInAsync(string replicaPath)
    {
        var listing = await HostHarness.RunAsync(
            RecoveryHost.RunAsync,
            "snapshots", "--repo", replicaPath, "--passphrase-env", Harness.PassphraseVariable);
        var snapshots = listing.ExitCode != 0
            ? []
            : listing.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
                .ToList();
        return (listing.ExitCode, snapshots, listing.Error);
    }

    /// <summary>Restores one snapshot of <paramref name="replicaPath"/> with the recovery tool and this site's passphrase alone.</summary>
    public async Task<string> RecoverFromAsync(string replicaPath, string snapshot, string name)
    {
        var output = Path.Combine(Harness.WorkPath, name);
        var restore = await HostHarness.RunAsync(
            RecoveryHost.RunAsync,
            "restore", "--repo", replicaPath, "--passphrase-env", Harness.PassphraseVariable,
            "--snapshot", snapshot, "--output", output);
        Assert.AreEqual(0, restore.ExitCode, restore.Error);
        return output;
    }

    public async ValueTask DisposeAsync()
    {
        if (_listener is not null)
        {
            await _listener.DisposeAsync();
        }

        await Runtime.DisposeAsync();
        _keypair.Dispose();
    }

    /// <summary>
    /// Every object of the store at <paramref name="root"/> but the staging-only
    /// planes (tombstones, leases), which never cross to a copy.
    /// </summary>
    public static async Task<Dictionary<string, byte[]>> ReadReplicableAsync(string root, CancellationToken cancellationToken)
    {
        var store = new LocalFileSystemObjectStore(root);
        Dictionary<string, byte[]> objects = [];
        await foreach (var entry in store.ListAsync(ObjectPrefix.All, ListOptions.Default, cancellationToken))
        {
            if (entry.Key.Value.StartsWith("tombstones/", StringComparison.Ordinal)
                || entry.Key.Value.StartsWith("leases/", StringComparison.Ordinal))
            {
                continue;
            }

            using var read = await store.OpenReadAsync(entry.Key, range: null, cancellationToken);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, cancellationToken);
            objects[entry.Key.Value] = buffer.ToArray();
        }

        return objects;
    }

    /// <summary>
    /// The replica holds exactly the set's metadata store, byte for byte, and
    /// beside it the data blobs, which a set that ships straight to its
    /// destinations keeps nowhere here (ADR-0046, ADR-0233).
    /// </summary>
    public static Task AssertReplicaMatchesAsync(string metadataPath, string replicaPath, CancellationToken cancellationToken) =>
        AssertReplicaMatchesAsync(metadataPath, replicaPath, "blobs/data/", cancellationToken);

    /// <summary>
    /// The replica holds exactly the set's records, byte for byte: every
    /// object but the blobs, which a caller compares itself where a deletion
    /// let a blob go at the peer whose copy here waits for the sweep.
    /// </summary>
    public static Task AssertReplicaRecordsMatchAsync(string metadataPath, string replicaPath, CancellationToken cancellationToken) =>
        AssertReplicaMatchesAsync(metadataPath, replicaPath, "blobs/", cancellationToken);

    private static async Task AssertReplicaMatchesAsync(
        string metadataPath, string replicaPath, string beside, CancellationToken cancellationToken)
    {
        var metadata = (await ReadReplicableAsync(metadataPath, cancellationToken))
            .Where(pair => !pair.Key.StartsWith(beside, StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var replica = await ReadReplicableAsync(replicaPath, cancellationToken);
        var beyondData = replica.Where(pair => !pair.Key.StartsWith(beside, StringComparison.Ordinal)).ToList();

        Assert.AreEqual(metadata.Count, beyondData.Count,
            $"replica holds {beyondData.Count} object(s) beside its data; the metadata store holds {metadata.Count}. "
            + $"Only here: {string.Join(", ", metadata.Keys.Where(key => !replica.ContainsKey(key)))}. "
            + $"Only there: {string.Join(", ", beyondData.Select(pair => pair.Key).Where(key => !metadata.ContainsKey(key)))}");
        foreach (var (key, bytes) in metadata)
        {
            Assert.IsTrue(replica.TryGetValue(key, out var copied), $"replica lacks {key}");
            Assert.IsTrue(bytes.AsSpan().SequenceEqual(copied), $"replica differs at {key}");
        }

        Assert.IsNotEmpty(DataBlobs(replica), "the replica holds no data");
    }

    /// <summary>The data blobs of a store's object map, by key.</summary>
    public static Dictionary<string, byte[]> DataBlobs(Dictionary<string, byte[]> objects) =>
        objects.Where(pair => pair.Key.StartsWith("blobs/data/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    /// <summary>Locates a restored file by name, wherever the executor placed the run under its root.</summary>
    public static string? FindFile(string root, string fileName)
    {
        var found = Directory.GetFiles(root, fileName, SearchOption.AllDirectories);
        return found.Length == 1 ? found[0] : null;
    }

    /// <summary>Holds a restored file byte-identical to what was captured.</summary>
    public static async Task AssertFileRestoredAsync(string restoredRoot, string fileName, byte[] expected)
    {
        var path = FindFile(restoredRoot, fileName);
        Assert.IsNotNull(path, $"{fileName} did not restore under {restoredRoot}");
        var actual = await File.ReadAllBytesAsync(path);
        Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), $"{fileName} did not restore byte-identical");
    }

    /// <summary>Writes a source file of raw bytes the "docs" set will capture.</summary>
    public string WriteSourceBytes(string relativePath, byte[] content)
    {
        var full = Path.Combine(Harness.SourceRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    /// <summary>Bytes no compressor shrinks and no two seeds share, reproducible from the seed.</summary>
    public static byte[] Noise(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    public async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(50, _cancellationToken);
        }
    }

    private RemoteServiceListener Listen(IPEndPoint endpoint) => RemoteServiceListener.Start(
        _keypair, _grants, endpoint, "fallbackplan-agent/test",
        log: null, replicationStateDirectory: Harness.StateDirectory,
        owners: Runtime.ReplicaOwners, notices: Runtime.Notices);
}
