using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.SnapshotHelper;

/// <summary>How a helper is started.</summary>
/// <param name="Address">
/// Where it listens: on Linux and macOS a folder of its own, which holds its
/// socket; on Windows a pipe's name.
/// </param>
/// <param name="Admitted">
/// The one account it admits besides root or the administrators: a user id on
/// Linux and macOS, a security identifier on Windows.
/// </param>
internal sealed record SnapshotHelperOptions(string Address, string Admitted)
{
    /// <summary>The mechanisms it takes volume snapshots with; none unless given, and the host gives Btrfs's on Linux and VSS's on Windows.</summary>
    public IReadOnlyList<IVolumeSnapshotMechanism> Mechanisms { get; init; } = [];

    /// <summary>The probe it describes a caller's path with.</summary>
    public Func<string, VolumeDescription> Describe { get; init; } = new LocalFileSystemSource().DescribeVolume;

    /// <summary>The clock a volume snapshot's name, and its age, are read from, and a caller's time to ask and to be answered kept by.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>How long a caller has, once connected, to send its request.</summary>
    public TimeSpan RequestWithin { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How often it looks for volume snapshots that have outlived the longest it holds one.</summary>
    public TimeSpan SweepEvery { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Where it logs (ADR-0072 Amendment 5); nowhere unless given, and the host gives its own sink.</summary>
    public ILoggerFactory Logging { get; init; } = NullLoggerFactory.Instance;
}

/// <summary>
/// The snapshot helper's boundary (ADR-0072 Amendment 3): a Unix socket or a
/// named pipe, each caller named by the operating system and admitted or
/// refused by that name before anything it sends is decoded.
/// </summary>
/// <remarks>
/// <para>
/// One request a connection, read within <see cref="SnapshotHelperOptions.RequestWithin"/>
/// and answered, and the connection closed. On Linux and macOS a caller not
/// admitted has nothing it sends read; on Windows, where a pipe names its
/// client only once something has been read from it, nothing it sends is
/// decoded. A request outside the protocol is refused and the connection
/// closed; nothing a caller sends ends the helper. At most
/// <see cref="MostConnections"/> are served at once.
/// </para>
/// <para>
/// Stopping it releases every volume snapshot it holds and removes its
/// socket, once the connections being served have been answered.
/// </para>
/// <para>
/// On Linux and macOS the socket is in a folder the helper refuses unless only
/// its owner may write it, and the socket itself is its owner's alone: the
/// admitted account's where the helper runs as root, its own otherwise. On
/// Windows the pipe admits the helper's account, the admitted account and the
/// administrators, and refuses the network, in ADR-0222's manner; it is made
/// first or not at all, so another account cannot have made it first.
/// </para>
/// </remarks>
internal sealed class SnapshotHelperServer : IAsyncDisposable
{
    /// <summary>The most connections served at once; a caller beyond them waits to be accepted.</summary>
    private const int MostConnections = 4;

    /// <summary>Windows' ERROR_NO_DATA: a pipe instance whose caller has closed its end.</summary>
    private const int ErrorNoData = 232;

    private readonly SnapshotHelperOptions _options;
    private readonly SnapshotKeeper _keeper;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _slots = new(MostConnections, MostConnections);
    private readonly Lock _gate = new();
    private readonly List<Task> _connections = [];
    private readonly ILogger _log;
    private Socket? _socket;
    private NamedPipeServerStream? _firstPipe;
    private Task _accepting = Task.CompletedTask;
    private Task _sweeping = Task.CompletedTask;
    private bool _listening;
    private int _stopped;

    private SnapshotHelperServer(SnapshotHelperOptions options)
    {
        _options = options;
        _log = options.Logging.CreateLogger<SnapshotHelperServer>();
        _keeper = new SnapshotKeeper(options.Mechanisms, options.Describe, options.Time, options.Logging.CreateLogger<SnapshotKeeper>());
    }

    /// <summary>The address it listens at.</summary>
    public string Address => _options.Address;

    /// <summary>
    /// How many more connections it would take off its queue now. A caller
    /// beyond them waits in the queue, or, where the queue is full, is refused.
    /// </summary>
    internal int FreeConnections => _slots.CurrentCount;

    /// <summary>
    /// Runs on the pipe's accept loop each time it has handed a connection on,
    /// before it listens again, as a loop held up there by a busy machine would
    /// be. Set it in the flow that starts the helper it is for; null, the
    /// production value, holds nothing.
    /// </summary>
    internal static Action? AfterHandingOn
    {
        get => AfterHandingOnInFlow.Value;
        set => AfterHandingOnInFlow.Value = value;
    }

    private static readonly AsyncLocal<Action?> AfterHandingOnInFlow = new();

    /// <summary>
    /// Starts listening, then reaps every volume snapshot of its prefix: once
    /// it holds its address no other helper is running to own one.
    /// </summary>
    /// <param name="options">How.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The running helper; dispose it to stop.</returns>
    /// <exception cref="IOException">Its address is unsafe, or another helper listens there.</exception>
    public static async Task<SnapshotHelperServer> StartAsync(SnapshotHelperOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var server = new SnapshotHelperServer(options);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                server._firstPipe = server.CreatePipe(first: true);
            }
            else
            {
                server.Bind();
            }

            await server._keeper.ReapAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        server._accepting = OperatingSystem.IsWindows() ? server.AcceptPipesAsync() : server.AcceptSocketsAsync();
        server._sweeping = server.SweepAsync();
        server._listening = true;
        Log.Started(server._log, options.Address, options.Admitted);
        return server;
    }

    /// <summary>
    /// Stops listening, waits for the connections being served, then releases
    /// every volume snapshot it holds and removes its socket. A second stop
    /// does nothing.
    /// </summary>
    /// <returns>A task completing once it has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        _socket?.Dispose();
        if (_firstPipe is { } pipe)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }

        await Quietly(_accepting).ConfigureAwait(false);
        await Quietly(_sweeping).ConfigureAwait(false);

        Task[] serving;
        lock (_gate)
        {
            serving = [.. _connections];
        }

        foreach (var connection in serving)
        {
            await Quietly(connection).ConfigureAwait(false);
        }

        var released = await _keeper.ReleaseEveryAsync().ConfigureAwait(false);

        if (_socket is not null)
        {
            File.Delete(SnapshotHelperAddress.SocketIn(Address));
        }

        _stopping.Dispose();
        _slots.Dispose();
        _keeper.Dispose();

        if (_listening)
        {
            Log.Stopped(_log, released);
        }

        static async Task Quietly(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception stopped) when (stopped is OperationCanceledException or ObjectDisposedException or IOException)
            {
                // Stopping is not a failure.
            }
        }
    }

    [UnsupportedOSPlatform("windows")]
    private void Bind()
    {
        var directory = new DirectoryInfo(Address);
        if (!directory.Exists && directory.LinkTarget is null)
        {
            directory.Create();
            File.SetUnixFileMode(
                directory.FullName,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            directory.Refresh();
        }

        // A folder somebody else could write is somebody else's to change, so
        // it is refused rather than repaired.
        if (directory.LinkTarget is not null)
        {
            throw new IOException(Strings.FormatSnapshotHelperServer_Unsafe(Address, Strings.SnapshotHelperServer_IsLink));
        }

        if ((directory.UnixFileMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new IOException(Strings.FormatSnapshotHelperServer_Unsafe(Address, Strings.SnapshotHelperServer_OthersWrite));
        }

        var path = SnapshotHelperAddress.SocketIn(Address);
        var endpoint = new UnixDomainSocketEndPoint(path);
        if (File.Exists(path))
        {
            using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                probe.Connect(endpoint);
            }
            catch (SocketException)
            {
                // Nothing answers: a helper that stopped without removing it.
                File.Delete(path);
            }

            if (probe.Connected)
            {
                throw new IOException(Strings.FormatSnapshotHelperServer_AlreadyListening(Address));
            }
        }

        _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _socket.Bind(endpoint);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        // Running as root, the socket is given to the account it admits, so
        // that account may connect and no other but root may.
        var admitted = uint.Parse(_options.Admitted, NumberStyles.None, CultureInfo.InvariantCulture);
        if (FileOwnership.EffectiveUserId == 0 && admitted != 0 && !FileOwnership.TrySetOwner(path, admitted))
        {
            throw new IOException(Strings.FormatSnapshotHelperServer_NotGiven(path, _options.Admitted));
        }

        _socket.Listen(MostConnections);
    }

    private async Task AcceptSocketsAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            await _slots.WaitAsync(_stopping.Token).ConfigureAwait(false);
            Socket accepted;
            try
            {
                accepted = await _socket!.AcceptAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                _slots.Release();
                continue;
            }
            catch
            {
                _slots.Release();
                throw;
            }

            var peer = SocketPeer.Read(accepted.SafeHandle) is { } named
                ? new PeerAccount(named.UserId.ToString(CultureInfo.InvariantCulture), named.UserId == 0)
                : null;
            Track(ServeAsync(new NetworkStream(accepted, ownsSocket: true), () => peer));
        }
    }

    [SupportedOSPlatform("windows")]
    private async Task AcceptPipesAsync()
    {
        NamedPipeServerStream? pipe = Interlocked.Exchange(ref _firstPipe, null)!;
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                await _slots.WaitAsync(_stopping.Token).ConfigureAwait(false);
                try
                {
                    await pipe.WaitForConnectionAsync(_stopping.Token).ConfigureAwait(false);
                }
                catch (IOException gone) when ((gone.HResult & 0xFFFF) == ErrorNoData)
                {
                    // A caller took this instance while the loop was elsewhere
                    // and has already left it. Its replacement exists before
                    // it goes, as at a hand-on.
                    _slots.Release();
                    var left = pipe;
                    pipe = null;
                    try
                    {
                        pipe = CreatePipe(first: false);
                    }
                    finally
                    {
                        await left.DisposeAsync().ConfigureAwait(false);
                    }

                    continue;
                }
                catch
                {
                    _slots.Release();
                    throw;
                }

                // The next instance exists before this one is served. A pipe
                // exists only while one of its instances does, and the client
                // reads a pipe it cannot find as no helper installed, so a
                // caller asking again as soon as it is answered, or beyond
                // the connections served at once, must find one.
                var accepted = pipe;
                pipe = null;
                try
                {
                    pipe = CreatePipe(first: false);
                }
                catch
                {
                    await accepted.DisposeAsync().ConfigureAwait(false);
                    _slots.Release();
                    throw;
                }

                Track(ServeAsync(accepted, () => PeerOf(accepted)));
                AfterHandingOn?.Invoke();
            }
        }
        finally
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreatePipe(bool first)
    {
        using var self = WindowsIdentity.GetCurrent();
        try
        {
            return NamedPipeServerStreamAcl.Create(
                Address,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
                inBufferSize: 0,
                outBufferSize: 0,
                HelperPipeSecurity.For(self.User!, new SecurityIdentifier(_options.Admitted)));
        }
        catch (UnauthorizedAccessException taken) when (first)
        {
            // Windows refuses the first instance of a pipe that exists already.
            throw new IOException(Strings.FormatSnapshotHelperServer_AlreadyListening(Address), taken);
        }
    }

    /// <summary>The caller on a connected pipe, read from its own token, or null where it cannot be.</summary>
    [SupportedOSPlatform("windows")]
    private static PeerAccount? PeerOf(NamedPipeServerStream pipe)
    {
        PeerAccount? peer = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var caller = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                if (caller.User is { } user)
                {
                    peer = new PeerAccount(
                        user.Value,
                        user.IsWellKnown(WellKnownSidType.LocalSystemSid)
                            || new WindowsPrincipal(caller).IsInRole(WindowsBuiltInRole.Administrator));
                }
            });
        }
        catch (Exception unnamed) when (unnamed is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException)
        {
            return null;
        }

        return peer;
    }

    private void Track(Task connection)
    {
        lock (_gate)
        {
            _connections.RemoveAll(task => task.IsCompleted);
            _connections.Add(connection);
        }
    }

    private async Task ServeAsync(Stream stream, Func<PeerAccount?> identify)
    {
        try
        {
            await using (stream.ConfigureAwait(false))
            {
                using var deadline = new CancellationTokenSource(_options.RequestWithin, _options.Time);
                using var within = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, deadline.Token);
                HelperMessage? request;
                try
                {
                    // A pipe names its client only once something has been
                    // read from it, so on Windows the frame's bytes are read
                    // first, and none of them is decoded before the caller
                    // is admitted. A socket names its caller as it connects.
                    var frame = OperatingSystem.IsWindows()
                        ? await SnapshotHelperProtocol.ReadFrameAsync(stream, within.Token).ConfigureAwait(false)
                        : null;
                    if (OperatingSystem.IsWindows() && frame is null)
                    {
                        return;
                    }

                    var peer = identify();
                    if (!Admission.Admits(_options.Admitted, peer))
                    {
                        var who = peer is null ? Strings.SnapshotHelperServer_Unnamed
                            : OperatingSystem.IsWindows() ? peer.Account
                            : string.Create(CultureInfo.InvariantCulture, $"uid {peer.Account}");
                        Log.NotAdmitted(_log, who);
                        await AnswerAsync(stream, new HelperMessage.Refused(Strings.FormatSnapshotHelperServer_NotAdmitted(who)))
                            .ConfigureAwait(false);
                        return;
                    }

                    frame ??= await SnapshotHelperProtocol.ReadFrameAsync(stream, within.Token).ConfigureAwait(false);
                    request = frame is null ? null : SnapshotHelperProtocol.DecodeRequest(frame);
                }
                catch (HelperProtocolException outside)
                {
                    Log.RequestRefused(_log, outside.Message);
                    await AnswerAsync(stream, new HelperMessage.Refused(outside.Message)).ConfigureAwait(false);
                    return;
                }

                var answer = request switch
                {
                    HelperMessage.Take take => await _keeper.TakeAsync(take.Path, _stopping.Token).ConfigureAwait(false),
                    HelperMessage.Release release => await _keeper.ReleaseAsync(release.Name, _stopping.Token).ConfigureAwait(false),
                    HelperMessage.Describe describe => _keeper.Describe(describe.Kind),
                    _ => null,
                };

                // A volume snapshot whose name never reached its caller is one
                // nobody would release.
                if (answer is not null && !await AnswerAsync(stream, answer).ConfigureAwait(false) && answer is HelperMessage.Taken taken)
                {
                    await _keeper.ReleaseAsync(taken.Name, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ended) when (ended is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // A caller that went quiet, hung up, or outlived the helper's stop.
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<bool> AnswerAsync(Stream stream, HelperMessage answer)
    {
        using var deadline = new CancellationTokenSource(_options.RequestWithin, _options.Time);
        using var within = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, deadline.Token);
        try
        {
            await SnapshotHelperProtocol.WriteAsync(stream, answer, within.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception unheard) when (unheard is IOException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task SweepAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            await Task.Delay(_options.SweepEvery, _options.Time, _stopping.Token).ConfigureAwait(false);
            await _keeper.ReapExpiredAsync(_stopping.Token).ConfigureAwait(false);
        }
    }
}

/// <summary>Who the helper's pipe admits on Windows, in ADR-0222's manner.</summary>
[SupportedOSPlatform("windows")]
internal static class HelperPipeSecurity
{
    /// <summary>
    /// The helper's own account, which holds the pipe; the account it admits
    /// and the administrators, who may connect; and a denial to any logon over
    /// the network. No one else is named.
    /// </summary>
    /// <param name="helper">The account the helper runs as.</param>
    /// <param name="admitted">The account it was started naming.</param>
    /// <returns>The access list.</returns>
    public static PipeSecurity For(SecurityIdentifier helper, SecurityIdentifier admitted)
    {
        ArgumentNullException.ThrowIfNull(helper);
        ArgumentNullException.ThrowIfNull(admitted);

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(helper, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(admitted, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }
}
