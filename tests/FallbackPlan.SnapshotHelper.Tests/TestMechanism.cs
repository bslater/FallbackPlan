using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using FallbackPlan.Filesystem;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The mechanism these tests put behind the helper: it "takes" a volume
/// snapshot by making an empty folder of the snapshot's name, and releases it
/// by deleting the folder. It takes for any offer but none, so the helper's
/// own refusals are what decide where it is not asked; described, it is a
/// mechanism of the kind <see cref="TestVolumes"/> makes, Btrfs.
/// </summary>
internal sealed class TestMechanism(string scratch) : IVolumeSnapshotMechanism
{
    private readonly Lock _gate = new();
    private readonly List<string> _taken = [];
    private readonly List<string> _released = [];
    private readonly List<string> _existing = [];

    /// <summary>Holds every take until it is completed, where set.</summary>
    public TaskCompletionSource? Holding { get; set; }

    /// <summary>Whether a take fails, as a mechanism refused by its platform does.</summary>
    public bool FailTakes { get; set; }

    /// <summary>Whether a release fails.</summary>
    public bool FailReleases { get; set; }

    /// <summary>The one name whose release fails, where set.</summary>
    public string? FailReleasesOf { get; set; }

    /// <summary>Called with each name once it is taken, before the helper answers.</summary>
    public Action<string>? AfterTake { get; set; }

    /// <summary>Every name taken, in order.</summary>
    public IReadOnlyList<string> Taken
    {
        get
        {
            lock (_gate)
            {
                return [.. _taken];
            }
        }
    }

    /// <summary>Every name released, in order.</summary>
    public IReadOnlyList<string> Released
    {
        get
        {
            lock (_gate)
            {
                return [.. _released];
            }
        }
    }

    /// <summary>Names the mechanism finds as it starts, as volume snapshots a helper before it left.</summary>
    /// <param name="names">The names.</param>
    public void Leave(params string[] names)
    {
        lock (_gate)
        {
            _existing.AddRange(names);
        }
    }

    public string Kind => "btrfs";

    public bool Takes(VolumeSnapshotOffer offer) => offer is not VolumeSnapshotOffer.None;

    public async ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        if (Holding is { } holding)
        {
            await holding.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (FailTakes)
        {
            throw new IOException("the volume has no room for a volume snapshot");
        }

        var root = Path.Combine(scratch, name);
        Directory.CreateDirectory(root);
        lock (_gate)
        {
            _taken.Add(name);
        }

        AfterTake?.Invoke(name);
        var @base = volume.Offer is VolumeSnapshotOffer.Btrfs btrfs ? btrfs.SubvolumeRoot : volume.MountPoint!;
        return new TakenVolumeSnapshot(root, @base);
    }

    public ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        if (FailReleases || name == FailReleasesOf)
        {
            throw new IOException("the volume snapshot is busy");
        }

        lock (_gate)
        {
            _released.Add(name);
            _existing.Remove(name);
        }

        var root = Path.Combine(scratch, name);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IReadOnlyList<string> names = [.. _existing, .. _taken.Except(_released)];
            return ValueTask.FromResult(names);
        }
    }
}

/// <summary>
/// Volumes for a test, each mounted at a folder of its own under the test's
/// directory: a path is on the volume whose mount point holds it by whole
/// components, the longest such.
/// </summary>
internal sealed class TestVolumes
{
    private readonly List<VolumeDescription> _volumes = [];

    /// <summary>A Btrfs volume whose subvolume is mounted at <paramref name="mountPoint"/>.</summary>
    /// <param name="mountPoint">The mount point.</param>
    /// <returns>The mount point.</returns>
    public string Btrfs(string mountPoint)
    {
        Directory.CreateDirectory(mountPoint);
        _volumes.Add(new VolumeDescription(mountPoint, "btrfs", "/dev/test", new VolumeSnapshotOffer.Btrfs(mountPoint)));
        return mountPoint;
    }

    /// <summary>A volume that offers no volume snapshot, and says why.</summary>
    /// <param name="mountPoint">The mount point.</param>
    /// <param name="why">The reason.</param>
    /// <returns>The mount point.</returns>
    public string None(string mountPoint, string why)
    {
        Directory.CreateDirectory(mountPoint);
        _volumes.Add(new VolumeDescription(mountPoint, "ext4", "/dev/test", new VolumeSnapshotOffer.None(why)));
        return mountPoint;
    }

    /// <summary>How many times a path was described.</summary>
    public int Described { get; private set; }

    public VolumeDescription Describe(string path)
    {
        Described++;
        return _volumes
            .Where(volume => path == volume.MountPoint
                || path.StartsWith(volume.MountPoint + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .OrderByDescending(volume => volume.MountPoint!.Length)
            .FirstOrDefault() ?? VolumeDescription.NotIdentified;
    }
}

/// <summary>
/// A helper running in this process, unprivileged, at an address of its own,
/// with <see cref="TestMechanism"/> behind it and <see cref="TestVolumes"/>
/// as what its probe finds.
/// </summary>
internal sealed class RunningHelper : IAsyncDisposable
{
    private RunningHelper(string directory, SnapshotHelperServer server, TestMechanism mechanism, TestVolumes volumes)
    {
        Directory = directory;
        Server = server;
        Mechanism = mechanism;
        Volumes = volumes;
    }

    /// <summary>The test's own directory: volumes and volume snapshots live under it.</summary>
    public string Directory { get; }

    public SnapshotHelperServer Server { get; }

    public TestMechanism Mechanism { get; }

    public TestVolumes Volumes { get; }

    public string Address => Server.Address;

    /// <summary>A client of this helper.</summary>
    /// <param name="answerWithin">How long the client waits for an answer.</param>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client(TimeSpan? answerWithin = null) =>
        new(Address) { AnswerWithin = answerWithin ?? TimeSpan.FromSeconds(30) };

    /// <summary>Starts a helper admitting this process's own account unless told otherwise.</summary>
    /// <param name="admit">The account it admits, as the helper is started naming it.</param>
    /// <param name="configure">Changes to its options before it starts.</param>
    /// <param name="before">Prepares the mechanism before the helper starts.</param>
    /// <returns>The running helper.</returns>
    public static async Task<RunningHelper> StartAsync(
        string? admit = null,
        Func<SnapshotHelperOptions, SnapshotHelperOptions>? configure = null,
        Action<TestMechanism>? before = null)
    {
        var directory = ShortDirectory();
        var mechanism = new TestMechanism(Path.Combine(directory, "snapshots"));
        System.IO.Directory.CreateDirectory(Path.Combine(directory, "snapshots"));
        before?.Invoke(mechanism);
        var volumes = new TestVolumes();
        var options = new SnapshotHelperOptions(AddressFor(directory), admit ?? Self.Account)
        {
            Mechanisms = [mechanism],
            Describe = volumes.Describe,
        };

        var server = await SnapshotHelperServer.StartAsync(configure?.Invoke(options) ?? options, CancellationToken.None);
        return new RunningHelper(directory, server, mechanism, volumes);
    }

    /// <summary>
    /// A directory short enough to hold a socket: a socket's path is at most
    /// 104 bytes on macOS, whose own temporary directory is already most of
    /// that. On macOS it is beneath <c>/private/tmp</c>, which <c>/tmp</c> is a
    /// link to, so that its path names no link: the agent resolves a root's
    /// links before reading it through a volume snapshot.
    /// </summary>
    /// <returns>A new directory's path; it does not exist yet.</returns>
    public static string ShortDirectory()
    {
        var name = $"fbp-sh-{Guid.NewGuid().ToString("N")[..12]}";
        return OperatingSystem.IsWindows() ? Path.Combine(Path.GetTempPath(), name)
            : OperatingSystem.IsMacOS() ? Path.Combine("/private/tmp", name)
            : Path.Combine("/tmp", name);
    }

    /// <summary>The address a helper for a test's directory listens at: a folder beside it, or a pipe of its name.</summary>
    /// <param name="directory">The test's directory.</param>
    /// <returns>The address.</returns>
    public static string AddressFor(string directory) =>
        OperatingSystem.IsWindows() ? $"fallbackplan-snapshot-helper-{Path.GetFileName(directory)}" : directory + "-helper";

    /// <summary>Opens a raw connection to a helper's address, for bytes no client would send.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The connection.</returns>
    public static async Task<Stream> ConnectRawAsync(string address)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(
                ".", address, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(5_000);
            return pipe;
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(SnapshotHelperAddress.SocketIn(address)));
        return new NetworkStream(socket, ownsSocket: true);
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        foreach (var directory in OperatingSystem.IsWindows() ? [Directory] : new[] { Directory, Address })
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A test's leftovers in the temporary directory are not a failure of it.
            }
        }
    }
}

/// <summary>This process's account, as the helper names the account it admits.</summary>
internal static class Self
{
    public static string Account => OperatingSystem.IsWindows()
        ? System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value
        : FallbackPlan.Domain.FileOwnership.EffectiveUserId.ToString(CultureInfo.InvariantCulture);

    /// <summary>This process's account by name: a user's name, or an account's on Windows.</summary>
    public static string Name => OperatingSystem.IsWindows()
        ? System.Security.Principal.WindowsIdentity.GetCurrent().Name
        : Environment.UserName;

    /// <summary>An account that is not this process's, nor root's, nor an administrator's.</summary>
    public static string Another => OperatingSystem.IsWindows()
        ? "S-1-5-21-1000000000-2000000000-3000000000-1002"
        : (FallbackPlan.Domain.FileOwnership.EffectiveUserId + 4242).ToString(CultureInfo.InvariantCulture);
}
