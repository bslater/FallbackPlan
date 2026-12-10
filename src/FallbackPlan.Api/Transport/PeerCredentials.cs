using Bodu;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using FallbackPlan.Domain;

namespace FallbackPlan.Api.Transport;

/// <summary>
/// Who is on the other end of a local connection, as the operating system
/// reports it ([T-16](../../../docs/threat-model.md)).
/// </summary>
/// <remarks>
/// This is identification layered on top of authentication, not a substitute
/// for it. The endpoint lives in a directory only the service account may
/// write, so the filesystem has already decided <i>whether</i> a caller may
/// connect; this answers <i>who</i> connected. Where the platform will not say,
/// the answer is <see cref="PeerIdentity.Unknown"/> — an invented identity
/// would be worse than an absent one.
/// </remarks>
public static class PeerCredentials
{
    /// <summary>Reads the caller's identity from a connected socket.</summary>
    /// <param name="socket">The accepted socket.</param>
    /// <returns>The caller's identity, or <see cref="PeerIdentity.Unknown"/>.</returns>
    /// <remarks>
    /// The kernel's answer is <see cref="SocketPeer"/>'s, which the snapshot
    /// helper admits its callers by too (ADR-0072 Amendment 3). Linux names
    /// the process as well as the account; macOS names only the account.
    /// </remarks>
    public static PeerIdentity Read(Socket socket)
    {
        ThrowHelper.ThrowIfNull(socket);

        if (SocketPeer.Read(socket.SafeHandle) is not { } peer)
        {
            return PeerIdentity.Unknown;
        }

        var name = peer.ProcessId >= 0
            ? string.Create(CultureInfo.InvariantCulture, $"uid {peer.UserId}, pid {peer.ProcessId}")
            : string.Create(CultureInfo.InvariantCulture, $"uid {peer.UserId}");
        return new PeerIdentity(true, peer.UserId, peer.ProcessId, name);
    }

    /// <summary>Reads the caller's identity from a connected named pipe.</summary>
    /// <param name="pipe">The connected server pipe.</param>
    /// <returns>The caller's identity, or <see cref="PeerIdentity.Unknown"/>.</returns>
    [SupportedOSPlatform("windows")]
    public static PeerIdentity Read(NamedPipeServerStream pipe)
    {
        ThrowHelper.ThrowIfNull(pipe);

        try
        {
            return new PeerIdentity(true, -1, -1, pipe.GetImpersonationUserName());
        }
        catch (IOException)
        {
            return PeerIdentity.Unknown;
        }
        catch (InvalidOperationException)
        {
            return PeerIdentity.Unknown;
        }
    }
}
