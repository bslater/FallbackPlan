using System.Net;
using System.Net.Sockets;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Protocol;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The listener holds a bounded number of connections it has not yet
/// established, so a party that never authenticates holds a bounded share of
/// it and nothing more (FR-SVC-004; ADR-0225 Amendment 1): eight from one
/// address, and sixty-four in all. One past either is closed as it arrives,
/// before TLS, which its dialler reads as a peer not reachable, and the
/// listener says why. A session once open holds none of that room, and room
/// let go is the next arrival's.
/// </summary>
/// <remarks>
/// Each test gives its listener an establishment deadline longer than the
/// test, so a connection it holds is held until the test lets it go and a
/// connection closed is one closed on arrival.
/// </remarks>
[TestClass]
public sealed class PeerEstablishmentLimitTests : IDisposable
{
    private const ulong PairedAt = 1_722_600_000_000;

    private const int ClosedOnArrival = 3716;

    private const int ClosedBeforeThisOneWasHeld = 3717;

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-peer-establishment-limit", Guid.NewGuid().ToString("n"));

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(1));

    private readonly List<object> _held = [];

    private PeerKeypair? _dialler;

    private Protocol.PeerIdentity? _listenerIdentity;

    private readonly RecordingLogger _log = new();

    private CancellationToken Timeout => _timeout.Token;

    private string ListenerState => Path.Combine(_root, "listener");

    private string DiallerState => Path.Combine(_root, "dialler");

    [TestMethod]
    public void TheLimits_AreEightFromOneAddress_AndSixtyFourInAll()
    {
        Assert.AreEqual(8, EstablishmentLimit.FromOneSource);
        Assert.AreEqual(64, EstablishmentLimit.InAll);
    }

    [TestMethod]
    public void AnAddress_IsItsOwnSource_AnIPv4AddressMappedToIPv6_IsTheSame_AndAnIPv6Address_IsItsSixtyFourBitPrefix()
    {
        static string Of(string address) => EstablishmentLimit.SourceOf(IPAddress.Parse(address));

        Assert.AreNotEqual(Of("192.0.2.7"), Of("192.0.2.8"));
        Assert.AreEqual(Of("192.0.2.7"), Of("::ffff:192.0.2.7"));
        Assert.AreEqual(Of("2001:db8:1:2::a"), Of("2001:db8:1:2:ffff:ffff:ffff:1"));
        Assert.AreNotEqual(Of("2001:db8:1:2::a"), Of("2001:db8:1:3::a"));
        Assert.AreNotEqual(Of("::ffff:192.0.2.7"), Of("::c000:207"));
    }

    [TestMethod]
    public async Task ANinthConnectionFromOneAddress_WhileEightAreNotYetEstablished_IsClosedOnArrival_AndReadsNotReachable()
    {
        await using var listener = StartListener();
        var waiting = await HoldSilentAsync(listener, EstablishmentLimit.FromOneSource);

        await Assert.ThrowsExactlyAsync<IOException>(async () => await DialTlsAsync(listener));

        foreach (var socket in waiting)
        {
            Assert.IsFalse(socket.Poll(0, SelectMode.SelectRead), "a connection within the limit is held, not closed");
        }

        var said = Assert.ContainsSingle(_log.Records.Where(record => record.EventId == ClosedOnArrival));
        Assert.AreEqual(Microsoft.Extensions.Logging.LogLevel.Warning, said.Level);
        Assert.AreEqual(EstablishmentLimit.FromOneSource, said.Value("Held"));
        Assert.Contains("from its address", said.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task RoomLetGo_IsTheNextArrivals_AndTheListenerSaysHowManyItClosedMeanwhile()
    {
        await using var listener = StartListener();
        var waiting = await HoldSilentAsync(listener, EstablishmentLimit.FromOneSource);
        await Assert.ThrowsExactlyAsync<IOException>(async () => await DialTlsAsync(listener));

        waiting[0].Dispose();

        // The listener lets the room go once it has seen the close, which it
        // meets as a TLS accept that read nothing; until then an arrival is
        // still one too many.
        var kept = await DialUntilHeldAsync(listener);
        _held.Add(kept);

        var said = Assert.ContainsSingle(_log.Records.Where(record => record.EventId == ClosedBeforeThisOneWasHeld));
        Assert.IsGreaterThanOrEqualTo(1, Convert.ToInt32(said.Value("Count"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public async Task ASessionOnceOpen_HoldsNoneOfItsAddresssRoom()
    {
        await using var listener = StartListener(pairDialler: true);
        await HoldSilentAsync(listener, EstablishmentLimit.FromOneSource - 1);

        // The dialler's side of a session can open before the listener's
        // has, and the listener lets the room go only once its own side is
        // open, saying so; the second session is dialled after the first's
        // room has gone, or it would be one too many.
        await OpenSessionAsync(listener);
        await ListenerAuthenticatedAsync(1);
        await OpenSessionAsync(listener);
        await ListenerAuthenticatedAsync(2);

        // Seven waiting and two open from one address: the room of the two
        // went when they opened, so an eighth is held and only a ninth is one
        // too many.
        _held.Add(await DialTlsAsync(listener));
        await Assert.ThrowsExactlyAsync<IOException>(async () => await DialTlsAsync(listener));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux | TestPlatforms.Windows, "only Linux and Windows answer on every loopback address unasked")]
    [PlatformTrait(TestPlatforms.Linux | TestPlatforms.Windows)]
    public async Task ASixtyFifthConnectionInAll_IsClosedOnArrival_FromAnAddressThatHoldsNone()
    {
        await using var listener = StartListener();
        for (var source = 1; source <= EstablishmentLimit.InAll / EstablishmentLimit.FromOneSource; source++)
        {
            await HoldSilentAsync(listener, EstablishmentLimit.FromOneSource, Loopback(source));
        }

        var another = await ConnectAsync(listener, Loopback(EstablishmentLimit.InAll / EstablishmentLimit.FromOneSource + 1));

        await AssertClosedAsync(another);
        var said = Assert.ContainsSingle(_log.Records.Where(record => record.EventId == ClosedOnArrival));
        Assert.AreEqual(EstablishmentLimit.InAll, said.Value("Held"));
        Assert.Contains("in all", said.Message, StringComparison.Ordinal);
    }

    private static IPAddress Loopback(int host) => new([127, 0, 0, (byte)host]);

    private RemoteServiceListener StartListener(bool pairDialler = false)
    {
        Directory.CreateDirectory(ListenerState);
        Directory.CreateDirectory(DiallerState);

        // Longer than the test: a connection held is held until the test
        // lets it go.
        PeerTlsConnection.EstablishmentDeadline = TimeSpan.FromMinutes(5);
        var keypair = PeerKeypairStore.Open(ListenerState);
        _held.Add(keypair);
        var grants = PeerGrantStore.Open(ListenerState);
        if (pairDialler)
        {
            _dialler = PeerKeypairStore.Open(DiallerState);
            _held.Add(_dialler);
            _listenerIdentity = keypair.Identity;
            grants.Pin(new PeerGrant(_dialler.Identity, "source", PeerRole.StoresHere, PeerTerms.None, PairedAt));
            PeerGrantStore.Open(DiallerState).Pin(
                new PeerGrant(keypair.Identity, "destination", PeerRole.StoresForUs, PeerTerms.None, PairedAt));
        }

        var listener = RemoteServiceListener.Start(
            keypair, grants, new IPEndPoint(IPAddress.Loopback, 0), "fallbackplan-agent/test", _log,
            replicationStateDirectory: ListenerState);
        listener.Bind(new UnusedService());
        return listener;
    }

    /// <summary>Opens <paramref name="count"/> connections that never speak, and keeps them.</summary>
    private async Task<List<Socket>> HoldSilentAsync(RemoteServiceListener listener, int count, IPAddress? from = null)
    {
        var sockets = new List<Socket>();
        for (var i = 0; i < count; i++)
        {
            var socket = await ConnectAsync(listener, from);
            sockets.Add(socket);
        }

        // A later arrival is accepted after these: the listener takes them in
        // the order the system queued them.
        return sockets;
    }

    private async Task<Socket> ConnectAsync(RemoteServiceListener listener, IPAddress? from = null)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        _held.Add(socket);
        if (from is not null)
        {
            socket.Bind(new IPEndPoint(from, 0));
        }

        await socket.ConnectAsync(listener.Endpoint, Timeout);
        return socket;
    }

    private async Task<PeerTlsConnection> DialTlsAsync(RemoteServiceListener listener) =>
        await PeerTlsConnection.DialAsync(
            listener.Endpoint.Address.ToString(), listener.Endpoint.Port, DateTimeOffset.UtcNow, Timeout);

    private async Task<PeerTlsConnection> DialUntilHeldAsync(RemoteServiceListener listener)
    {
        while (true)
        {
            try
            {
                return await DialTlsAsync(listener);
            }
            catch (IOException)
            {
                await Task.Delay(20, Timeout);
            }
        }
    }

    private async Task OpenSessionAsync(RemoteServiceListener listener)
    {
        var connection = await DialTlsAsync(listener);
        _held.Add(connection);
        await PeerSessionDriver.DialAsync(
            connection, _dialler!, PeerGrantStore.Open(DiallerState), _listenerIdentity!, "fallbackplan-agent/test",
            terms: null, cancellationToken: Timeout);
    }

    private async Task ListenerAuthenticatedAsync(int sessions)
    {
        while (_log.Records.Count(record => string.Equals(record.EventName, "PeerAuthenticated", StringComparison.Ordinal)) < sessions)
        {
            await Task.Delay(20, Timeout);
        }
    }

    /// <summary>The far end closed: a read finds nothing more, or, where a close with nothing read is a reset, fails.</summary>
    private async Task AssertClosedAsync(Socket socket)
    {
        var buffer = new byte[1];
        try
        {
            Assert.AreEqual(0, await socket.ReceiveAsync(buffer, SocketFlags.None, Timeout));
        }
        catch (SocketException)
        {
        }
    }

    /// <summary>The Bind contract needs a service; nothing here reaches the command surface.</summary>
    private sealed class UnusedService : IFallbackPlanService
    {
        public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no connection here reaches the command surface");

        public IAsyncEnumerable<JobProgressEvent> WatchAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no connection here reaches the command surface");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var held in _held)
        {
            switch (held)
            {
                case IAsyncDisposable asynchronous:
                    asynchronous.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    break;
                case IDisposable synchronous:
                    synchronous.Dispose();
                    break;
            }
        }

        _timeout.Dispose();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }
}
