using Bodu;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using FallbackPlan.Domain.Diagnostics;

namespace FallbackPlan.Api.Transport;

/// <summary>
/// Hosts a service on the local binding: a Unix domain socket on POSIX, a named
/// pipe on Windows (ADR-0028 §5).
/// </summary>
/// <remarks>
/// The listener knows nothing about backups. It accepts connections, frames
/// bytes, and hands commands to an <see cref="IFallbackPlanService"/> — which is
/// what lets the same service implementation serve a future remote binding
/// without being rewritten for it.
/// </remarks>
public sealed class LocalServiceListener : IAsyncDisposable
{
    private readonly Func<IFallbackPlanService> _services;
    private readonly string _address;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<Task> _connections = [];
    private readonly Lock _gate = new();
    private Socket? _socket;
    private Task? _acceptLoop;

    private LocalServiceListener(Func<IFallbackPlanService> services, string address, ILogger log)
    {
        _services = services;
        _address = address;
        _log = log;
    }

    /// <summary>The address this listener is reachable at.</summary>
    public string Address => _address;

    /// <summary>
    /// Runs on the accept loop each time it has handed a connection on, before
    /// it listens again, as a loop held up there by a busy machine would be. Set
    /// it in the flow that starts the listener it is for; null, the production
    /// value, holds nothing.
    /// </summary>
    internal static Action? AfterHandingOn
    {
        get => AfterHandingOnInFlow.Value;
        set => AfterHandingOnInFlow.Value = value;
    }

    private static readonly AsyncLocal<Action?> AfterHandingOnInFlow = new();

    /// <summary>Windows' ERROR_NO_DATA: a pipe instance whose client has closed its end.</summary>
    private const int ErrorNoData = 232;

    /// <summary>
    /// Starts listening for the given state directory.
    /// </summary>
    /// <param name="service">The service to dispatch to.</param>
    /// <param name="stateDirectory">The state directory whose service this is.</param>
    /// <param name="log">Optional sink for connection-level notes.</param>
    /// <returns>The running listener; dispose to stop.</returns>
    public static LocalServiceListener Start(
        IFallbackPlanService service, string stateDirectory, ILogger? log = null)
    {
        ThrowHelper.ThrowIfNull(service);
        return Start(() => service, stateDirectory, log);
    }

    /// <summary>
    /// Starts listening, building a service per accepted connection.
    /// </summary>
    /// <param name="services">
    /// Called once per connection. This is what lets a per-connection decorator
    /// hold that connection's signed-in session (ADR-0045 §5) without any verb
    /// or any other listener learning about it; the overload above is the
    /// unchanged shape for a service that has no per-connection state.
    /// </param>
    /// <param name="stateDirectory">The state directory whose service this is.</param>
    /// <param name="log">Optional sink for connection-level notes.</param>
    /// <returns>The running listener; dispose to stop.</returns>
    public static LocalServiceListener Start(
        Func<IFallbackPlanService> services, string stateDirectory, ILogger? log = null)
    {
        ThrowHelper.ThrowIfNull(services);
        ThrowHelper.ThrowIfNullOrWhiteSpace(stateDirectory);

        LocalEndpoint.PrepareDirectory(stateDirectory);
        var address = LocalEndpoint.AddressFor(stateDirectory);
        var listener = new LocalServiceListener(services, address, log ?? NullLogger.Instance);

        if (OperatingSystem.IsWindows())
        {
            listener._acceptLoop = listener.AcceptPipesAsync();
        }
        else
        {
            listener.BindSocket(address);
            listener._acceptLoop = listener.AcceptSocketsAsync();
        }

        Log.Listening(listener._log, new LogPath(address));

        return listener;
    }

    /// <summary>Stops listening and waits for in-flight connections to finish.</summary>
    /// <returns>A task that completes when the listener is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _socket?.Dispose();

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping is not a failure.
            }
        }

        Task[] outstanding;
        lock (_gate)
        {
            outstanding = [.. _connections];
        }

        try
        {
            await Task.WhenAll(outstanding).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // A client that vanished while we were closing is not an error.
        }

        if (!OperatingSystem.IsWindows())
        {
            TryDelete(_address);
        }

        _stopping.Dispose();
    }

    [UnsupportedOSPlatform("windows")]
    private void BindSocket(string address)
    {
        // A leftover socket file from a killed service would refuse the bind.
        // Deleting it is safe here and only here: the writer lock has already
        // established that no other service holds this state directory, so the
        // file cannot belong to a live peer.
        TryDelete(address);

        _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _socket.Bind(new UnixDomainSocketEndPoint(address));
        _socket.Listen(16);

        File.SetUnixFileMode(address, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private async Task AcceptSocketsAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket accepted;
            try
            {
                accepted = await _socket!.AcceptAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            var peer = PeerCredentials.Read(accepted);
            Track(ServeAsync(new NetworkStream(accepted, ownsSocket: true), peer));
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task AcceptPipesAsync()
    {
        var pipe = CreatePipe();
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            catch (IOException gone) when ((gone.HResult & 0xFFFF) == ErrorNoData)
            {
                // A client took this instance while the loop was elsewhere and
                // has already left it; the wait reports that as the pipe being
                // closed. It is that client's end, not the listener's, and its
                // replacement exists before it goes, as at a hand-on.
                var left = pipe;
                try
                {
                    pipe = CreatePipe();
                }
                finally
                {
                    await left.DisposeAsync().ConfigureAwait(false);
                }

                continue;
            }

            // The next instance exists before this one is handed on. A pipe
            // exists only while one of its instances does, and a client that
            // finds none is told no service is listening (NFR-OPS-009), so an
            // accept loop held up here must not leave the name without one.
            var accepted = pipe;
            try
            {
                pipe = CreatePipe();
            }
            catch
            {
                await accepted.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            Track(ServeAsync(accepted, PeerCredentials.Read(accepted)));
            AfterHandingOn?.Invoke();
        }

        await pipe.DisposeAsync().ConfigureAwait(false);
    }

    // The service's account and the administrators, and nobody over the
    // network (ADR-0222). The same-user flag this replaces left a service that
    // runs as its own account unreachable to any person.
    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreatePipe() =>
        NamedPipeServerStreamAcl.Create(
            _address,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            PipeSecurity());

    [SupportedOSPlatform("windows")]
    private static PipeSecurity PipeSecurity()
    {
        using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
        return LocalEndpoint.PipeSecurityFor(self.User!);
    }

    private void Track(Task connection)
    {
        lock (_gate)
        {
            _connections.RemoveAll(task => task.IsCompleted);
            _connections.Add(connection);
        }
    }

    private async Task ServeAsync(Stream stream, PeerIdentity peer)
    {
        await using var owned = stream.ConfigureAwait(false);

        // The local binding's authentication is the operating system's: the
        // socket's mode and the pipe's owner-only flag already decided who may
        // connect, and PeerCredentials is identification for the log, not a
        // gate. Everything past this point is the same command contract the
        // remote binding runs once its peer session has opened.
        await ServiceConnectionPump.RunAsync(stream, _services(), peer.ToString(), _log, _stopping.Token)
            .ConfigureAwait(false);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
