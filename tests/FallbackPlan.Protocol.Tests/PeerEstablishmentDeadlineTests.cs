using System.Net;
using System.Net.Sockets;

namespace FallbackPlan.Protocol.Tests;

/// <summary>
/// A connection whose establishment never completes ends at a deadline
/// (specification peer-protocol 02 §4.1,
/// [ADR-0225](../../docs/adr/0225-a-peer-connection-not-established-within-thirty-seconds-is-not-reachable.md)):
/// a dial to an address that accepts and never answers, an accept of a
/// dialler that never speaks, and a session handshake whose other end
/// finishes TLS and then falls silent each end as an I/O failure naming the
/// deadline, which is the failure a dialler reports as a peer not reachable.
/// A caller's own cancellation stays a cancellation. FR-DEST-003: an
/// unavailable destination's gap is recorded, which needs its sync to end.
/// </summary>
[TestClass]
public sealed class PeerEstablishmentDeadlineTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

    // A dial's one deadline covers its connect as well as its handshake, and
    // on a loaded machine a loopback connect has outlasted 0.3 s. Two seconds
    // puts the deadline where the dial test means it: in a handshake nothing
    // answers.
    private static readonly TimeSpan DialShort = TimeSpan.FromSeconds(2);

    // The session tests' own TLS handshakes are set-up, not what they test,
    // and on a loaded runner they have taken past twenty seconds.
    private static readonly TimeSpan Setup = TimeSpan.FromMinutes(2);

    private readonly string _stateDirectory =
        Path.Combine(Path.GetTempPath(), "fbp-establishment-tests", Guid.NewGuid().ToString("n"));

    // Longer than any deadline a test here runs under, so a slow step fails
    // as the deadline that bounds it, never as this token's cancellation.
    private readonly CancellationTokenSource _cts = new(TimeSpan.FromMinutes(3));

    private CancellationToken Cancellation => _cts.Token;

    public void Dispose()
    {
        _cts.Dispose();
        if (Directory.Exists(_stateDirectory))
        {
            Directory.Delete(_stateDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void TheDeadline_WhereNoFlowHasSetOne_IsThirtySeconds() =>
        Assert.AreEqual(TimeSpan.FromSeconds(30), PeerTlsConnection.EstablishmentDeadline);

    [TestMethod]
    public async Task ADial_ToAnAddressThatAcceptsAndNeverAnswers_IsAnIOFailureNamingTheDeadline()
    {
        PeerTlsConnection.EstablishmentDeadline = DialShort;
        using var listener = Listen(out var endpoint);
        var holding = listener.AcceptAsync(Cancellation);

        var failure = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PeerTlsConnection.DialAsync(endpoint.Address.ToString(), endpoint.Port, Now, Cancellation));

        Assert.Contains("TLS handshake did not complete", failure.Message, StringComparison.Ordinal);
        Assert.Contains("within 2 s", failure.Message, StringComparison.Ordinal);
        (await holding).Dispose();
    }

    [TestMethod]
    public async Task AnAccept_OfADiallerThatNeverSpeaks_IsAnIOFailureNamingTheDeadline()
    {
        PeerTlsConnection.EstablishmentDeadline = Short;
        using var listener = Listen(out var endpoint);
        using var dialler = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await dialler.ConnectAsync(endpoint, Cancellation);
        var accepted = await listener.AcceptAsync(Cancellation);

        var failure = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PeerTlsConnection.AcceptAsync(accepted, Now, Cancellation));

        Assert.Contains("TLS handshake did not complete", failure.Message, StringComparison.Ordinal);
        Assert.Contains("within 0.3 s", failure.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASessionDial_ToAPeerThatFinishesTlsAndFallsSilent_IsAnIOFailureNamingTheDeadline()
    {
        using var ours = PeerKeypair.Generate();
        using var theirs = PeerKeypair.Generate();
        var grants = PeerGrantStore.Open(Path.Combine(_stateDirectory, "ours"));
        Pin(grants, theirs.Identity);

        PeerTlsConnection.EstablishmentDeadline = Setup;
        using var listener = Listen(out var endpoint);
        var silent = Task.Run(async () =>
            await PeerTlsConnection.AcceptAsync(await listener.AcceptAsync(Cancellation), Now, Cancellation));
        await using var dialled = await PeerTlsConnection.DialAsync(
            endpoint.Address.ToString(), endpoint.Port, Now, Cancellation);
        await using var held = await silent;

        // Only the session's own wait is shortened: the TLS beneath it has
        // already completed, under the deadline every connection gets.
        PeerTlsConnection.EstablishmentDeadline = Short;
        var failure = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PeerSessionDriver.DialAsync(
                dialled, ours, grants, theirs.Identity, "dialler/test", cancellationToken: Cancellation));

        Assert.Contains("session handshake did not complete", failure.Message, StringComparison.Ordinal);
        Assert.Contains("within 0.3 s", failure.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASessionAccept_OfADiallerThatFinishesTlsAndFallsSilent_IsAnIOFailureNamingTheDeadline()
    {
        using var ours = PeerKeypair.Generate();
        var grants = PeerGrantStore.Open(Path.Combine(_stateDirectory, "ours"));

        PeerTlsConnection.EstablishmentDeadline = Setup;
        using var listener = Listen(out var endpoint);
        var silent = Task.Run(async () =>
            await PeerTlsConnection.DialAsync(endpoint.Address.ToString(), endpoint.Port, Now, Cancellation));
        await using var accepted = await PeerTlsConnection.AcceptAsync(
            await listener.AcceptAsync(Cancellation), Now, Cancellation);
        await using var held = await silent;

        PeerTlsConnection.EstablishmentDeadline = Short;
        var failure = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PeerSessionDriver.AcceptAsync(accepted, ours, grants, "listener/test", cancellationToken: Cancellation));

        Assert.Contains("session handshake did not complete", failure.Message, StringComparison.Ordinal);
        Assert.Contains("within 0.3 s", failure.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ACallersOwnCancellation_DuringADial_IsStillACancellation()
    {
        using var listener = Listen(out var endpoint);
        var holding = listener.AcceptAsync(Cancellation);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        caller.CancelAfter(Short);

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await PeerTlsConnection.DialAsync(endpoint.Address.ToString(), endpoint.Port, Now, caller.Token));

        (await holding).Dispose();
    }

    private static Socket Listen(out IPEndPoint endpoint)
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(4);
        endpoint = (IPEndPoint)listener.LocalEndPoint!;
        return listener;
    }

    private static void Pin(PeerGrantStore store, PeerIdentity identity) =>
        store.Pin(new PeerGrant(identity, "a peer", PeerRole.Both, PeerTerms.None, 1_722_600_000_000));
}
