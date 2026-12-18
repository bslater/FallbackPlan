using Bodu;
using FallbackPlan.Agent.Resources;
using System.Net;
using System.Net.Sockets;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Protocol;
using ProtocolIdentity = FallbackPlan.Protocol.PeerIdentity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Agent;

/// <summary>
/// Hosts the service on the remote binding (ADR-0028 §5; ADR-0030): TLS over
/// TCP on a named interface, off until explicitly enabled, admitting only a
/// client whose device identity is pinned.
/// </summary>
/// <remarks>
/// The shape mirrors <see cref="LocalServiceListener"/> — accept, then serve
/// the command contract through <see cref="ServiceConnectionPump"/> — with one
/// difference that is the whole point of the binding: where the local listener
/// leans on the operating system to say who connected, this one runs the peer
/// session handshake (<see cref="PeerSessionDriver"/>) first, and a connection
/// that does not authenticate as a pinned peer never reaches a command. An
/// unpaired or substituted client is refused on the wire and its socket
/// closed, the service untouched.
/// </remarks>
public sealed class RemoteServiceListener : IAsyncDisposable
{
    private readonly PeerKeypair _keypair;
    private readonly PeerGrantStore _grants;
    private readonly Socket _socket;
    private readonly string _agentVersion;
    private readonly IReadOnlyList<string>? _offeredFeatures;
    private readonly ILogger _log;
    private readonly string? _replicasRoot;
    private readonly string? _spoolRoot;
    private readonly string? _stateDirectory;
    private readonly FallbackPlan.Application.ReplicaOwnerStore? _owners;
    private readonly FallbackPlan.Application.NoticeStore? _notices;
    private readonly TimeProvider? _receiptClock;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _connections = [];
    private readonly Lock _gate = new();
    private readonly EstablishmentLimit _establishing = new();

    /// <summary>How many arrivals were closed since the listener last held one, read and written by the accept loop alone.</summary>
    private int _closedOnArrival;

    private Func<IFallbackPlanService>? _services;
    private Task? _acceptLoop;

    private RemoteServiceListener(
        PeerKeypair keypair,
        PeerGrantStore grants,
        Socket socket,
        string agentVersion,
        ILogger log,
        string? replicationStateDirectory,
        IReadOnlyList<string>? offeredFeatures,
        FallbackPlan.Application.ReplicaOwnerStore? owners,
        FallbackPlan.Application.NoticeStore? notices,
        TimeProvider? receiptClock)
    {
        _keypair = keypair;
        _receiptClock = receiptClock;
        _grants = grants;
        _socket = socket;
        _agentVersion = agentVersion;
        _offeredFeatures = offeredFeatures;
        _log = log;
        _stateDirectory = replicationStateDirectory;
        if (replicationStateDirectory is not null)
        {
            // A peer that stores objects here writes them into a replica store
            // per source repository, chosen locally and never on the wire
            // (peer-protocol 03 §8).
            _replicasRoot = Path.Combine(replicationStateDirectory, "replicas");
            _spoolRoot = Path.Combine(replicationStateDirectory, "spool", "replication");

            // Staged prefixes outlive the session that made them (ADR-0057),
            // so something has to be responsible for the ones no session will
            // ever come back for. Startup is where a process kill — which
            // leaves a prefix nobody closed — is noticed at all.
            PartialSpool.Sweep(_spoolRoot, DateTimeOffset.UtcNow);
            _owners = owners ?? FallbackPlan.Application.ReplicaOwnerStore.Open(replicationStateDirectory);
            _notices = notices ?? FallbackPlan.Application.NoticeStore.Open(replicationStateDirectory);
        }
    }

    /// <summary>
    /// Whether this binding told its peers it verifies a retention signature
    /// over the session identifier (02 §3.5) — and therefore whether it
    /// requires one.
    /// </summary>
    /// <remarks>
    /// A spoke that withheld the feature must also verify the unbound
    /// encoding, or it would be refusing commanders for believing what it said
    /// about itself. Withholding it is a compatibility test standing an older
    /// spoke in front of a current source; nothing in production does.
    /// </remarks>
    private bool OffersSessionBoundRetention =>
        (_offeredFeatures ?? PeerSessionNegotiation.SupportedFeatures)
            .Contains(PeerSessionNegotiation.SessionBoundRetentionFeature, StringComparer.Ordinal);

    /// <summary>The endpoint this listener is bound to, interface and port.</summary>
    public IPEndPoint Endpoint => (IPEndPoint)_socket.LocalEndPoint!;

    /// <summary>
    /// Binds the socket on the validated options, exposing <see cref="Endpoint"/>
    /// but accepting nothing yet.
    /// </summary>
    /// <param name="keypair">This device's peer keypair, proving its identity.</param>
    /// <param name="grants">The pinned pairings; a client not here is refused.</param>
    /// <param name="endpoint">The interface and port to bind, already validated.</param>
    /// <param name="agentVersion">Informational build string for the session hello.</param>
    /// <param name="log">Optional sink for connection-level notes.</param>
    /// <returns>The bound listener; call <see cref="Bind(IFallbackPlanService)"/> to begin serving, dispose to stop.</returns>
    /// <remarks>
    /// Binding and serving are two steps because the endpoint an OS-assigned
    /// port resolves to is what the service must report through
    /// <c>DescribeService</c> — and that service cannot be constructed until the
    /// endpoint is known. So the socket binds first, its endpoint seeds the
    /// service's binding state, and the service is handed back here.
    /// </remarks>
    /// <param name="replicationStateDirectory">
    /// Where a peer that stores objects here keeps its replicas and receive
    /// spool (03 §8). When null, an inbound peer whose grant permits storing
    /// here is refused, because the service has nowhere to put what it offers.
    /// </param>
    /// <param name="offeredFeatures">
    /// What this binding offers in its hello, defaulting to everything this
    /// build supports (see <see cref="PeerSessionNegotiation.Hello"/>).
    /// Narrowing it is how a compatibility test stands an older destination in
    /// front of a current source; nothing in production passes anything but
    /// the default.
    /// </param>
    /// <param name="owners">
    /// The attribution store to serve from, when the process already holds
    /// one — the service runtime's (<see cref="ServiceRuntime.ReplicaOwners"/>),
    /// so an operator's re-attribution (ADR-0053 §3) is what the retrieval
    /// gate sees. Null opens a store of its own over
    /// <paramref name="replicationStateDirectory"/>, which is only right for a
    /// listener with no runtime beside it.
    /// </param>
    /// <param name="notices">
    /// The notice ledger to raise into, when the process already holds one —
    /// the service runtime's (<see cref="ServiceRuntime.Notices"/>), so what
    /// this listener raises is what the running service lists, and an
    /// operator's acknowledgement is what resolves it. The ledger is held in
    /// memory and written whole, so a second one opened over the same file
    /// is invisible to the runtime and is overwritten by its next write. Null
    /// opens one of its own over <paramref name="replicationStateDirectory"/>,
    /// which is only right for a listener with no runtime beside it.
    /// </param>
    /// <param name="receiptClock">
    /// The clock this side stamps a replication receipt's <c>issued_at</c> by,
    /// the system's by default — the one clock a source reads of this side
    /// (NFR-TIME-002). A moved one is how a test stands up a peer whose clock
    /// was set wrong; nothing in production passes anything but the default.
    /// </param>
    public static RemoteServiceListener Start(
        PeerKeypair keypair,
        PeerGrantStore grants,
        IPEndPoint endpoint,
        string agentVersion,
        ILogger? log = null,
        string? replicationStateDirectory = null,
        IReadOnlyList<string>? offeredFeatures = null,
        FallbackPlan.Application.ReplicaOwnerStore? owners = null,
        FallbackPlan.Application.NoticeStore? notices = null,
        TimeProvider? receiptClock = null)
    {
        ThrowHelper.ThrowIfNull(keypair);
        ThrowHelper.ThrowIfNull(grants);
        ThrowHelper.ThrowIfNull(endpoint);

        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(endpoint);
            return Listen(
                keypair, grants, socket, agentVersion, log, replicationStateDirectory, offeredFeatures, owners,
                notices, receiptClock);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Listens on a socket already bound to its address, as
    /// <see cref="Start"/> does on the one it binds, and owns the socket from
    /// then on.
    /// </summary>
    /// <remarks>
    /// A listener that must come back on an address it left listens on the
    /// socket that held the address meanwhile. The address is then never free
    /// for the system to give to another socket, and no state a closed socket
    /// leaves behind can refuse a new bind.
    /// </remarks>
    internal static RemoteServiceListener Listen(
        PeerKeypair keypair,
        PeerGrantStore grants,
        Socket bound,
        string agentVersion,
        ILogger? log = null,
        string? replicationStateDirectory = null,
        IReadOnlyList<string>? offeredFeatures = null,
        FallbackPlan.Application.ReplicaOwnerStore? owners = null,
        FallbackPlan.Application.NoticeStore? notices = null,
        TimeProvider? receiptClock = null)
    {
        ThrowHelper.ThrowIfNull(keypair);
        ThrowHelper.ThrowIfNull(grants);
        ThrowHelper.ThrowIfNull(bound);

        bound.Listen(backlog: 16);
        return new RemoteServiceListener(
            keypair, grants, bound, agentVersion, log ?? NullLogger.Instance,
            replicationStateDirectory, offeredFeatures, owners, notices, receiptClock);
    }

    /// <summary>Begins accepting and serving connections against <paramref name="service"/>.</summary>
    /// <param name="service">The service every authenticated peer commands.</param>
    /// <remarks>Called once, after the socket is bound and the service is built.</remarks>
    public void Bind(IFallbackPlanService service)
    {
        ThrowHelper.ThrowIfNull(service);
        Bind(() => service);
    }

    /// <summary>Begins accepting, building a service per authenticated peer connection.</summary>
    /// <param name="services">
    /// Called once per connection, so a per-connection decorator can hold that
    /// connection's signed-in session (ADR-0045 §5). A paired device still has
    /// to say which person is acting.
    /// </param>
    /// <remarks>Called once, after the socket is bound and the service is built.</remarks>
    public void Bind(Func<IFallbackPlanService> services)
    {
        ThrowHelper.ThrowIfNull(services);

        if (_services is not null)
        {
            throw new InvalidOperationException(Strings.RemoteServiceListener_AlreadyServing);
        }

        _services = services;
        _acceptLoop = AcceptAsync();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _socket.Dispose();

        // Null when the socket bound but Bind was never called — a service that
        // failed to construct between the two steps. Nothing was ever served.
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // Stopping the accept loop by disposing its socket is the
                // ordinary way it ends.
            }
        }

        Task[] outstanding;
        lock (_gate)
        {
            outstanding = [.. _connections];
        }

        await Task.WhenAll(outstanding).ConfigureAwait(false);
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket accepted;
            try
            {
                accepted = await _socket.AcceptAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            // Held or closed before anything is read from it, so a party
            // that never establishes holds no more of the listener than its
            // share (ADR-0225 Amendment 1).
            var place = _establishing.TryHold(((IPEndPoint)accepted.RemoteEndPoint!).Address, out var held, out var refusal);
            if (place is null)
            {
                if (_closedOnArrival++ == 0)
                {
                    Log.PeerConnectionClosedOnArrival(
                        _log, held, new LogLabel(refusal == EstablishmentLimit.Refusal.SourceFull ? "from its address" : "in all"));
                }

                accepted.Dispose();
                continue;
            }

            if (_closedOnArrival > 0)
            {
                Log.PeerConnectionsClosedOnArrival(_log, _closedOnArrival);
                _closedOnArrival = 0;
            }

            var connection = ServeAsync(accepted, place);
            lock (_gate)
            {
                _connections.RemoveAll(task => task.IsCompleted);
                _connections.Add(connection);
            }
        }
    }

    /// <summary>
    /// Serves one invite-authenticated pairing (01 §2.7). No human is prompted
    /// on this side: the operator approved when they issued the invite, and
    /// the dialler's MAC over the transcript and channel bindings is what
    /// proves it holds the code that issuance created.
    /// </summary>
    private async Task ServeInvitePairingAsync(PeerTlsConnection connection, System.Formats.Cbor.CborReader body)
    {
        if (_stateDirectory is null)
        {
            Log.PairingWithoutState(_log);
            return;
        }

        try
        {
            var offer = PairOffer.Read(body);
            var invites = PairingInviteStore.Open(_stateDirectory);
            var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var result = await PairingCeremony.AcceptWithInviteAsync(
                connection.Stream, offer, _keypair, _grants, Environment.MachineName, invites,
                initiatorBinding: connection.RemoteBinding, responderBinding: connection.LocalBinding,
                now, _stopping.Token).ConfigureAwait(false);

            if (result.Grant is { } grant)
            {
                var paired = LogId.Fingerprint(grant.Identity.Fingerprint);
                Log.PeerPaired(_log, new LogLabel(grant.Label), paired);

                // Durable, not just a log line: the issuing operator learns who
                // redeemed their invite even if they were away (FR-DEST-008's
                // posture, applied to arrivals).
                _notices!.Raise(
                    $"pairing-invite-redeemed:{grant.Identity.Fingerprint}",
                    Redeemed(grant.Label, grant.Identity.Fingerprint, grant.Role),
                    now);
            }
            else
            {
                Log.PairingRefused(
                    _log, new LogLabel(result.Refusal?.Reason.ToString() ?? "unknown"), result.Refusal?.Text ?? string.Empty);
            }
        }
        catch (PeerProtocolException refusal)
        {
            Log.PairingRefused(_log, new LogLabel(refusal.Reason.ToString()), refusal.Message);
        }
    }

    /// <summary>The notice that a pairing invite was redeemed, in the sentence for the role the peer paired as.</summary>
    /// <param name="label">The new peer's label.</param>
    /// <param name="fingerprint">The new peer's fingerprint.</param>
    /// <param name="role">What the pairing lets it do.</param>
    internal static string Redeemed(string label, string fingerprint, PeerRole role) => role switch
    {
        PeerRole.StoresHere => Strings.FormatRemoteServiceListener_RedeemedAsSource(label, fingerprint),
        PeerRole.StoresForUs => Strings.FormatRemoteServiceListener_RedeemedAsDestination(label, fingerprint),
        _ => Strings.FormatRemoteServiceListener_RedeemedAsBoth(label, fingerprint),
    };

    /// <summary>
    /// The notice that a peer ended the peering, in the sentence for what its
    /// notice gave: its reason, a suggested grace, both or neither.
    /// </summary>
    /// <param name="label">The peer's label.</param>
    /// <param name="fingerprint">The peer's fingerprint.</param>
    /// <param name="termination">The peer's termination notice.</param>
    internal static string Ended(string label, string fingerprint, PeeringTermination termination) =>
        (termination.Reason.Length > 0, termination.GraceDays > 0) switch
        {
            (true, true) => Strings.FormatRemoteServiceListener_EndedWithReasonAndGrace(
                label, fingerprint, termination.Reason, termination.GraceDays),
            (true, false) => Strings.FormatRemoteServiceListener_EndedWithReason(label, fingerprint, termination.Reason),
            (false, true) => Strings.FormatRemoteServiceListener_EndedWithGrace(label, fingerprint, termination.GraceDays),
            (false, false) => Strings.FormatRemoteServiceListener_Ended(label, fingerprint),
        };

    /// <summary>Serves one connection the listener holds, from its TLS accept to its end.</summary>
    /// <param name="accepted">The connection.</param>
    /// <param name="place">Its place among those not yet established, let go once its session is open or it ends.</param>
    private async Task ServeAsync(Socket accepted, IDisposable place)
    {
        try
        {
            await using var connection = await PeerTlsConnection.AcceptAsync(
                accepted, DateTimeOffset.UtcNow, _stopping.Token).ConfigureAwait(false);

            // The first frame decides what this connection is (ADR-0030
            // Amendment 3): a pairing offer redeems an invite; anything else
            // is the session handshake, handed on with the frame it opened
            // with. An unpaired dialler with no valid invite is refused either
            // way — by the ceremony there, by the authenticator here. One that
            // sends nothing is let go at the establishment deadline (ADR-0225).
            var first = await PeerSessionDriver.ReadOpeningFrameAsync(connection, _stopping.Token).ConfigureAwait(false);
            if (first is null)
            {
                return;
            }

            if (first.Value.Type == PeerMessageType.PairOffer)
            {
                await ServeInvitePairingAsync(connection, first.Value.Body).ConfigureAwait(false);
                return;
            }

            PeerSession session;
            try
            {
                // The gate the local binding does not need: authenticate the
                // dialler as a pinned peer before a command can cross. An
                // unpaired or substituted client is refused here and never
                // reaches the service.
                // The hello carries this side's current terms for the peer it
                // authenticated as — the destination announcing what its own
                // grant will enforce (peer-protocol 05 §6). A console grant
                // stores nothing here, so it is offered none.
                session = await PeerSessionDriver.AcceptAsync(
                    connection, _keypair, _grants, _agentVersion, terms: null,
                    termsForPeer: grant => grant.Role is PeerRole.StoresHere or PeerRole.Both ? grant.Terms : null,
                    offeredFeatures: _offeredFeatures,
                    preread: first,
                    logger: _log,
                    cancellationToken: _stopping.Token).ConfigureAwait(false);
            }
            catch (PeerProtocolException refusal)
            {
                Log.RemoteRefused(_log, new LogLabel(refusal.Reason.ToString()), refusal.Message);
                return;
            }

            place.Dispose();
            var peer = DescribePeer(session.Peer.Identity);
            var fingerprint = LogId.Fingerprint(session.Peer.Identity.Fingerprint);
            Log.PeerAuthenticated(_log, fingerprint);

            // The grant's role decides which payload the open stream carries
            // (peer-protocol 03 §1). A peer entitled to store objects here speaks
            // the replication payload; anything else — a console — speaks the
            // ADR-0028 command contract, exactly as the local binding does.
            if (session.Peer.Role is PeerRole.StoresHere or PeerRole.Both)
            {
                if (_replicasRoot is null)
                {
                    Log.ReplicationWithoutReplicas(_log, fingerprint);
                    return;
                }

                // The first payload frame routes the session: an owner asking
                // to read its replica back speaks retrieval (peer-protocol
                // 07, ADR-0041); everything else is the replication payload,
                // handed its already-read first frame.
                var payload = await PeerFrame.ReadAsync(session.Stream, _stopping.Token).ConfigureAwait(false);
                if (payload is null)
                {
                    return;
                }

                // A claim comes before retrieval can succeed rather than
                // instead of it: the claimant asks for the attribution to
                // follow it to the device identity it now has (03 §6,
                // ADR-0053), after which the ordinary retrieval gate lets it
                // read. A rebuilt machine dials, claims, and dials again. The
                // ceremony opens with an empty frame; the claim itself comes
                // only after this side has said which derivations to run, so
                // a claim arriving first is a peer speaking the wrong shape.
                if (payload.Value.Type == PeerMessageType.ReplicationClaim)
                {
                    var wrongShape = new PeerProtocolException(
                        PeerRefusalReason.Malformed,
                        Strings.RemoteServiceListener_ClaimMustOpenFirst);
                    await ReplicationWire.TryRefuseAsync(session.Stream, wrongShape).ConfigureAwait(false);
                    throw wrongShape;
                }

                if (payload.Value.Type == PeerMessageType.ReplicationClaimOpen)
                {
                    // Named rather than left to fall through to the offer
                    // reader, which would refuse with "expected a replication
                    // offer" — true, and no use at all to somebody whose
                    // recovery has just stopped. The feature's name is what
                    // tells them this destination is the half of the pair
                    // that needs updating.
                    if (!session.Supports(PeerSessionNegotiation.ReplicaClaimFeature))
                    {
                        // Refused on the wire before it is thrown: the catch
                        // below assumes a responder already answered, and a
                        // claimant that got silence instead of a reason would
                        // be left guessing at the worst possible moment.
                        var unsupported = new PeerProtocolException(
                            PeerRefusalReason.FeatureUnsupported,
                            Strings.RemoteServiceListener_ClaimNotOffered);
                        await ReplicationWire.TryRefuseAsync(session.Stream, unsupported).ConfigureAwait(false);
                        throw unsupported;
                    }

                    var claimed = await ClaimResponder.ServeAsync(
                        _replicasRoot, session.Stream, session.Peer, _owners!, _notices!, _grants,
                        session.Binding, _stopping.Token)
                        .ConfigureAwait(false);
                    Log.ReplicaClaimed(_log, fingerprint, claimed.Count);
                    return;
                }

                // An owner offering replacements for blobs its sweep found
                // damaged here (peer-protocol 08, ADR-0100). Its own session,
                // like retrieval's, because the sweep that finds the damage
                // has no push to ride, and retrieval holds no write path.
                if (payload.Value.Type == PeerMessageType.RepairOffer)
                {
                    // Sending a gated message outside the negotiated
                    // intersection is a violation, not a capability probe
                    // (02 §6).
                    if (!session.Supports(PeerSessionNegotiation.ReplicaRepairFeature))
                    {
                        var unsupported = new PeerProtocolException(
                            PeerRefusalReason.FeatureUnsupported,
                            Strings.RemoteServiceListener_RepairNotNegotiated);
                        await ReplicationWire.TryRefuseAsync(session.Stream, unsupported).ConfigureAwait(false);
                        throw unsupported;
                    }

                    var replaced = await RepairResponder.ServeAsync(
                        _replicasRoot, _spoolRoot!, session.Stream, session.Peer, _owners!,
                        payload.Value.Body, _stopping.Token)
                        .ConfigureAwait(false);
                    Log.ReplicaRepaired(_log, fingerprint, replaced);
                    return;
                }

                if (payload.Value.Type == PeerMessageType.RetrieveOpen
                    && session.Supports(PeerSessionNegotiation.RetrievalFeature))
                {
                    await RetrievalResponder.ServeAsync(
                        _replicasRoot, session.Stream, session.Peer, _owners!,
                        RetrieveOpen.Read(payload.Value.Body), _stopping.Token,
                        session.Supports(PeerSessionNegotiation.ChunkPossessionFeature))
                        .ConfigureAwait(false);
                    Log.RetrievalServed(_log, fingerprint);
                    return;
                }

                var outcome = await ReplicationResponder.ServeAsync(
                    _replicasRoot, _spoolRoot!, session.Stream, session.Peer, _owners!,
                    session.Supports(PeerSessionNegotiation.RetentionInstructionFeature),
                    session.Supports(PeerSessionNegotiation.DestinationVerificationFeature),
                    session.Supports(PeerSessionNegotiation.PartialObjectResumeFeature),
                    // Judged from what THIS binding offers, never from the
                    // negotiated intersection. A retention signature must
                    // cover the session for this spoke to act on it, and the
                    // intersection is half the source's to choose — so reading
                    // the requirement out of it would let the party being
                    // checked decide it (02 §6). What this build offers is a
                    // fact about this build.
                    OffersSessionBoundRetention ? session.Binding : default,
                    new ReplicationResponder.ReceiptIssuer(
                        session.Binding, _keypair,
                        _stateDirectory is null ? null : DeletionReceiptStore.Open(_stateDirectory),
                        _stateDirectory is null ? null : ReplicationReceiptStore.Open(_stateDirectory),
                        _receiptClock),
                    _stopping.Token,
                    preread: payload)
                    .ConfigureAwait(false);

                if (outcome.ReplicationReceiptFilingProblem is { } replicationProblem)
                {
                    Log.ReplicationReceiptNotFiled(_log, fingerprint, replicationProblem);
                }

                if (outcome.DeletionReceiptFilingProblem is { } deletionProblem)
                {
                    Log.DeletionReceiptNotFiled(_log, fingerprint, deletionProblem);
                }

                if (outcome.Termination is { } termination)
                {
                    // The peering ended, said so, and both sides now know: the
                    // notice survives restarts until a human acknowledges it,
                    // and the grant goes — what this device already stores for
                    // that peer is its own to keep or evict on its own
                    // timetable (01 §3, ADR-0030 Amendment 2).
                    var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _notices!.Raise(
                        $"peering-terminated:{session.Peer.Identity.Fingerprint}",
                        Ended(session.Peer.Label, session.Peer.Identity.Fingerprint, termination),
                        now);
                    _grants.Revoke(session.Peer.Identity);
                    Log.PeeringTerminated(_log, fingerprint);
                    return;
                }

                Log.Replicated(_log, outcome.Committed, fingerprint);
                return;
            }

            // The open TLS stream carries the command contract (ADR-0030;
            // peer-protocol 02 §9 withholds key material and plaintext).
            await ServiceConnectionPump.RunAsync(session.Stream, _services!(), peer, _log, _stopping.Token)
                .ConfigureAwait(false);
        }
        catch (PeerProtocolException refusal)
        {
            // A replication exchange that violated the protocol was refused on
            // the wire by the responder; it ends this connection and no other.
            Log.RemoteRefused(_log, new LogLabel(refusal.Reason.ToString()), refusal.Message);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // A remote client that drops, or a handshake that fails at the TLS
            // layer, ends its own connection and nothing else.
            Log.RemoteEnded(_log, exception.Message);
        }
        finally
        {
            place.Dispose();
        }
    }

    private static string DescribePeer(ProtocolIdentity identity) => $"peer {identity.Fingerprint}";
}
