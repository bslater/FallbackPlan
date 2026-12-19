using System.Net;
using System.Net.Sockets;
using FallbackPlan.Domain;
using FallbackPlan.Protocol;

namespace FallbackPlan.Protocol.Tests;

/// <summary>
/// Why a pairing is refused, and why an invite code is not one, is one whole
/// sentence each (NFR-UX-002, ADR-0031 Amendment 62).
/// </summary>
/// <remarks>
/// A refusal crosses the wire and the peer shows it, so it is said in the
/// refusing device's language; <see cref="InvitePairingTests"/> reads a
/// refusal the peer heard. Each was a literal of the protocol project's, one
/// built from its version numbers; each is now a resource of that project's
/// own. When a ceremony refuses is held by <see cref="InvitePairingTests"/>
/// and the host's pairing suites.
/// </remarks>
[TestClass]
public sealed class PairingRefusalSentencesTests : IDisposable
{
    private const ulong NowMs = 1_722_600_000_000;

    private static readonly DateTimeOffset Now = new(2026, 8, 11, 0, 0, 0, TimeSpan.Zero);

    private static readonly byte[] Binding = new byte[32];

    private readonly string _state =
        Path.Combine(Path.GetTempPath(), "fbp-pairing-refusal-tests", Guid.NewGuid().ToString("n"));

    private readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(30));

    private readonly PeerKeypair _service = PeerKeypair.Generate();

    private readonly PeerKeypair _laptop = PeerKeypair.Generate();

    private CancellationToken Cancellation => _cts.Token;

    [TestMethod]
    public void AnInviteCodeThatIsNotOne_SaysWhy_InOneSentence()
    {
        Assert.IsFalse(PairingInviteCode.TryParse("not a code", out _, out var notACode));
        Assert.AreEqual("That is not an invite code — check it against the issuing console's line.", notACode);

        var bytes = new byte[PairingInviteCode.InviteIdLength + 1 + PairingInviteCode.SecretLength];
        bytes[PairingInviteCode.InviteIdLength] = 9;
        Assert.IsFalse(PairingInviteCode.TryParse(Base32.Encode(bytes), out _, out var noRole));
        Assert.AreEqual("That invite code names no storage role — it was issued by an incompatible build.", noRole);
    }

    [TestMethod]
    public async Task AnOfferBelowTheOldestVersion_IsRefused_InOneSentence_AttendedOrByInvite()
    {
        const string Said = "This device speaks pairing versions 1–1 and was offered 0.";
        using var exchange = PairingExchange.Start();
        var contribution = new PairingContribution(_laptop.Identity, exchange.PublicKey, exchange.Nonce);

        using var attended = new MemoryStream();
        await PeerFrame.WriteAsync(attended, new PairOffer(contribution, "laptop", 0, PeerRole.StoresHere), Cancellation);
        attended.Position = 0;
        var refused = await PairingCeremony.AcceptAsync(
            attended, _service, Grants("attended"), "service", PeerRole.StoresForUs, null, Approve, NowMs, Cancellation);
        Assert.AreEqual(Said, refused.Refusal!.Text);

        var invites = Invites();
        var (code, _) = invites.Issue("the laptop", PeerRole.StoresHere, PeerTerms.None, NowMs, 3_600_000);
        using var written = new MemoryStream();
        var invited = await PairingCeremony.AcceptWithInviteAsync(
            written, new PairOffer(contribution, "laptop", 0, PeerRoles.Complement(PeerRole.StoresHere), code.InviteId),
            _service, Grants("invited"), "service", invites, Binding, Binding, NowMs, Cancellation);
        Assert.AreEqual(Said, invited.Refusal!.Text);
    }

    [TestMethod]
    public async Task AnInviteThatIsNotThere_IsRefused_InOneSentence_ForWhyItIsNot()
    {
        using var exchange = PairingExchange.Start();
        var contribution = new PairingContribution(_laptop.Identity, exchange.PublicKey, exchange.Nonce);
        var role = PeerRoles.Complement(PeerRole.StoresHere);

        using var uninvited = new MemoryStream();
        var unasked = await PairingCeremony.AcceptWithInviteAsync(
            uninvited, new PairOffer(contribution, "laptop", PeerSessionNegotiation.CurrentVersion, role),
            _service, Grants("uninvited"), "service", Invites(), Binding, Binding, NowMs, Cancellation);
        Assert.AreEqual(
            "This service pairs by invite. Ask its operator to issue one, or run the attended ceremony.",
            unasked.Refusal!.Text);

        using var unknown = new MemoryStream();
        var unmatched = await PairingCeremony.AcceptWithInviteAsync(
            unknown, new PairOffer(contribution, "laptop", PeerSessionNegotiation.CurrentVersion, role, new byte[] { 1, 2, 3, 4 }),
            _service, Grants("unknown"), "service", Invites(), Binding, Binding, NowMs, Cancellation);
        Assert.AreEqual(
            "No pending invite matches this code. It may have expired or already been redeemed; ask for a fresh one.",
            unmatched.Refusal!.Text);
    }

    [TestMethod]
    public async Task AnOperatorWhoDeclines_RefusesThePairing_InOneSentence()
    {
        var (listener, endpoint) = Listen();
        using var heldListener = listener;

        var serviceSide = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.AcceptAsync(
                await listener.AcceptAsync(Cancellation), Now, Cancellation);
            return await PairingCeremony.AcceptAsync(
                connection.Stream, _service, Grants("declining"), "service", PeerRole.StoresForUs, null,
                (_, _) => ValueTask.FromResult(false), NowMs, Cancellation);
        });

        var laptopSide = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.DialAsync(
                endpoint.Address.ToString(), endpoint.Port, Now, Cancellation);
            return await PairingCeremony.OfferAsync(
                connection.Stream, _laptop, Grants("declined"), "laptop", PeerRole.StoresHere, Approve, NowMs, Cancellation);
        });

        Assert.AreEqual("The operator declined the pairing.", (await serviceSide).Refusal!.Text);
        Assert.IsFalse((await laptopSide).Approved);
    }

    [TestMethod]
    public async Task AnOffererWhoseConfirmationDoesNotVerify_IsRefused_InOneSentence()
    {
        var (listener, endpoint) = Listen();
        using var heldListener = listener;

        var serviceSide = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.AcceptAsync(
                await listener.AcceptAsync(Cancellation), Now, Cancellation);
            return await PairingCeremony.AcceptAsync(
                connection.Stream, _service, Grants("unproven"), "service", PeerRole.StoresForUs, null, Approve,
                NowMs, Cancellation);
        });

        // An offerer that takes the service's acceptance and confirms with a
        // signature no key made.
        var forger = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.DialAsync(
                endpoint.Address.ToString(), endpoint.Port, Now, Cancellation);
            using var exchange = PairingExchange.Start();
            await PeerFrame.WriteAsync(
                connection.Stream,
                new PairOffer(
                    new PairingContribution(_laptop.Identity, exchange.PublicKey, exchange.Nonce),
                    "laptop", PeerSessionNegotiation.CurrentVersion, PeerRole.StoresHere),
                Cancellation);
            await PeerFrame.ReadAsync(connection.Stream, Cancellation);
            await PeerFrame.WriteAsync(connection.Stream, new PairConfirm(new byte[64]), Cancellation);
            await DrainAsync(connection.Stream);
        });

        var refused = await Assert.ThrowsExactlyAsync<PeerProtocolException>(() => serviceSide);
        Assert.AreEqual("The peer did not prove possession of the identity it offered.", refused.Message);
        await IgnoreFaultAsync(forger);
    }

    [TestMethod]
    public async Task AnAcceptorWhoseConfirmationDoesNotProveTheInvite_IsRefused_InOneSentence()
    {
        var invites = Invites();
        var (code, _) = invites.Issue("the laptop", PeerRole.StoresHere, PeerTerms.None, NowMs, 3_600_000);
        var (listener, endpoint) = Listen();
        using var heldListener = listener;

        // An acceptor that takes the laptop's offer without the invite's
        // secret, and confirms with neither a signature nor a proof.
        var forger = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.AcceptAsync(
                await listener.AcceptAsync(Cancellation), Now, Cancellation);
            using var exchange = PairingExchange.Start();
            await PeerFrame.ReadAsync(connection.Stream, Cancellation);
            await PeerFrame.WriteAsync(
                connection.Stream,
                new PairAccept(
                    new PairingContribution(_service.Identity, exchange.PublicKey, exchange.Nonce),
                    "service", PeerSessionNegotiation.CurrentVersion, PeerTerms.None, PeerRole.StoresHere),
                Cancellation);
            await PeerFrame.ReadAsync(connection.Stream, Cancellation);
            await PeerFrame.WriteAsync(
                connection.Stream, new PairConfirm(new byte[64], new byte[PairConfirm.InviteMacLength]), Cancellation);
            await DrainAsync(connection.Stream);
        });

        var laptopSide = Task.Run(async () =>
        {
            await using var connection = await PeerTlsConnection.DialAsync(
                endpoint.Address.ToString(), endpoint.Port, Now, Cancellation);
            return await PairingCeremony.OfferWithInviteAsync(
                connection.Stream, _laptop, Grants("laptop"), "laptop", code,
                connection.LocalBinding, connection.RemoteBinding, NowMs, Cancellation);
        });

        var refused = await Assert.ThrowsExactlyAsync<PeerProtocolException>(() => laptopSide);
        Assert.AreEqual("The peer did not prove the invite this code belongs to.", refused.Message);
        await IgnoreFaultAsync(forger);
    }

    [TestMethod]
    public async Task APeerThatGoesAway_IsSaidToHaveClosed_InOneSentence()
    {
        using var stream = new MemoryStream();

        var result = await PairingCeremony.OfferAsync(
            stream, _laptop, Grants("gone"), "laptop", PeerRole.StoresHere, Approve, NowMs, Cancellation);

        Assert.AreEqual("The peer closed before completing the ceremony.", result.Refusal!.Text);
    }

    public void Dispose()
    {
        _cts.Dispose();
        _service.Dispose();
        _laptop.Dispose();
        if (Directory.Exists(_state))
        {
            Directory.Delete(_state, recursive: true);
        }
    }

    private static (Socket Listener, IPEndPoint Endpoint) Listen()
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        return (listener, (IPEndPoint)listener.LocalEndPoint!);
    }

    /// <summary>Reads what the refusing side sends until it closes.</summary>
    private async Task DrainAsync(Stream stream)
    {
        while (await PeerFrame.ReadAsync(stream, Cancellation) is not null)
        {
        }
    }

    /// <summary>A scripted peer may see its connection closed under it; that is not this test's subject.</summary>
    private static async Task IgnoreFaultAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception exception) when (exception is IOException or PeerProtocolException or ObjectDisposedException)
        {
        }
    }

    private static ValueTask<bool> Approve(PairingProspect prospect, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);

    private PeerGrantStore Grants(string name) => PeerGrantStore.Open(Path.Combine(_state, name));

    private PairingInviteStore Invites() => PairingInviteStore.Open(Path.Combine(_state, "invites"));
}
