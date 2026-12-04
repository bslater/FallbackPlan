using Bodu;
using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FallbackPlan.Protocol.Resources;

namespace FallbackPlan.Protocol;

/// <summary>
/// One TLS 1.3 connection to a peer, and the two channel bindings the
/// authentication is bound to (specification peer-protocol 02 §1).
/// </summary>
/// <remarks>
/// <para>
/// The TLS here encrypts and authenticates <b>nobody</b>. Each side presents a
/// fresh self-signed certificate made for this connection and discarded with
/// it, and each side's validation callback accepts whatever the other
/// presents: 02 §1 makes no trust decision during the handshake, because the
/// only key that matters is the pinned peer key, checked afterwards in 02 §3.
/// A certificate here is a container for an ephemeral public key and nothing
/// more.
/// </para>
/// <para>
/// What the handshake produces that the protocol needs is the pair of
/// <see cref="LocalBinding"/> and <see cref="RemoteBinding"/> hashes — SHA-256
/// over each side's certificate <c>SubjectPublicKeyInfo</c> — which
/// <see cref="PeerAuthenticator"/> binds the real Ed25519 proof to. A relay
/// that terminated TLS on both sides would present its own certificates and so
/// change these hashes, which is what the binding exists to catch.
/// </para>
/// </remarks>
public sealed class PeerTlsConnection : IAsyncDisposable
{
    private static readonly TimeSpan DefaultEstablishmentDeadline = TimeSpan.FromSeconds(30);

    private static readonly AsyncLocal<TimeSpan?> EstablishmentDeadlineInFlow = new();

    private readonly EphemeralTlsCertificate _certificate;
    private readonly SslStream _stream;

    private PeerTlsConnection(
        EphemeralTlsCertificate certificate,
        SslStream stream,
        PeerSessionRole role,
        byte[] localBinding,
        byte[] remoteBinding)
    {
        _certificate = certificate;
        _stream = stream;
        Role = role;
        LocalBinding = localBinding;
        RemoteBinding = remoteBinding;
    }

    /// <summary>
    /// How long each step of establishing a connection may wait on the other
    /// end before the connection is given up as not reachable (peer-protocol
    /// 02 §4.1, ADR-0225): the dial and its TLS handshake, the session's
    /// authentication and hello, and a listener's wait for a connection's
    /// first frame. Thirty seconds; a property rather than a constant so that
    /// a test can shorten it, and scoped to the flow that sets it, so a test
    /// shortens it for the listener or runtime it then starts and for nothing
    /// that runs beside it.
    /// </summary>
    internal static TimeSpan EstablishmentDeadline
    {
        get => EstablishmentDeadlineInFlow.Value ?? DefaultEstablishmentDeadline;
        set => EstablishmentDeadlineInFlow.Value = value;
    }

    /// <summary>The encrypted duplex stream the frames flow over.</summary>
    public Stream Stream => _stream;

    /// <summary>Which end of the connection this side is.</summary>
    public PeerSessionRole Role { get; }

    /// <summary>This side's channel binding — SHA-256 of the certificate it presented.</summary>
    public byte[] LocalBinding { get; }

    /// <summary>The peer's channel binding — SHA-256 of the certificate it presented.</summary>
    public byte[] RemoteBinding { get; }

    /// <summary>
    /// Wraps an accepted socket in TLS as the responder (server) end.
    /// </summary>
    /// <param name="socket">A freshly accepted, connected socket.</param>
    /// <param name="now">The clock, for the throwaway certificate's window.</param>
    /// <param name="cancellationToken">Cancels the handshake.</param>
    /// <returns>The connection; dispose to close and destroy the ephemeral key.</returns>
    /// <exception cref="IOException">
    /// The TLS handshake did not complete, however the platform reported it; the
    /// platform's own exception is the inner one. Or the dialler did not
    /// complete it within <see cref="EstablishmentDeadline"/>.
    /// </exception>
    public static async ValueTask<PeerTlsConnection> AcceptAsync(
        Socket socket, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(socket);
        var deadline = EstablishmentDeadline;
        using var establishing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        establishing.CancelAfter(deadline);
        return await EstablishAsync(
                socket, PeerSessionRole.Responder, host: null, now, deadline, establishing.Token, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Dials a peer and wraps the connection in TLS as the initiator (client) end.
    /// </summary>
    /// <param name="host">The host to dial.</param>
    /// <param name="port">The port to dial.</param>
    /// <param name="now">The clock, for the throwaway certificate's window.</param>
    /// <param name="cancellationToken">Cancels the connect and handshake.</param>
    /// <returns>The connection; dispose to close and destroy the ephemeral key.</returns>
    /// <exception cref="IOException">
    /// The TLS handshake did not complete, however the platform reported it; the
    /// platform's own exception is the inner one. Or the connection and its
    /// handshake did not complete within <see cref="EstablishmentDeadline"/>,
    /// which an address that accepts and never answers would otherwise hold
    /// for as long as the caller's token lives.
    /// </exception>
    public static async ValueTask<PeerTlsConnection> DialAsync(
        string host, int port, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(host);

        // One deadline over the connect and the handshake together: what the
        // dialler is owed by then is a connection it can authenticate over.
        var deadline = EstablishmentDeadline;
        using var establishing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        establishing.CancelAfter(deadline);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            try
            {
                await socket.ConnectAsync(host, port, establishing.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException(Strings.FormatPeerTlsConnection_ConnectDidNotComplete(Seconds(deadline)));
            }

            return await EstablishAsync(
                    socket, PeerSessionRole.Initiator, host, now, deadline, establishing.Token, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync().ConfigureAwait(false);
        _certificate.Dispose();
    }

    /// <summary>
    /// A deadline in seconds as a message states it: "30", "1", "0.3".
    /// </summary>
    /// <param name="deadline">The deadline.</param>
    internal static string Seconds(TimeSpan deadline) =>
        deadline.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    private static async ValueTask<PeerTlsConnection> EstablishAsync(
        Socket socket,
        PeerSessionRole role,
        string? host,
        DateTimeOffset now,
        TimeSpan deadline,
        CancellationToken establishing,
        CancellationToken cancellationToken)
    {
        // A day either side of now. 02 §1 makes no trust decision about this
        // certificate, so the window is read by nobody — but a validity that
        // straddles the moment keeps a strict TLS stack from rejecting it for
        // a reason that has nothing to do with what it is.
        var certificate = EphemeralTlsCertificate.Create(now.AddDays(-1), now.AddDays(1));
        SslStream? stream = null;

        // CA5359 warns that the validation callbacks accept any certificate.
        // That is the design, not an oversight: peer-protocol 02 §1 requires
        // that NO trust decision occur during the TLS handshake — the only key
        // that matters is the pinned peer key, checked afterwards in 02 §3
        // against a transcript bound to these very certificates. Validating a
        // name or chain here would be validating a throwaway self-signed cert
        // that authenticates nobody.
#pragma warning disable CA5359
        try
        {
            stream = new SslStream(new NetworkStream(socket, ownsSocket: true), leaveInnerStreamOpen: false);

            // 1.2 alongside 1.3, on every platform (02 §1): one supported
            // platform's TLS stack cannot speak 1.3 at all, and negotiation
            // needs both ends to overlap, so pinning 1.3 anywhere means that
            // platform can peer with nobody. Two 1.3-capable ends still land
            // on 1.3 — the protocol's own downgrade sentinels see to it — and
            // no security property here derives from the version: identity is
            // the pinned-key proof of 02 §3, bound to these certificates.
            const SslProtocols AcceptedProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;

            try
            {
                if (role == PeerSessionRole.Responder)
                {
                    await stream.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions
                        {
                            ServerCertificate = certificate.Certificate,
                            // The peer must present a certificate — the binding needs
                            // one — but the platform validates none of it (02 §1).
                            ClientCertificateRequired = true,
                            RemoteCertificateValidationCallback = static (_, _, _, _) => true,
                            EnabledSslProtocols = AcceptedProtocols,
                        },
                        establishing).ConfigureAwait(false);
                }
                else
                {
                    await stream.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions
                        {
                            // A placeholder the server ignores; there is no name to
                            // validate on either side.
                            TargetHost = host ?? "fallbackplan-peer",
                            ClientCertificates = [certificate.Certificate],
                            RemoteCertificateValidationCallback = static (_, _, _, _) => true,
                            EnabledSslProtocols = AcceptedProtocols,
                        },
                        establishing).ConfigureAwait(false);
                }
            }
            catch (Exception failure) when (
                failure is OperationCanceledException or AuthenticationException or IOException
                && establishing.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The deadline, not the caller: however the platform reported
                // a handshake cut off mid-wait, it is one that nothing answered
                // in time, and the dialler names the peer unreachable for it.
                throw new IOException(
                    Strings.FormatPeerTlsConnection_HandshakeDidNotComplete(
                        Strings.FormatPeerTlsConnection_NothingAnsweredWithin(Seconds(deadline))),
                    failure);
            }
            catch (Exception failure) when (failure is AuthenticationException or IOException)
            {
                // No trust decision occurs in the handshake (02 §1), so one
                // that fails says only that the connection could not be had.
                // The platform says so as an authentication error on one stack
                // and an end of stream on another; a caller that names a peer
                // unreachable must not have to know which.
                throw new IOException(Strings.FormatPeerTlsConnection_HandshakeDidNotComplete(Describe(failure)), failure);
            }

            var remote = stream.RemoteCertificate
                ?? throw new PeerProtocolException(
                    PeerRefusalReason.AuthenticationFailed, "The peer presented no certificate to bind to.");

            using var remoteCertificate = new X509Certificate2(remote);
            var remoteBinding = EphemeralTlsCertificate.BindingOf(remoteCertificate);

            return new PeerTlsConnection(certificate, stream, role, certificate.PublicKeyHash, remoteBinding);
        }
        catch
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                socket.Dispose();
            }

            certificate.Dispose();
            throw;
        }
#pragma warning restore CA5359
    }

    /// <summary>
    /// Every message from the failure down to its innermost cause, joined:
    /// the outermost alone is often only "see inner exception", and the
    /// innermost is the platform's own account of what went wrong.
    /// </summary>
    private static string Describe(Exception failure)
    {
        List<string> said = [];
        for (Exception? cause = failure; cause is not null; cause = cause.InnerException)
        {
            said.Add(cause.Message);
        }

        return string.Join(" — ", said);
    }
}
