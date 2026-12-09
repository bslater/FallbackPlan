using System.Net;
using System.Text;
using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Api;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Protocol;
using FallbackPlan.Recovery;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Peer replication end to end (peer-protocol 03): a source ships its
/// repository's objects straight to a paired destination over the peer session,
/// as every set does (ADR-0233), and the destination ends holding a replica a
/// real restore reconstructs from — the
/// Phase-2 peer criterion (a source destroyed and recovered from its
/// destination) in its first concrete form. The role a grant carries decides
/// whether a peer replicates or commands; the exchange is idempotent on re-run.
/// Establishes FR-REP-001 and FR-REP-003, and since
/// [ADR-0064](../../docs/adr/0064-replication-receipts.md) the destination's
/// signed statement of what a push created (FR-DEST-004). A peer holding a
/// set's only copy is counted owed the set's records, index and journal and no
/// blob, since this machine lists none, and is counted as holding the newest
/// backup's files whole, which is how far behind it is (FR-DEST-004,
/// ADR-0088 Amendment 2).
/// </summary>
[TestClass]
public sealed class PeerReplicationTests : IDisposable
{
    private readonly HostHarness _source = new();
    private readonly string _destinationState =
        Path.Combine(Path.GetTempPath(), "fbp-replication-dest", Guid.NewGuid().ToString("n"));
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    private const ulong PairedAt = 1_722_600_000_000;

    [TestMethod]
    public async Task Run_ToAPeerDestination_MirrorsEveryObjectAndRecoversFromTheReplica()
    {
        await _source.SetupAsync();
        _source.WriteSourceFile("notes.txt", "hello from the source");

        // The passphrase is how a source destroyed and rebuilt from its
        // destination opens the replica — the bare store carries the objects
        // and its own descriptor carries everything the derivation needs
        // (architecture 08 §5; ADR-0060).
        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);
        WritePeerConfiguration(destinationFingerprint);

        var run = await RunOnceAsync();
        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);

        // The replica holds every object this machine kept a copy of, byte
        // for byte, and the content that is kept nowhere but there.
        var replicaPath = Directory.GetDirectories(Path.Combine(_destinationState, "replicas")).Single();
        var replica = await ReadAllAsync(new LocalFileSystemObjectStore(replicaPath));
        await AssertHoldsTheMetadataCopyAsync(replica);

        // And the destination's own signed statement of what the run's
        // exchange created is on file: every key the replica now holds
        // arrived in it, and the replica is exactly that big (ADR-0064). The
        // sync after the run files one too, stating it created nothing.
        var filed = Assert.ContainsSingle(
            ReplicationReceiptStore.Open(_destinationState).List().Where(receipt => receipt.Receipt!.CommittedCount > 0));
        Assert.AreEqual(DeletionReceiptRole.Destination, filed.Role);
        Assert.IsTrue(filed.Verified, filed.Problem);
        var receipt = filed.Receipt!;
        Assert.AreEqual((ulong)replica.Count, receipt.CommittedCount);
        CollectionAssert.AreEquivalent(replica.Keys.ToList(), receipt.Committed.ToList());
        Assert.AreEqual((ulong)replica.Count, receipt.HeldObjects);
        Assert.AreEqual((ulong)replica.Values.Sum(bytes => bytes.LongLength), receipt.HeldBytes);

        // The commander verified it and filed its own copy — the same signed
        // bytes, named for the set and the destination — and, because the
        // peer signed for holding everything it was sent, the ledger now
        // counts the peer where it used to say "not counted yet"
        // (FR-DEST-004): held equals owed, and a client can read it.
        var mine = Assert.ContainsSingle(
            ReplicationReceiptStore.Open(_source.StateDirectory).List().Where(copy => copy.Receipt!.CommittedCount > 0));
        Assert.AreEqual(DeletionReceiptRole.Commander, mine.Role);
        Assert.IsTrue(mine.Verified, mine.Problem);
        Assert.AreEqual("docs", mine.Set);
        Assert.AreEqual("friend", mine.Destination);
        Assert.AreEqual(receipt, mine.Receipt);

        var counted = FallbackPlan.Application.DestinationSyncStore.Open(_source.StateDirectory)
            .Find(_source.DocsSetId, "friend");
        Assert.IsNotNull(counted);
        Assert.IsNotNull(counted.MeasuredAt, "a peer that signed for what it holds must be counted");
        Assert.IsGreaterThan(0, counted.OwedBytes);
        Assert.AreEqual(counted.OwedBytes, counted.HeldBytes, "a peer that committed everything holds everything");
        Assert.IsEmpty(
            FallbackPlan.Application.NoticeStore.Open(_source.StateDirectory).Unacknowledged
                .Where(notice => notice.Key.StartsWith("replication-receipt-invalid:", StringComparison.Ordinal)));

        // The headline: the standalone recovery tool restores from the replica —
        // a repository the destination holds but cannot read — with only the
        // passphrase, no catalogue and no state. This is the Phase-2 peer
        // criterion: a source destroyed and recovered from its destination.
        var listing = await RunRecoveryAsync(
            "snapshots", "--repo", replicaPath, "--passphrase-env", _source.PassphraseVariable);
        Assert.AreEqual(0, listing.ExitCode, listing.Error);
        var snapshot = listing.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var destination = Path.Combine(_source.WorkPath, "recovered");
        var restore = await RunRecoveryAsync(
            "restore", "--repo", replicaPath, "--passphrase-env", _source.PassphraseVariable,
            "--snapshot", snapshot, "--output", destination);
        Assert.AreEqual(0, restore.ExitCode, restore.Error);

        Assert.AreEqual(
            "hello from the source",
            await File.ReadAllTextAsync(Path.Combine(destination, "notes.txt"), _timeout.Token));
    }

    [TestMethod]
    public async Task Sync_AfterTheRunShippedEverything_SendsNothing()
    {
        await _source.SetupAsync();
        _source.WriteSourceFile("notes.txt", "hello");

        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);
        WritePeerConfiguration(destinationFingerprint);

        var run = await RunOnceAsync();
        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);

        // The run shipped everything straight to the destination, so a sync
        // copies 0 — the idempotent re-run that makes resumption need no
        // checkpoint (03 §5).
        var second = await RunSyncAsync();
        Assert.AreEqual(0, second.ExitCode, second.Error);
        Assert.Contains("in sync (0 object(s) copied)", second.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Run_ToAPeerPinnedAsAConsole_RecordsTheRefusalInTheLedger()
    {
        await _source.SetupAsync();
        _source.WriteSourceFile("notes.txt", "hello");

        // The destination pins the source as a console (stores-for-us), so it
        // runs the command pump, not the replication responder — the source's
        // replication offer is not answered as replication. It is the set's
        // only destination, so the run has nowhere to write and fails; the
        // pair's failure is the ledger's to carry (FR-DEST-004).
        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresForUs);
        WritePeerConfiguration(destinationFingerprint);

        var run = await RunOnceAsync();
        Assert.AreEqual(2, run.ExitCode, run.Output + run.Error);

        var record = FallbackPlan.Application.DestinationSyncStore.Open(_source.StateDirectory)
            .Find(_source.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreNotEqual(FallbackPlan.Application.DestinationSyncState.InSync, record.State);
    }

    [TestMethod]
    public async Task Sync_AnUnknownSet_IsRefusedByName()
    {
        await _source.SetupAsync();

        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);
        WritePeerConfiguration(destinationFingerprint);

        var result = await RunSyncAsync("--set", "nope");
        Assert.AreEqual(2, result.ExitCode);
        Assert.Contains("nope", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Sync_AnUnknownDestination_IsRefusedByName()
    {
        await _source.SetupAsync();

        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);
        WritePeerConfiguration(destinationFingerprint);

        var result = await RunSyncAsync("--destination", "nowhere");
        Assert.AreEqual(2, result.ExitCode);
        Assert.Contains("nowhere", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Replicate_WasRemoved_TheErrorPointsAtSync()
    {
        var result = await RunAgentAsync(
            "replicate", "--repo", _source.RepositoryPath, "--state", _source.StateDirectory,
            "--to", "127.0.0.1:9", "--fingerprint", "abcdef");

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("sync", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Run_APeerDestination_ConvergesWithoutACommand()
    {
        await _source.SetupAsync();
        // No sync command anywhere in this test: the set declares a peer
        // destination and the scheduler pass fans out to it (ADR-0034 §3,
        // FR-DEST-002) — the hub doing on schedule what `sync` does on demand.
        _source.WriteSourceFile("notes.txt", "fan me out");
        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);
        WritePeerConfiguration(destinationFingerprint);

        var run = await RunOnceAsync();
        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);

        // The peer holds every object this machine kept a copy of, byte for
        // byte, and the set's content, and the ledger says so durably
        // (FR-DEST-004).
        var replicaPath = Directory.GetDirectories(Path.Combine(_destinationState, "replicas")).Single();
        var replica = await ReadAllAsync(new LocalFileSystemObjectStore(replicaPath));
        await AssertHoldsTheMetadataCopyAsync(replica);

        var record = FallbackPlan.Application.DestinationSyncStore.Open(_source.StateDirectory)
            .Find(_source.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreEqual(FallbackPlan.Application.DestinationSyncState.InSync, record.State);
        Assert.IsNotNull(record.MeasuredAt, "the pass carried the peer's receipt, so the peer is counted");
        Assert.AreEqual(record.OwedBytes, record.HeldBytes);

        // A peer holding the set's only copy is counted against what this
        // machine lists, and a set that ships straight lists no blob where no
        // destination it can read holds one: the figure is the set's records,
        // index and journal, and leaves out every blob the peer holds.
        var kept = await ReadAllAsync(new LocalFileSystemObjectStore(_source.MetadataPath));
        Assert.AreEqual(
            kept.Where(pair => !pair.Key.StartsWith("blobs/", StringComparison.Ordinal)
                    && !pair.Key.StartsWith("tombstones/", StringComparison.Ordinal)
                    && !pair.Key.StartsWith("leases/", StringComparison.Ordinal))
                .Sum(pair => (long)pair.Value.LongLength),
            record.OwedBytes);

        // How far behind the peer is, though, is the newest backup's files it
        // does not hold whole (ADR-0088 Amendment 2), worked out from what the
        // ledger says it was delivered rather than from what this machine
        // lists: none, its status says, and the backup whole.
        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = _source.ArchivesRoot, StateDirectory = _source.StateDirectory },
            _timeout.Token);
        Assert.IsInstanceOfType<StatusResult>(
            await new ServiceCommandHandler(runtime, RemoteBindingState.Off).ExecuteAsync(new GetStatusCommand(), _timeout.Token),
            out var status);
        var friend = Assert.ContainsSingle(Assert.ContainsSingle(status.Sets).Destinations);
        Assert.AreEqual(1L, friend.FilesTotal);
        Assert.AreEqual(1L, friend.FilesHeld);
        Assert.IsTrue(friend.HoldsNewest, "the run shipped the whole backup to the peer, its record included");
    }

    [TestMethod]
    public async Task Sync_ToAPeerThatPredatesReceipts_StandsAndStaysUncounted()
    {
        // A destination older than receipts acknowledges with the count
        // alone (03 §3.4: keys 2–3 are additive). That is less, not wrong:
        // the sync stands, nothing is filed, no notice is raised — and the
        // ledger keeps saying nobody has counted this peer, because nobody
        // has (FR-DEST-004).
        await _source.SetupAsync();
        _source.WriteSourceFile("notes.txt", "hello from the source");

        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere, predatesReceipts: true);
        WritePeerConfiguration(destinationFingerprint);

        var run = await RunOnceAsync();
        Assert.AreEqual(0, run.ExitCode, run.Output + run.Error);

        var replicaPath = Directory.GetDirectories(Path.Combine(_destinationState, "replicas")).Single();
        var replica = await ReadAllAsync(new LocalFileSystemObjectStore(replicaPath));
        await AssertHoldsTheMetadataCopyAsync(replica);

        Assert.IsEmpty(ReplicationReceiptStore.Open(_source.StateDirectory).List());
        Assert.IsEmpty(ReplicationReceiptStore.Open(_destinationState).List());
        Assert.IsEmpty(
            FallbackPlan.Application.NoticeStore.Open(_source.StateDirectory).Unacknowledged
                .Where(notice => notice.Key.StartsWith("replication-receipt-invalid:", StringComparison.Ordinal)));

        var record = FallbackPlan.Application.DestinationSyncStore.Open(_source.StateDirectory)
            .Find(_source.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreEqual(FallbackPlan.Application.DestinationSyncState.InSync, record.State);
        Assert.IsNull(record.MeasuredAt, "a peer that signed for nothing must not be counted on its say-so");
    }

    [TestMethod]
    public async Task Unpair_WithTheDestinationReachable_LeavesADurableNoticeOnBothEnds()
    {
        // The ending is announced while the grant still authenticates the
        // session, and both households keep a durable record of it
        // (FR-DEST-008, ADR-0030 Amendment 2).
        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);

        var unpair = await RunAgentAsync(
            "unpair", "--state", _source.StateDirectory,
            "--fingerprint", destinationFingerprint, "--to", DestinationAddress);
        Assert.AreEqual(0, unpair.ExitCode, unpair.Error);
        Assert.Contains("notified", unpair.Output, StringComparison.Ordinal);

        // The destination: a notice that survives restarts (re-opened store),
        // and the source's grant gone. The listener handles the frame after
        // the sender has already returned, and raises the notice before it
        // revokes the grant, so this waits for both rather than racing either.
        using (var sourceKeypair = PeerKeypairStore.Open(_source.StateDirectory))
        {
            await WaitForAsync(() =>
                FallbackPlan.Application.NoticeStore.Open(_destinationState).Unacknowledged.Count > 0
                && _destinationGrants!.Find(sourceKeypair.Identity) is null);
        }

        var destinationNotice = Assert.ContainsSingle(
            FallbackPlan.Application.NoticeStore.Open(_destinationState).Unacknowledged);
        Assert.Contains("ended the peering", destinationNotice.Message, StringComparison.Ordinal);

        // The source: its own grant revoked, tombstoned rather than merely
        // forgotten — a dialler is later told `revoked`, not `not_paired`.
        using var destinationKeypair = PeerKeypairStore.Open(_destinationState);
        var sourceGrants = PeerGrantStore.Open(_source.StateDirectory);
        Assert.IsNull(sourceGrants.Find(destinationKeypair.Identity));
        Assert.IsTrue(sourceGrants.IsRevoked(destinationKeypair.Identity));
    }

    [TestMethod]
    public async Task Run_ThePeerRevokedThisHub_RaisesADurableNoticeFromTheRefusal()
    {
        await _source.SetupAsync();
        // The other delivery path (FR-DEST-008): the spoke ended the peering
        // while the hub was away, so the hub learns from the Revoked refusal
        // at its next sync — and keeps the fact durably.
        _source.WriteSourceFile("notes.txt", "fan me out");
        var destinationFingerprint = await StartDestinationAsync(PeerRole.StoresHere);

        using (var sourceKeypair = PeerKeypairStore.Open(_source.StateDirectory))
        {
            // Through the listener's own store instance: revocation takes
            // effect at the next session (01 §3), and the listener resolves
            // grants from the store it was started with.
            _destinationGrants!.Revoke(sourceKeypair.Identity);
        }

        WritePeerConfiguration(destinationFingerprint);

        // The peer is the set's only destination, so the backup has nowhere
        // to go and the run fails; why is the ledger's and the notice's to
        // carry.
        var run = await RunOnceAsync();
        Assert.AreEqual(2, run.ExitCode, run.Output + run.Error);

        var record = FallbackPlan.Application.DestinationSyncStore.Open(_source.StateDirectory)
            .Find(_source.DocsSetId, "friend");
        Assert.IsNotNull(record);
        Assert.AreEqual(
            FallbackPlan.Application.DestinationSyncState.Failed, record.State,
            $"state={record.State} error={record.LastError}");
        Assert.Contains("Revoked", record.LastError!, StringComparison.Ordinal);

        var notice = Assert.ContainsSingle(
            FallbackPlan.Application.NoticeStore.Open(_source.StateDirectory).Unacknowledged);
        Assert.Contains("ended the peering", notice.Message, StringComparison.Ordinal);
    }

    private IPEndPoint? _endpoint;
    private string DestinationAddress => $"{_endpoint!.Address}:{_endpoint.Port}";

    /// <summary>Declares the running destination as the docs set's one peer destination.</summary>
    private void WritePeerConfiguration(string destinationFingerprint) =>
        new FallbackPlan.Application.ClientConfiguration
        {
            SchemaVersion = FallbackPlan.Application.ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new FallbackPlan.Application.DestinationConfiguration
                {
                    Id = new string('1', 32),
                    Name = "friend",
                    Kind = FallbackPlan.Application.DestinationKind.Peer,
                    Fingerprint = destinationFingerprint,
                    Endpoint = DestinationAddress,
                },
            ],
            BackupSets =
            [
                new FallbackPlan.Application.BackupSetConfiguration
                {
                    Id = _source.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _source.SourceRoot }],
                    Schedule = "every 4h",
                    Destinations = [new FallbackPlan.Application.SetDestinationReference { Ref = "friend" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_source.StateDirectory, "config.json"));

    /// <summary>Runs one agent pass, which backs the set up straight to its destination.</summary>
    private Task<(int ExitCode, string Output, string Error)> RunOnceAsync() =>
        RunAgentAsync("run", "--archives", _source.ArchivesRoot, "--state", _source.StateDirectory, "--once");

    /// <summary>
    /// Holds a replica to the set's metadata copy here: every object kept
    /// here is at the destination, byte for byte, and the destination holds
    /// the set's content besides, which is kept nowhere else.
    /// </summary>
    private async Task AssertHoldsTheMetadataCopyAsync(Dictionary<string, byte[]> replica)
    {
        var kept = await ReadAllAsync(new LocalFileSystemObjectStore(_source.MetadataPath));
        Assert.IsNotEmpty(kept, "the set keeps its metadata here");
        foreach (var (key, bytes) in kept)
        {
            Assert.IsTrue(replica.TryGetValue(key, out var copied), $"the replica is missing {key}");
            Assert.IsTrue(bytes.SequenceEqual(copied!), $"the replica's {key} differs from the copy kept here");
        }

        Assert.IsTrue(
            replica.Keys.Any(key => key.StartsWith("blobs/data/", StringComparison.Ordinal)),
            "the replica holds the set's content");
    }

    /// <summary>Runs the agent `sync` verb against the harness's archives and state.</summary>
    private Task<(int ExitCode, string Output, string Error)> RunSyncAsync(params string[] extra) =>
        RunAgentAsync(
        [
            "sync", "--archives", _source.ArchivesRoot, "--state", _source.StateDirectory,
            .. extra,
        ]);

    /// <summary>
    /// Stands up the destination: its own peer identity, a grant for the source
    /// with the given role, and a remote-binding listener serving replication.
    /// Pins the source into the destination and the destination into the source,
    /// and returns the destination's fingerprint.
    /// </summary>
    /// <param name="destinationRoleForSource">The role the destination grants the source.</param>
    /// <param name="predatesReceipts">
    /// Serve replication as a build before ADR-0064 did: the same session,
    /// the same replica, an acknowledgement carrying the count and nothing
    /// else — a responder given no issuer, behind an acceptor of this test's
    /// own, since the real listener always issues.
    /// </param>
    private async Task<string> StartDestinationAsync(PeerRole destinationRoleForSource, bool predatesReceipts = false)
    {
        using var sourceKeypair = PeerKeypairStore.Open(_source.StateDirectory);
        using var destinationKeypair = PeerKeypairStore.Open(_destinationState);

        _destinationGrants = PeerGrantStore.Open(_destinationState);
        _destinationGrants.Pin(new PeerGrant(
            sourceKeypair.Identity, "source", destinationRoleForSource, PeerTerms.None, PairedAt));

        var sourceGrants = PeerGrantStore.Open(_source.StateDirectory);
        sourceGrants.Pin(new PeerGrant(
            destinationKeypair.Identity, "destination", PeerRole.StoresForUs, PeerTerms.None, PairedAt));

        var listenerKeypair = PeerKeypairStore.Open(_destinationState);
        if (predatesReceipts)
        {
            var old = OldPeer.Start(listenerKeypair, _destinationGrants, _destinationState);
            _endpoint = old.Endpoint;
            _stop = old;
        }
        else
        {
            var listener = RemoteServiceListener.Start(
                listenerKeypair, _destinationGrants, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test",
                log: null, replicationStateDirectory: _destinationState);
            listener.Bind(new UnusedService());
            _endpoint = listener.Endpoint;
            _stop = new Stopper(listener, listenerKeypair);
        }

        await Task.CompletedTask;
        return destinationKeypair.Identity.Fingerprint;
    }

    /// <summary>
    /// A destination as every build before receipts served it: the real TLS
    /// accept, the real session, the real responders — the replication one
    /// handed no <see cref="ReplicationResponder.ReceiptIssuer"/>, so its
    /// acknowledgement carries the count alone.
    /// </summary>
    /// <remarks>
    /// Each connection is served as it arrives and fails on its own, as the
    /// real listener's do. A push holds its session open while it reads back
    /// a peer-only set's content over a second one, and a dialler that gave up
    /// leaves a handshake that ends early, which must not stop the next.
    /// </remarks>
    private sealed class OldPeer : IAsyncDisposable
    {
        private readonly PeerKeypair _keypair;
        private readonly PeerGrantStore _grants;
        private readonly string _state;
        private readonly System.Net.Sockets.Socket _socket;
        private readonly CancellationTokenSource _stopping = new();
        private readonly List<Task> _served = [];
        private readonly Task _loop;

        private OldPeer(PeerKeypair keypair, PeerGrantStore grants, string state, System.Net.Sockets.Socket socket)
        {
            _keypair = keypair;
            _grants = grants;
            _state = state;
            _socket = socket;
            _loop = AcceptAsync();
        }

        public IPEndPoint Endpoint => (IPEndPoint)_socket.LocalEndPoint!;

        public static OldPeer Start(PeerKeypair keypair, PeerGrantStore grants, string state)
        {
            var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            socket.Listen(backlog: 4);
            return new OldPeer(keypair, grants, state, socket);
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            _socket.Dispose();
            try
            {
                await _loop;
            }
            catch (Exception exception)
                when (exception is OperationCanceledException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                // Stopped by disposing the socket, as the real listener is.
            }

            Task[] served;
            lock (_served)
            {
                served = [.. _served];
            }

            await Task.WhenAll(served);
            _stopping.Dispose();
            _keypair.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_stopping.IsCancellationRequested)
            {
                var accepted = await _socket.AcceptAsync(_stopping.Token);
                lock (_served)
                {
                    _served.Add(ServeAsync(accepted));
                }
            }
        }

        private async Task ServeAsync(System.Net.Sockets.Socket accepted)
        {
            try
            {
                await using var connection = await PeerTlsConnection.AcceptAsync(
                    accepted, DateTimeOffset.UtcNow, _stopping.Token);
                var first = await PeerFrame.ReadAsync(connection.Stream, _stopping.Token);
                if (first is null)
                {
                    return;
                }

                var session = await PeerSessionDriver.AcceptAsync(
                    connection, _keypair, _grants, "fallbackplan-agent/old",
                    termsForPeer: grant => grant.Role is PeerRole.StoresHere or PeerRole.Both ? grant.Terms : null,
                    preread: first, cancellationToken: _stopping.Token);
                var payload = await PeerFrame.ReadAsync(session.Stream, _stopping.Token);
                if (payload is null)
                {
                    return;
                }

                var replicas = Path.Combine(_state, "replicas");
                if (payload.Value.Type == PeerMessageType.RetrieveOpen
                    && session.Supports(PeerSessionNegotiation.RetrievalFeature))
                {
                    await RetrievalResponder.ServeAsync(
                        replicas, session.Stream, session.Peer, ReplicaOwnerStore.Open(_state),
                        RetrieveOpen.Read(payload.Value.Body), _stopping.Token,
                        session.Supports(PeerSessionNegotiation.ChunkPossessionFeature));
                    return;
                }

                await ReplicationResponder.ServeAsync(
                    replicas, Path.Combine(_state, "spool", "replication"),
                    session.Stream, session.Peer, ReplicaOwnerStore.Open(_state),
                    session.Supports(PeerSessionNegotiation.RetentionInstructionFeature),
                    session.Supports(PeerSessionNegotiation.DestinationVerificationFeature),
                    session.Supports(PeerSessionNegotiation.PartialObjectResumeFeature),
                    session.Binding,
                    receiptIssuer: null,
                    _stopping.Token,
                    preread: payload);
            }
            catch (Exception exception) when (exception is IOException or PeerProtocolException
                or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
                // That connection's own failure, as at the real listener.
            }
        }
    }

    private IAsyncDisposable? _stop;
    private PeerGrantStore? _destinationGrants;

    /// <summary>Polls until the condition holds — the listener handles a frame after the sender has already returned.</summary>
    private async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsTrue(DateTimeOffset.UtcNow < deadline, "the condition did not hold within ten seconds");
            await Task.Delay(50, _timeout.Token);
        }
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAgentAsync(params string[] args) =>
        RunAsync(AgentHost.RunAsync, args);

    private static Task<(int ExitCode, string Output, string Error)> RunRecoveryAsync(params string[] args) =>
        RunAsync(RecoveryHost.RunAsync, args);

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        Func<string[], TextWriter, TextWriter, CancellationToken, Task<int>> host, string[] args)
    {
        var output = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        var exit = await host(args, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    private static async Task<Dictionary<string, byte[]>> ReadAllAsync(LocalFileSystemObjectStore store)
    {
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        await foreach (var entry in store.ListAsync(ObjectPrefix.All, ListOptions.Default, CancellationToken.None))
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, CancellationToken.None);
            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer);
            contents[entry.Key.Value] = buffer.ToArray();
        }

        return contents;
    }

    /// <summary>The Bind contract needs a service; the replication path never calls it.</summary>
    private sealed class UnusedService : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a replication peer must not reach the command surface");
    }

    private sealed class Stopper(RemoteServiceListener listener, PeerKeypair keypair) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await listener.DisposeAsync();
            keypair.Dispose();
        }
    }

    public void Dispose()
    {
        if (_stop is not null)
        {
            _stop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        _timeout.Dispose();
        _source.Dispose();
        if (Directory.Exists(_destinationState))
        {
            try
            {
                Directory.Delete(_destinationState, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
