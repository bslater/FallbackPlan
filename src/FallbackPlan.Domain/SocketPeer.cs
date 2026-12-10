using Bodu;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FallbackPlan.Domain;

/// <summary>
/// The account, and where the platform says it the process, on the other end
/// of a connected Unix domain socket, as the kernel reports it (threat model
/// T-16).
/// </summary>
/// <remarks>
/// <para>
/// Sits in Domain for the reason <see cref="SparseFile"/> gives: the
/// service's local binding identifies who called it, and the snapshot helper
/// admits or refuses its caller by the same answer (ADR-0072 Amendment 3), and
/// Domain is the one assembly both may reach. Either end of a connection may
/// ask: a server learns who connected, and a client who is listening.
/// </para>
/// <para>
/// It takes the socket's handle, not the socket: asking who holds the other
/// end of a connection already made opens nothing, and Domain names no
/// network type (NFR-PRIV-001).
/// </para>
/// </remarks>
/// <param name="UserId">The account's user id.</param>
/// <param name="ProcessId">The process's id, or -1 where the platform does not say it.</param>
public readonly partial record struct SocketPeer(uint UserId, int ProcessId)
{
    /// <summary>Linux's <c>SOL_SOCKET</c>, the level SO_PEERCRED lives under.</summary>
    private const int SolSocketLinux = 1;

    /// <summary>Linux's <c>SO_PEERCRED</c>.</summary>
    private const int SoPeerCredLinux = 17;

    /// <summary>The size of Linux's <c>struct ucred</c>: a pid, a uid and a gid, 32 bits each.</summary>
    private const int UcredBytes = 12;

    /// <summary>Who is on the other end of a connected Unix domain socket.</summary>
    /// <param name="socket">The socket's handle.</param>
    /// <returns>The peer, or null where the platform will not say: an invented identity would be worse than an absent one.</returns>
    public static SocketPeer? Read(SafeHandle socket)
    {
        ThrowHelper.ThrowIfNull(socket);

        var added = false;
        try
        {
            socket.DangerousAddRef(ref added);
            var descriptor = (int)socket.DangerousGetHandle();
            if (OperatingSystem.IsLinux())
            {
                return ReadLinux(descriptor);
            }

            return OperatingSystem.IsMacOS() ? ReadMacOs(descriptor) : null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (added)
            {
                socket.DangerousRelease();
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private static unsafe SocketPeer? ReadLinux(int descriptor)
    {
        // struct ucred { pid_t pid; uid_t uid; gid_t gid; }. A short answer is
        // not a credential: reading a partly-filled buffer would invent a pid
        // and a uid out of zeroes.
        var ucred = stackalloc int[3];
        var length = (uint)UcredBytes;
        return Native.GetSocketOption(descriptor, SolSocketLinux, SoPeerCredLinux, ucred, &length) == 0 && length >= UcredBytes
            ? new SocketPeer((uint)ucred[1], ucred[0])
            : null;
    }

    [SupportedOSPlatform("macos")]
    private static SocketPeer? ReadMacOs(int descriptor)
    {
        // getpeereid is the documented API and avoids reasoning about the
        // layout of struct xucred, which has changed shape historically.
        try
        {
            return Native.GetPeerEid(descriptor, out var effectiveUser, out _) == 0 ? new SocketPeer(effectiveUser, -1) : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    private static unsafe partial class Native
    {
        [SupportedOSPlatform("linux")]
        [LibraryImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
        internal static partial int GetSocketOption(int socket, int level, int option, void* value, uint* length);

        [SupportedOSPlatform("macos")]
        [LibraryImport("libc", EntryPoint = "getpeereid", SetLastError = true)]
        internal static partial int GetPeerEid(int socket, out uint effectiveUser, out uint effectiveGroup);
    }
}
