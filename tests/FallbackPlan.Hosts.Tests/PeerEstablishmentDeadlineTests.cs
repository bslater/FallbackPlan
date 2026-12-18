using System.Net;
using System.Net.Sockets;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A peer connection whose establishment never completes, met by the service
/// at both ends (specification peer-protocol 02 §4.1,
/// [ADR-0225](../../docs/adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md)).
/// A sync to an address that accepts and never answers ends at the deadline,
/// records the pair unavailable with the deadline named, and leaves the pair
/// free, so its next sync runs instead of being folded into one that never
/// ends (FR-DEST-003: an unavailable destination's gap is recorded per pair
/// and closes when it returns). The listener ends a connection that never
/// speaks, before TLS or after it, and says why (FR-SVC-004: what a stranger
/// sends ends its own connection and nothing else).
/// </summary>
/// <remarks>
/// Each test shortens the deadline for its own flow before it starts the
/// runtime or the listener it is for, which is where the queue's and the
/// accept loop's work inherits it from.
/// </remarks>
[TestClass]
public sealed class PeerEstablishmentDeadlineTests : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(1);

    private readonly HostHarness _harness = new();

    private readonly string _peerState =
        Path.Combine(Path.GetTempPath(), "fbp-peer-establishment", Guid.NewGuid().ToString("n"));

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(1));

    private CancellationToken Timeout => _timeout.Token;

    [TestMethod]
    public async Task ASync_ToAnAddressThatAcceptsAndNeverAnswers_IsUnavailable_AndThePairsNextSyncRuns()
    {
        PeerTlsConnection.EstablishmentDeadline = Deadline;
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "a file for the sync to carry");
        await _harness.BackUpAsync();

        using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        silent.Listen(4);
        var holding = HoldEveryConnectionAsync(silent);

        using (var peerKeypair = PeerKeypairStore.Open(_peerState))
        {
            PeerGrantStore.Open(_harness.StateDirectory).Pin(new PeerGrant(
                peerKeypair.Identity, "friend", PeerRole.StoresForUs, PeerTerms.None, 1_722_600_000_000));
            WriteConfiguration(peerKeypair.Identity.Fingerprint, (IPEndPoint)silent.LocalEndPoint!);
        }

        await using (var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = _harness.ArchivesRoot, StateDirectory = _harness.StateDirectory },
            Timeout))
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

            // Twice: the second is the proof that the first let the pair go.
            // A sync still waiting on the first would answer "already syncing".
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                Assert.IsInstanceOfType<SyncResult>(
                    await handler.ExecuteAsync(new SyncCommand("docs", "friend"), Timeout), out var synced);
                var line = Assert.ContainsSingle(synced.Lines);
                Assert.DoesNotContain("already syncing", line, StringComparison.Ordinal);

                var row = runtime.DestinationSync.Find(_harness.DocsSetId, "friend");
                Assert.IsNotNull(row, $"attempt {attempt} recorded nothing");
                Assert.AreEqual(DestinationSyncState.Unavailable, row.State, $"attempt {attempt}: {row.LastError}");
                Assert.Contains("within 1 s", row.LastError!, StringComparison.Ordinal);
                Assert.AreEqual($"docs -> friend: unavailable — {row.LastError}", line);
            }
        }

        silent.Close();
        await holding;
    }

    [TestMethod]
    public async Task TheListener_ADiallerThatNeverSpeaks_IsEndedAtTheDeadline_AndSaysWhy()
    {
        PeerTlsConnection.EstablishmentDeadline = Deadline;
        using var keypair = PeerKeypairStore.Open(_peerState);
        var log = new RecordingLogger();
        await using var listener = RemoteServiceListener.Start(
            keypair, PeerGrantStore.Open(_peerState), new IPEndPoint(IPAddress.Loopback, 0),
            "fallbackplan-agent/test", log, replicationStateDirectory: _peerState);
        listener.Bind(new UnusedService());

        using (var stranger = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            await stranger.ConnectAsync(listener.Endpoint, Timeout);
            await ReadUntilClosedAsync(new NetworkStream(stranger, ownsSocket: false));
        }

        await WaitForEndingAsync(log, "TLS handshake did not complete: nothing answered within 1 s");
    }

    [TestMethod]
    public async Task TheListener_ADiallerThatFinishesTlsAndFallsSilent_IsEndedAtTheDeadline_AndSaysWhy()
    {
        // The listener's TLS accept must complete under the same deadline as
        // the wait after it, so the deadline is one a handshake on a loaded
        // runner meets, certificate and all: a second has not always been,
        // nor five on a macOS runner running the suite at a quarter its speed.
        PeerTlsConnection.EstablishmentDeadline = TimeSpan.FromSeconds(15);
        using var keypair = PeerKeypairStore.Open(_peerState);
        var log = new RecordingLogger();
        await using var listener = RemoteServiceListener.Start(
            keypair, PeerGrantStore.Open(_peerState), new IPEndPoint(IPAddress.Loopback, 0),
            "fallbackplan-agent/test", log, replicationStateDirectory: _peerState);
        listener.Bind(new UnusedService());

        // The dial is this test's own: the listener kept the deadline its
        // flow had when it started, and the dialler gets the ordinary one.
        PeerTlsConnection.EstablishmentDeadline = TimeSpan.FromSeconds(30);
        await using (var connection = await PeerTlsConnection.DialAsync(
            listener.Endpoint.Address.ToString(), listener.Endpoint.Port, DateTimeOffset.UtcNow, Timeout))
        {
            await ReadUntilClosedAsync(connection.Stream);
        }

        await WaitForEndingAsync(log, "sent nothing within 15 s of its TLS handshake");
    }

    /// <summary>Reads until the far end closes; a close with bytes unread is a reset on some platforms, and the same end.</summary>
    private async Task ReadUntilClosedAsync(Stream stream)
    {
        var buffer = new byte[4096];
        try
        {
            while (await stream.ReadAsync(buffer, Timeout) > 0)
            {
            }
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// The listener logs the ending once its connection's task has run; wait
    /// for it rather than race it. The reason names the step, so a TLS accept
    /// that ran out of time cannot pass for the wait after it.
    /// </summary>
    private async Task WaitForEndingAsync(RecordingLogger log, string reasonSays)
    {
        while (!log.Records.Any(record =>
            string.Equals(record.EventName, "RemoteEnded", StringComparison.Ordinal)
            && record.Value("Reason") is string reason
            && reason.Contains(reasonSays, StringComparison.Ordinal)))
        {
            await Task.Delay(50, Timeout);
        }
    }

    /// <summary>Accepts every connection and keeps it, saying nothing, until the listener closes.</summary>
    private async Task HoldEveryConnectionAsync(Socket listener)
    {
        var held = new List<Socket>();
        try
        {
            while (true)
            {
                held.Add(await listener.AcceptAsync(Timeout));
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            foreach (var socket in held)
            {
                socket.Dispose();
            }
        }
    }

    private void WriteConfiguration(string fingerprint, IPEndPoint endpoint) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new()
                {
                    Id = new string('1', 32),
                    Name = "friend",
                    Kind = DestinationKind.Peer,
                    Fingerprint = fingerprint,
                    Endpoint = $"{endpoint.Address}:{endpoint.Port}",
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [new() { Ref = "friend" }],
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

    /// <summary>The Bind contract needs a service; a connection that never establishes never reaches it.</summary>
    private sealed class UnusedService : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a connection that never established must not reach the command surface");

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a connection that never established must not reach the command surface");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
        try
        {
            if (Directory.Exists(_peerState))
            {
                Directory.Delete(_peerState, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }
}
