using Microsoft.Extensions.Logging;
using Bodu;
using FallbackPlan.Protocol.Resources;

namespace FallbackPlan.Protocol;

/// <summary>
/// An authenticated, open session and the peer it belongs to
/// (specification peer-protocol 02 §2). The stream carries the payload the
/// console or a peer replication document defines; this type carries who is
/// on the far end and what version was agreed.
/// </summary>
public sealed class PeerSession
{
    internal PeerSession(
        Stream stream,
        PeerGrant peer,
        ushort version,
        IReadOnlyList<string> features,
        PeerTerms? theirTerms,
        ReadOnlyMemory<byte> binding)
    {
        Stream = stream;
        Peer = peer;
        Version = version;
        Features = features;
        TheirTerms = theirTerms;
        Binding = binding;
    }

    /// <summary>The open duplex stream. What flows over it now is the payload, not the handshake.</summary>
    public Stream Stream { get; }

    /// <summary>The grant the peer authenticated as (02 §3).</summary>
    public PeerGrant Peer { get; }

    /// <summary>The negotiated protocol version (02 §5).</summary>
    public ushort Version { get; }

    /// <summary>
    /// The 32 bytes both ends call this connection (02 §3.5) — a name for one
    /// session that neither side chose and that no other session shares.
    /// </summary>
    /// <remarks>
    /// It is what a payload binds to when it must say *this session* and not
    /// merely *this repository*: a signature over material including these
    /// bytes is one a recording of the exchange cannot replay into a later
    /// connection. Derived from the authentication transcript, so it costs
    /// nothing on the wire — the nonces and channel bindings it names were
    /// already exchanged to prove who is speaking.
    /// </remarks>
    public ReadOnlyMemory<byte> Binding { get; }

    /// <summary>The features in effect (02 §6) — a gated message is sent only when its feature is here.</summary>
    public IReadOnlyList<string> Features { get; }

    /// <summary>Whether a negotiated feature is in effect for this session.</summary>
    /// <param name="feature">The feature name (02 §6).</param>
    public bool Supports(string feature) => Features.Contains(feature, StringComparer.Ordinal);

    /// <summary>
    /// The terms the peer's hello carried — its current terms for this side
    /// when it is the destination (05 §6), or null when it offered none. A
    /// source adopts these as the ones in force; the destination enforces from
    /// its own grant either way.
    /// </summary>
    public PeerTerms? TheirTerms { get; }
}

/// <summary>
/// Drives one connection through the four states of specification peer-protocol
/// 02 §2 — <c>Connected</c> → <c>Encrypted</c> → <c>Authenticated</c> →
/// <c>Open</c> — over a real duplex stream, refusing and closing on any
/// violation.
/// </summary>
/// <remarks>
/// <para>
/// The pieces this composes each exist and are unit-tested in one process;
/// what this adds is the wire. The order is fixed by 02 §3.1: send this side's
/// <see cref="SessionAuth"/> at once without waiting, then take the peer's,
/// answer with the proof, and verify theirs — so authentication is one round
/// trip. Negotiation follows authentication deliberately (02 §4): a stranger
/// has no business learning what a device supports.
/// </para>
/// <para>
/// Every <see cref="PeerProtocolException"/> raised while serving becomes a
/// <see cref="SessionRefuse"/> on the wire before the connection closes (02
/// §6, §8) — a peer is told it was refused and told nothing more, because the
/// detail a refusal could carry is reconnaissance.
/// </para>
/// </remarks>
public static class PeerSessionDriver
{
    /// <summary>Accepts an inbound connection: authenticate the dialler, then open.</summary>
    /// <param name="connection">The TLS connection, its bindings already known.</param>
    /// <param name="keypair">This device's peer keypair.</param>
    /// <param name="grants">The pinned pairings this device holds.</param>
    /// <param name="agentVersion">Informational build string for the hello.</param>
    /// <param name="terms">Terms to offer when this side is the destination (01 §4).</param>
    /// <param name="termsForPeer">
    /// Resolves the terms to offer once the dialler is authenticated — the
    /// per-peer form 05 §6 asks of a destination, whose terms live in the
    /// grant and differ per peer. Takes precedence over <paramref name="terms"/>.
    /// </param>
    /// <param name="offeredFeatures">
    /// What this endpoint offers, defaulting to everything this build supports
    /// (see <see cref="PeerSessionNegotiation.Hello"/>). Narrowing it is how a
    /// test stands an older destination in front of a current source; nothing
    /// in production passes anything but the default.
    /// </param>
    /// <param name="cancellationToken">Cancels the handshake.</param>
    /// <param name="preread">
    /// The connection's first frame, when a routing listener already read it
    /// to decide whether it held a pairing or a session (ADR-0030 Amendment
    /// 3). Consumed in place of the first wire read; everything after it is
    /// unchanged.
    /// </param>
    /// <returns>The open session.</returns>
    /// <exception cref="PeerProtocolException">The peer was refused; a refusal was sent before closing.</exception>
    /// <param name="logger">Where the pairing and session outcome is recorded (ADR-0043).</param>
    public static ValueTask<PeerSession> AcceptAsync(
        PeerTlsConnection connection,
        PeerKeypair keypair,
        PeerGrantStore grants,
        string agentVersion,
        PeerTerms? terms = null,
        Func<PeerGrant, PeerTerms?>? termsForPeer = null,
        IReadOnlyList<string>? offeredFeatures = null,
        (PeerMessageType Type, System.Formats.Cbor.CborReader Body)? preread = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(
            connection, keypair, grants, expected: null, agentVersion, terms, termsForPeer, offeredFeatures,
            requiredFeatures: null, preread, logger, cancellationToken);

    /// <summary>Dials a known peer: authenticate the one expected, then open.</summary>
    /// <param name="connection">The TLS connection, its bindings already known.</param>
    /// <param name="keypair">This device's peer keypair.</param>
    /// <param name="grants">The pinned pairings this device holds.</param>
    /// <param name="expected">The peer this side dialled — an unexpected answer is refused hard (01 §2.5).</param>
    /// <param name="agentVersion">Informational build string for the hello.</param>
    /// <param name="terms">Terms to offer when this side is the destination (01 §4).</param>
    /// <param name="requiredFeatures">
    /// Features this side demands of the peer (02 §6): a peer that does not
    /// offer one is refused at negotiation with
    /// <see cref="PeerRefusalReason.FeatureUnsupported"/> naming it, before any
    /// payload crosses. A source uses this to refuse a destination that cannot
    /// prove possession (04 §1, FR-VER-006); a console demands nothing, because
    /// it stores nothing.
    /// </param>
    /// <param name="offeredFeatures">
    /// What this side offers, or null for everything this build supports (02
    /// §6). A caller narrows it to behave as a peer that does not have a
    /// feature — which is what makes an older pair's behaviour something this
    /// build can exercise rather than only reason about.
    /// </param>
    /// <param name="cancellationToken">Cancels the handshake.</param>
    /// <returns>The open session.</returns>
    /// <exception cref="PeerProtocolException">The peer was refused, or refused this side.</exception>
    /// <param name="logger">Where the pairing and session outcome is recorded (ADR-0043).</param>
    public static ValueTask<PeerSession> DialAsync(
        PeerTlsConnection connection,
        PeerKeypair keypair,
        PeerGrantStore grants,
        PeerIdentity expected,
        string agentVersion,
        PeerTerms? terms = null,
        IReadOnlyList<string>? requiredFeatures = null,
        ILogger? logger = null,
        IReadOnlyList<string>? offeredFeatures = null,
        CancellationToken cancellationToken = default)
    {
        ThrowHelper.ThrowIfNull(expected);
        return RunAsync(
            connection, keypair, grants, expected, agentVersion, terms, termsForPeer: null, offeredFeatures,
            requiredFeatures, preread: null, logger, cancellationToken);
    }

    private static async ValueTask<PeerSession> RunAsync(
        PeerTlsConnection connection,
        PeerKeypair keypair,
        PeerGrantStore grants,
        PeerIdentity? expected,
        string agentVersion,
        PeerTerms? terms,
        Func<PeerGrant, PeerTerms?>? termsForPeer,
        IReadOnlyList<string>? offeredFeatures,
        IReadOnlyList<string>? requiredFeatures,
        (PeerMessageType Type, System.Formats.Cbor.CborReader Body)? preread,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(connection);
        ThrowHelper.ThrowIfNull(keypair);
        ThrowHelper.ThrowIfNull(grants);
        ThrowHelper.ThrowIfNull(agentVersion);

        var stream = connection.Stream;
        var authenticator = new PeerAuthenticator(
            keypair, grants, connection.Role, connection.LocalBinding, connection.RemoteBinding, expected);

        // 02 §4.1: the whole exchange, authentication through hello, within
        // the establishment deadline. Past it the other end is not reachable,
        // whatever it is, and nothing is refused: a refusal is a reason sent
        // to a peer that is listening.
        var deadline = PeerTlsConnection.EstablishmentDeadline;
        using var establishing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        establishing.CancelAfter(deadline);
        var waiting = establishing.Token;

        try
        {
            // 02 §3.1: our claim goes out at once, without waiting for theirs.
            await PeerFrame.WriteAsync(stream, authenticator.Offer(), waiting).ConfigureAwait(false);

            var theirAuth = await ReadAsync<SessionAuth>(
                stream, PeerMessageType.SessionAuth, authenticator, SessionAuth.Read, waiting, preread)
                .ConfigureAwait(false);
            var ourProof = authenticator.Accept(theirAuth);
            await PeerFrame.WriteAsync(stream, ourProof, waiting).ConfigureAwait(false);

            var theirProof = await ReadAsync<SessionAuthProof>(
                stream, PeerMessageType.SessionAuthProof, authenticator, SessionAuthProof.Read, waiting)
                .ConfigureAwait(false);
            var peer = authenticator.Verify(theirProof);

            // 02 §4: negotiation happens in the Authenticated state — the hello
            // and its answer are permitted there and nowhere else. Both sides
            // send a hello without waiting and compute the same answer from the
            // pair, so no acceptance need cross the wire (see
            // PeerSessionNegotiation). Only then does the session Open.
            // The per-peer resolver runs only now, after Verify: terms live in
            // the grant and differ per peer, and only an authenticated peer
            // has one (05 §6).
            var ourHello = PeerSessionNegotiation.Hello(
                agentVersion, termsForPeer is not null ? termsForPeer(peer) : terms, requiredFeatures,
                offeredFeatures);
            await PeerFrame.WriteAsync(stream, ourHello, waiting).ConfigureAwait(false);

            var theirHello = await ReadAsync<SessionHello>(
                stream, PeerMessageType.SessionHello, authenticator, SessionHello.Read, waiting)
                .ConfigureAwait(false);
            var accept = PeerSessionNegotiation.Negotiate(ourHello, theirHello);

            authenticator.Open();
            return new PeerSession(
                stream, peer, accept.Version, accept.Features, theirHello.Terms, authenticator.SessionId);
        }
        catch (PeerProtocolException exception)
        {
            // Tell the peer it was refused and nothing more (02 §8). A
            // refusal that cannot itself be sent — the connection is already
            // gone — is not worth masking the real failure with. A refusal
            // the peer sent is not echoed back: this side was refused, it is
            // refusing nobody.
            if (!exception.ReceivedFromPeer)
            {
                await TryRefuseAsync(stream, exception).ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or IOException
            && establishing.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new IOException(
                Strings.FormatPeerSessionDriver_HandshakeDidNotComplete(PeerTlsConnection.Seconds(deadline)), exception);
        }
    }

    /// <summary>
    /// Reads the frame a listener's connection opens with, which decides
    /// whether it carries a pairing or a session (ADR-0030 Amendment 4),
    /// within the establishment deadline (02 §4.1): a dialler that completed
    /// TLS and says nothing is let go rather than held until the listener
    /// stops.
    /// </summary>
    /// <param name="connection">The accepted connection.</param>
    /// <param name="cancellationToken">The listener's own stop.</param>
    /// <returns>The first frame, or null when the dialler closed cleanly first.</returns>
    /// <exception cref="IOException">Nothing arrived within the deadline.</exception>
    public static async ValueTask<(PeerMessageType Type, System.Formats.Cbor.CborReader Body)?> ReadOpeningFrameAsync(
        PeerTlsConnection connection, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(connection);

        var deadline = PeerTlsConnection.EstablishmentDeadline;
        using var establishing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        establishing.CancelAfter(deadline);
        try
        {
            return await PeerFrame.ReadAsync(connection.Stream, establishing.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or IOException
            && establishing.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new IOException(
                Strings.FormatPeerSessionDriver_NothingSentWithin(PeerTlsConnection.Seconds(deadline)), exception);
        }
    }

    private static async ValueTask<T> ReadAsync<T>(
        Stream stream,
        PeerMessageType expected,
        PeerAuthenticator authenticator,
        Func<System.Formats.Cbor.CborReader, T> read,
        CancellationToken cancellationToken,
        (PeerMessageType Type, System.Formats.Cbor.CborReader Body)? preread = null)
    {
        var frame = preread
            ?? await PeerFrame.ReadAsync(stream, cancellationToken).ConfigureAwait(false)
            ?? throw new PeerProtocolException(
                PeerRefusalReason.Malformed, Strings.FormatPeerSessionDriver_ClosedBeforeExpected(expected));

        var (type, body) = frame;

        if (type == PeerMessageType.SessionRefuse)
        {
            // The peer refused us. Surface its reason as our failure rather
            // than mislabelling it — this side did not violate anything.
            var refusal = SessionRefuse.Read(body);
            throw new PeerProtocolException(refusal.Reason, Strings.FormatPeerSessionDriver_PeerRefused(refusal.Text))
            {
                ReceivedFromPeer = true,
            };
        }

        if (!Enum.IsDefined(type))
        {
            throw new PeerProtocolException(
                PeerRefusalReason.MessageUnknown, Strings.FormatPeerSessionDriver_UnrecognisedMessageType((ushort)type));
        }

        if (!authenticator.Permits(type))
        {
            throw new PeerProtocolException(
                PeerRefusalReason.Malformed, Strings.FormatPeerSessionDriver_NotPermittedState(type, authenticator.State));
        }

        if (type != expected)
        {
            throw new PeerProtocolException(
                PeerRefusalReason.Malformed, Strings.FormatPeerSessionDriver_UnexpectedMessage(expected, type));
        }

        return read(body);
    }

    private static async ValueTask TryRefuseAsync(Stream stream, PeerProtocolException exception)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await PeerFrame.WriteAsync(stream, SessionRefuse.From(exception), timeout.Token).ConfigureAwait(false);

            // Linger until the peer closes. Tearing the connection down the
            // moment the refusal is written turns the peer's in-flight write
            // into a reset, and the reset purges the refusal out of its
            // receive buffer unread — a Revoked told as "broken pipe" loses
            // the one fact the refusal existed to carry (02 §8). Reading
            // until end-of-stream consumes whatever the peer was mid-send on
            // and returns as soon as it has read the refusal and hung up.
            var discard = new byte[4096];
            while (await stream.ReadAsync(discard, timeout.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception refusalFailure) when (refusalFailure is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The peer is gone or unresponsive. The original refusal is what
            // matters and is already propagating.
        }
    }
}
