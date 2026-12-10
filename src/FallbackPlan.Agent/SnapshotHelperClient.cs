using Bodu;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.Agent;

/// <summary>
/// The agent's end of the snapshot helper's boundary (ADR-0072 Amendment 3):
/// one request a connection, answered within a bounded time, asked only of a
/// helper running as root, an administrator, or the agent's own account.
/// </summary>
/// <remarks>
/// It lives here rather than beside the provider in <c>Filesystem.Local</c>
/// because it opens a socket, and the scanner may not (NFR-PRIV-001).
/// </remarks>
/// <param name="address">The helper's address; its own by default.</param>
public sealed class SnapshotHelperClient(string? address = null) : ISnapshotHelper
{
    /// <summary>How long a connection to the helper's pipe is waited for, where a pipe of its name exists.</summary>
    private const int PipeConnectMilliseconds = 2_000;

    /// <summary>The address asked.</summary>
    public string Address { get; } = address ?? SnapshotHelperAddress.Default;

    /// <summary>
    /// How long a request waits for its answer, connecting included. A shadow
    /// copy takes seconds to make, and a helper that has not answered in a
    /// minute is not going to.
    /// </summary>
    public TimeSpan AnswerWithin { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Runs once a connection is made and before the request is written, as a
    /// machine slow to send it would wait there. Set it in the flow whose
    /// request it is for; null, the production value, waits for nothing.
    /// </summary>
    internal static Func<CancellationToken, Task>? BeforeAsking
    {
        get => BeforeAskingInFlow.Value;
        set => BeforeAskingInFlow.Value = value;
    }

    private static readonly AsyncLocal<Func<CancellationToken, Task>?> BeforeAskingInFlow = new();

    /// <inheritdoc />
    public async ValueTask<HelperMessage> AskAsync(HelperMessage request, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(request);

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(AnswerWithin);
        try
        {
            var stream = await ConnectAsync(bounded.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                if (BeforeAsking is { } waiting)
                {
                    await waiting(bounded.Token).ConfigureAwait(false);
                }

                // A helper that refuses its caller by who it is answers before it
                // reads, and may have closed before the request is written. Its
                // answer is still there to read, and says more than the failed
                // write does.
                IOException? unsent = null;
                try
                {
                    await SnapshotHelperProtocol.WriteAsync(stream, request, bounded.Token).ConfigureAwait(false);
                }
                catch (IOException failed)
                {
                    unsent = failed;
                }

                if (await SnapshotHelperProtocol.ReadAnswerAsync(stream, bounded.Token).ConfigureAwait(false) is { } answer)
                {
                    return answer;
                }

                throw unsent is null
                    ? SnapshotHelperUnavailableException.ClosedUnanswered()
                    : SnapshotHelperUnavailableException.Unreadable(unsent);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw SnapshotHelperUnavailableException.NoAnswer(AnswerWithin.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }
        catch (Exception unreadable) when (unreadable is HelperProtocolException or IOException)
        {
            throw SnapshotHelperUnavailableException.Unreadable(unreadable);
        }
    }

    /// <summary>
    /// Whether what listens at the helper's address may be the helper: an
    /// account that holds privilege — root, the system, the administrators —
    /// or the agent's own, which can do nothing to it the agent could not.
    /// </summary>
    /// <param name="helperAccount">The listener's account: a user id, or a security identifier.</param>
    /// <param name="helperPrivileged">Whether that account holds privilege.</param>
    /// <param name="self">The agent's own account, in the same form.</param>
    /// <returns>Whether to ask it.</returns>
    internal static bool MayBeTheHelper(string helperAccount, bool helperPrivileged, string self) =>
        helperPrivileged || string.Equals(helperAccount, self, StringComparison.Ordinal);

    private async ValueTask<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return await ConnectPipeAsync(cancellationToken).ConfigureAwait(false);
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(SnapshotHelperAddress.SocketIn(Address)), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SocketException refused)
        {
            socket.Dispose();
            throw refused.SocketErrorCode == SocketError.AccessDenied
                ? SnapshotHelperUnavailableException.NotAdmitted(refused)
                : SnapshotHelperUnavailableException.NoHelper(refused);
        }
        catch (OperationCanceledException)
        {
            socket.Dispose();
            throw;
        }

        var self = FileOwnership.EffectiveUserId.ToString(CultureInfo.InvariantCulture);
        var helper = SocketPeer.Read(socket.SafeHandle);
        if (helper is not { } listener
            || !MayBeTheHelper(listener.UserId.ToString(CultureInfo.InvariantCulture), listener.UserId == 0, self))
        {
            socket.Dispose();
            throw SnapshotHelperUnavailableException.NotTheHelper(
                helper is { } named ? string.Create(CultureInfo.InvariantCulture, $"uid {named.UserId}") : null);
        }

        return new NetworkStream(socket, ownsSocket: true);
    }

    [SupportedOSPlatform("windows")]
    private async ValueTask<Stream> ConnectPipeAsync(CancellationToken cancellationToken)
    {
        if (!PipeExists(Address))
        {
            throw SnapshotHelperUnavailableException.NoHelper();
        }

        // Read and write, and the right to read who owns the pipe. The
        // helper's own identification of the agent needs no more than
        // identification: it never acts as the agent.
        var pipe = new NamedPipeClientStream(
            ".", Address, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            await pipe.ConnectAsync(PipeConnectMilliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException refused)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw SnapshotHelperUnavailableException.NotAdmitted(refused);
        }
        catch (Exception absent) when (absent is IOException or TimeoutException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw SnapshotHelperUnavailableException.NoHelper(absent);
        }

        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        using var self = WindowsIdentity.GetCurrent();
        if (owner is null
            || !MayBeTheHelper(
                owner.Value,
                owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid),
                self.User!.Value))
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw SnapshotHelperUnavailableException.NotTheHelper(owner?.Value);
        }

        return pipe;
    }

    /// <summary>Whether a pipe of this name exists, listed rather than opened, since opening one is connecting to it.</summary>
    [SupportedOSPlatform("windows")]
    private static bool PipeExists(string name)
    {
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", name).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
