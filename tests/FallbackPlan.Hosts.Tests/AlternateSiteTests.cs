using System.Net;
using System.Net.Sockets;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Protocol;
using FallbackPlan.Recovery;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The alternative-site story, whole, as an operator lives it: two live
/// services; pairing by spoken invite over the command surface (ADR-0030
/// Amendment 4); the destination and the set configured over the contract
/// (ADR-0037); a commanded backup fanning out to the other site on its own;
/// possession proven by the wire challenge, never assumed; and the claim that
/// justifies all of it — the source machine's archive can be destroyed and the
/// data still comes back, byte-identical and point-in-time, from the other
/// site plus the passphrase alone.
/// </summary>
/// <remarks>
/// One long test rather than nine small ones, deliberately: "an alternative
/// site works" is a chain, and a chain is proven by pulling on the whole of
/// it. Each link still asserts by name, so a break says which link.
/// </remarks>
[TestClass]
public sealed class AlternateSiteTests : IDisposable
{
    private readonly HostHarness _siteOne = new();
    private readonly HostHarness _siteTwo = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    public void Dispose()
    {
        _timeout.Dispose();
        _siteOne.Dispose();
        _siteTwo.Dispose();
    }

    [TestMethod]
    public async Task AlternateSite_PairedByInviteAndBackedUpTo_RestoresTheSourceAfterItsLoss()
    {
        // ---- Site A: the household machine with the data.
        await _siteOne.SetupAsync();
        var originalNotes = "the original notes";
        _siteOne.WriteSourceFile("notes.txt", originalNotes);
        _siteOne.WriteSourceFile("nested/data.bin", new string('é', 4_096) + "binary-ish payload");
        _siteOne.WriteSourceFile("photos/beach.jpg", new string('p', 64_000));

        // ---- Site B: the other household — a full live service, its listener
        // serving invites, commands and replication on one socket.
        await _siteTwo.SetupAsync();
        await using var runtimeTwo = await StartAsync(_siteTwo);
        using var keypairTwo = PeerKeypairStore.Open(_siteTwo.StateDirectory);
        var grantsTwo = PeerGrantStore.Open(_siteTwo.StateDirectory);
        await using var listener = RemoteServiceListener.Start(
            keypairTwo, grantsTwo, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
            replicationStateDirectory: _siteTwo.StateDirectory);
        var handlerTwo = new ServiceCommandHandler(
            runtimeTwo, RemoteBindingState.On(listener.Endpoint.ToString()));
        listener.Bind(handlerTwo);

        // ---- The invite: site B's operator approves by issuing; site A's by
        // entering. Nothing else coordinates the two sites.
        Assert.IsInstanceOfType<PairingInviteResult>(
            await handlerTwo.ExecuteAsync(
                new CreatePairingInviteCommand("site-a laptop", "stores-here", QuotaBytes: null, TimeToLiveMinutes: 60),
                _timeout.Token),
            out var invite);

        await using var runtimeOne = await StartAsync(_siteOne);
        var handlerOne = new ServiceCommandHandler(runtimeOne, RemoteBindingState.Off);

        Assert.IsInstanceOfType<PairingCompletedResult>(
            await handlerOne.ExecuteAsync(
                new PairWithInviteCommand(invite.Code, "127.0.0.1", listener.Endpoint.Port, "site-b"),
                _timeout.Token),
            out var paired);
        Assert.AreEqual(keypairTwo.Identity.Fingerprint, paired.Fingerprint);

        // ---- Configuration, entirely over the contract (ADR-0037): the peer
        // destination from the pairing result, then the set that uses it.
        Assert.IsInstanceOfType<AcknowledgedResult>(await handlerOne.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                Id: null, Name: "site-b", Kind: "peer", Path: null,
                Fingerprint: paired.Fingerprint, Endpoint: $"127.0.0.1:{listener.Endpoint.Port}")),
            _timeout.Token));

        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handlerOne.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _siteOne.DocsSetId, "docs", _siteOne.SourceRoot, Schedule: null, [], [], ["site-b"])),
            _timeout.Token));

        // ---- Backup №1 is the save itself (ADR-0047): creating the set
        // queued its first capture, and no sync command follows either — a
        // completed backup fans out to its destinations on its own. The
        // alternative-site claim includes that nobody has to remember to do
        // any of this.
        await WaitForAsync(() => runtimeOne.Jobs.Jobs.Any(job =>
            job.BackupSetId == _siteOne.DocsSetId && job.State == JobState.Complete));
        await WaitForAsync(() =>
            runtimeOne.DestinationSync.Find(_siteOne.DocsSetId, "site-b") is
            {
                State: DestinationSyncState.InSync,
                // The verification stamps land in a write after the in-sync
                // one, so the wait watches for the proven state, not merely
                // the synced one.
                VerifiedAt: not null,
            });

        // ---- Possession is proven, not assumed: the sync's keyed range
        // challenge (peer-protocol 04) stamped the ledger, and the status a
        // person reads derives from exactly that.
        var ledger = runtimeOne.DestinationSync.Find(_siteOne.DocsSetId, "site-b")!;
        Assert.IsNotNull(ledger.VerifiedAt, "the wire challenge must have run with the sync");
        Assert.AreEqual(ledger.SyncedSequence, ledger.VerifiedSequence, "verified for what was last sent");
        Assert.IsGreaterThanOrEqualTo(1, ledger.VerifiedObjects);

        Assert.IsInstanceOfType<StatusResult>(
            await handlerOne.ExecuteAsync(new GetStatusCommand(), _timeout.Token), out var status);
        var row = Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);
        Assert.AreEqual("site-b", row.Name);
        Assert.AreEqual("in-sync", row.State);
        Assert.AreEqual("proven", row.Verification);

        // ---- The replica on site B holds the set's records, byte for byte,
        // and its data, which site A keeps nowhere: the set ships straight to
        // site B (ADR-0233).
        var replicaPath = Directory.GetDirectories(Path.Combine(_siteTwo.StateDirectory, "replicas")).Single();
        await PeerSite.AssertReplicaMatchesAsync(_siteOne.MetadataPath, replicaPath, _timeout.Token);

        // ---- The incremental leg: the delta of a changed file and a new one
        // catches up the same unattended way.
        var editedNotes = "the notes, edited after the first backup";
        _siteOne.WriteSourceFile("notes.txt", editedNotes);
        _siteOne.WriteSourceFile("added-later.txt", "a file the first snapshot never saw");
        var syncedBefore = ledger.SyncedSequence;

        // The sync records its proof before its session closes and its job
        // leaves the queue. A backup that finished in that tail would have its
        // own sync coalesced into the one ending, and this runtime runs no
        // scheduler pass to catch it up: wait until the pair's job identity is
        // free.
        await WaitForAsync(() => !runtimeOne.Queue.IsActive(FanOut.JobIdFor(_siteOne.DocsSetId, "site-b")));

        await RunBackupAndWaitAsync(runtimeOne, handlerOne);
        await WaitForAsync(() =>
            runtimeOne.DestinationSync.Find(_siteOne.DocsSetId, "site-b") is
            { State: DestinationSyncState.InSync, VerifiedAt: not null } refreshed
            && refreshed.SyncedSequence > syncedBefore
            && refreshed.VerifiedSequence == refreshed.SyncedSequence);
        await PeerSite.AssertReplicaMatchesAsync(_siteOne.MetadataPath, replicaPath, _timeout.Token);

        // ---- The drill that justifies the feature: site A is gone. Its
        // runtime stops and its records are deleted; what remains is the
        // passphrase and the other site.
        await runtimeOne.DisposeAsync();
        Directory.Delete(_siteOne.MetadataPath, recursive: true);
        Assert.IsFalse(Directory.Exists(_siteOne.ArchivesRoot), "the set staged nothing here to delete");

        var listing = await HostHarness.RunAsync(
            RecoveryHost.RunAsync,
            "snapshots", "--repo", replicaPath, "--passphrase-env", _siteOne.PassphraseVariable);
        Assert.AreEqual(0, listing.ExitCode, listing.Error);
        var snapshots = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
            .ToList();
        Assert.HasCount(2, snapshots, "both points in time crossed to the alternative site");

        // Newest first or oldest first — decide from the content itself:
        // restore both and let notes.txt say which snapshot each one is.
        var restoredA = await RestoreFromReplicaAsync(replicaPath, snapshots[0], "recovered-a");
        var restoredB = await RestoreFromReplicaAsync(replicaPath, snapshots[1], "recovered-b");
        var (latest, earliest) = File.Exists(FindFile(restoredA, "added-later.txt"))
            ? (restoredA, restoredB)
            : (restoredB, restoredA);

        // The current state of the source, byte-identical from site B alone.
        await AssertFileRestoredAsync(latest, "notes.txt", System.Text.Encoding.UTF8.GetBytes(editedNotes));
        await AssertFileRestoredAsync(
            latest, "data.bin",
            System.Text.Encoding.UTF8.GetBytes(new string('é', 4_096) + "binary-ish payload"));
        await AssertFileRestoredAsync(latest, "beach.jpg", System.Text.Encoding.UTF8.GetBytes(new string('p', 64_000)));
        await AssertFileRestoredAsync(latest, "added-later.txt",
            System.Text.Encoding.UTF8.GetBytes("a file the first snapshot never saw"));

        // And point-in-time: the first snapshot still says what the file said
        // then, and does not hold what did not exist yet.
        await AssertFileRestoredAsync(earliest, "notes.txt", System.Text.Encoding.UTF8.GetBytes(originalNotes));
        Assert.IsNull(FindFile(earliest, "added-later.txt"),
            "the earlier point in time must not contain the later file");

        // ---- Bookkeeping honesty on site B: the invite that started all of
        // this is spent, attributed to site A.
        using var keypairOne = PeerKeypairStore.Open(_siteOne.StateDirectory);
        Assert.IsInstanceOfType<PairingInvitesResult>(
            await handlerTwo.ExecuteAsync(new ListPairingInvitesCommand(), _timeout.Token), out var invites);
        Assert.AreEqual(keypairOne.Identity.Fingerprint, Assert.ContainsSingle(invites.Invites).ConsumedBy);
    }

    [TestMethod]
    public async Task AlternateSite_OfflineWhenABackupIsAsked_RefusesIt_AndTheNextBackupReachesItWhenItReturns()
    {
        await _siteOne.SetupAsync();
        _siteOne.WriteSourceFile("notes.txt", "before the outage");

        await _siteTwo.SetupAsync();
        await using var runtimeTwo = await StartAsync(_siteTwo);
        using var keypairTwo = PeerKeypairStore.Open(_siteTwo.StateDirectory);
        var grantsTwo = PeerGrantStore.Open(_siteTwo.StateDirectory);

        var listener = RemoteServiceListener.Start(
            keypairTwo, grantsTwo, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
            replicationStateDirectory: _siteTwo.StateDirectory);
        var handlerTwo = new ServiceCommandHandler(
            runtimeTwo, RemoteBindingState.On(listener.Endpoint.ToString()));
        listener.Bind(handlerTwo);

        Assert.IsInstanceOfType<PairingInviteResult>(
            await handlerTwo.ExecuteAsync(
                new CreatePairingInviteCommand("site-a laptop", "stores-here", null, null), _timeout.Token),
            out var invite);

        await using var runtimeOne = await StartAsync(_siteOne);
        var handlerOne = new ServiceCommandHandler(runtimeOne, RemoteBindingState.Off);

        Assert.IsInstanceOfType<PairingCompletedResult>(
            await handlerOne.ExecuteAsync(
                new PairWithInviteCommand(invite.Code, "127.0.0.1", listener.Endpoint.Port, "site-b"),
                _timeout.Token),
            out var paired);

        Assert.IsInstanceOfType<AcknowledgedResult>(await handlerOne.ExecuteAsync(
            new UpsertDestinationCommand(new DestinationDescriptor(
                null, "site-b", "peer", null, paired.Fingerprint, $"127.0.0.1:{listener.Endpoint.Port}")),
            _timeout.Token));
        Assert.IsInstanceOfType<ConfigurationChangeResult>(await handlerOne.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                _siteOne.DocsSetId, "docs", _siteOne.SourceRoot, null, [], [], ["site-b"])),
            _timeout.Token));

        // The save queued the first capture itself (ADR-0047); wait for it
        // and for its fan-out to land.
        await WaitForAsync(() => runtimeOne.Jobs.Jobs.Any(job =>
            job.BackupSetId == _siteOne.DocsSetId && job.State == JobState.Complete));
        await WaitForAsync(() =>
            runtimeOne.DestinationSync.Find(_siteOne.DocsSetId, "site-b")?.State == DestinationSyncState.InSync);

        // The sync records its success before its session closes and its job
        // leaves the queue. A backup that finished in that tail would have its
        // own sync coalesced into the one ending ("already syncing"), and
        // nothing would ever record the outage below: wait until the pair's
        // job identity is free.
        await WaitForAsync(() => !runtimeOne.Queue.IsActive(FanOut.JobIdFor(_siteOne.DocsSetId, "site-b")));

        // ---- Site B goes away. Site A keeps no copy of its data, so a
        // backup asked for now has nowhere to write: it is refused, naming
        // site B, and the ledger stops claiming in-sync (ADR-0233 §3).
        var boundPort = listener.Endpoint.Port;
        await listener.DisposeAsync();

        // Gone means refused, and the address stays site B's until it
        // returns: a socket bound to the port and never listening refuses
        // every connection, and holds the port from a listener that asks for
        // any free one, as the test runner's own channels do. Site B comes
        // back listening on that socket, because a new bind of the address
        // once the socket had closed was refused on macOS as already in use.
        using var outage = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        outage.Bind(new IPEndPoint(IPAddress.Loopback, boundPort));

        _siteOne.WriteSourceFile("during-outage.txt", "written while site B was down");
        var set = runtimeOne.Configuration.BackupSets.Single();
        var refused = await Scheduler.Enqueue(runtimeOne, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(_timeout.Token);
        Assert.AreEqual("failed", refused.Outcome, refused.Detail);
        Assert.Contains("site-b", refused.Detail!, StringComparison.Ordinal);
        var offline = runtimeOne.DestinationSync.Find(_siteOne.DocsSetId, "site-b")!;
        Assert.AreNotEqual(DestinationSyncState.InSync, offline.State);
        Assert.IsNotNull(offline.LastError, "an outage is a named failure, not a silent gap");

        // ---- Site B returns on the same address, and the next backup
        // reaches it, the file written while it was down with it.
        var revived = RemoteServiceListener.Listen(
            keypairTwo, grantsTwo, outage, "fallbackplan-agent/test",
            replicationStateDirectory: _siteTwo.StateDirectory);
        await using (revived)
        {
            revived.Bind(handlerTwo);

            var reached = await Scheduler.Enqueue(runtimeOne, set, DateTimeOffset.Now.AddMinutes(1), userInitiated: true)
                .WaitAsync(_timeout.Token);
            Assert.AreEqual("ran", reached.Outcome, reached.Detail);

            var replicaPath = Directory.GetDirectories(Path.Combine(_siteTwo.StateDirectory, "replicas")).Single();
            await PeerSite.AssertReplicaMatchesAsync(_siteOne.MetadataPath, replicaPath, _timeout.Token);
            var listing = await HostHarness.RunAsync(
                RecoveryHost.RunAsync,
                "snapshots", "--repo", replicaPath, "--passphrase-env", _siteOne.PassphraseVariable);
            Assert.AreEqual(0, listing.ExitCode, listing.Error);
            var newest = listing.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])
                .ToList();
            Assert.HasCount(2, newest, "the refused backup left no snapshot, and the next one reached site B");
            var restoredA = await RestoreFromReplicaAsync(replicaPath, newest[0], "after-outage-a");
            var restoredB = await RestoreFromReplicaAsync(replicaPath, newest[1], "after-outage-b");
            Assert.IsTrue(
                FindFile(restoredA, "during-outage.txt") is not null || FindFile(restoredB, "during-outage.txt") is not null,
                "the file written while site B was down reached it with the next backup");
        }
    }

    /// <summary>Commands a backup of "docs" and waits for the job to complete.</summary>
    private async Task RunBackupAndWaitAsync(ServiceRuntime runtime, ServiceCommandHandler handler)
    {
        var seen = new List<JobState>();

        // Subscribed here, on this thread, before the backup is commanded —
        // the ServiceTests idiom, for the same reason it holds there.
        var progress = runtime.Progress.WatchAsync(_timeout.Token);
        var watching = Task.Run(
            async () =>
            {
                await foreach (var observation in progress)
                {
                    lock (seen)
                    {
                        seen.Add(observation.Progress.State);
                    }

                    if (observation.Progress.State == JobState.Complete)
                    {
                        return;
                    }
                }
            },
            _timeout.Token);

        Assert.IsInstanceOfType<JobAcceptedResult>(
            await handler.ExecuteAsync(new RunBackupCommand("docs", Full: false), _timeout.Token));

        await watching;
        lock (seen)
        {
            Assert.Contains(JobState.Complete, seen);
        }
    }

    private async Task<string> RestoreFromReplicaAsync(string replicaPath, string snapshot, string name)
    {
        var output = Path.Combine(_siteOne.WorkPath, name);
        var restore = await HostHarness.RunAsync(
            RecoveryHost.RunAsync,
            "restore", "--repo", replicaPath, "--passphrase-env", _siteOne.PassphraseVariable,
            "--snapshot", snapshot, "--output", output);
        Assert.AreEqual(0, restore.ExitCode, restore.Error);
        return output;
    }

    /// <summary>
    /// Locates a restored file by name — where the executor places a run under
    /// the output root is the containment feature's own business — and holds
    /// it byte-identical to what was captured.
    /// </summary>
    private static async Task AssertFileRestoredAsync(string restoredRoot, string fileName, byte[] expected)
    {
        var path = FindFile(restoredRoot, fileName);
        Assert.IsNotNull(path, $"{fileName} did not restore under {restoredRoot}");
        var actual = await File.ReadAllBytesAsync(path);
        Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), $"{fileName} did not restore byte-identical");
    }

    private static string? FindFile(string root, string fileName)
    {
        var found = Directory.GetFiles(root, fileName, SearchOption.AllDirectories);
        return found.Length == 1 ? found[0] : null;
    }

    private async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition())
        {
            _timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(50, _timeout.Token);
        }
    }

    private async Task<ServiceRuntime> StartAsync(HostHarness harness)
    {
        await harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = harness.ArchivesRoot,
                StateDirectory = harness.StateDirectory,
            },
            _timeout.Token);
    }
}
