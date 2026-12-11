using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Restricts a test to a root run on Linux that names a folder on a ZFS
/// dataset in <see cref="ZfsVolume.Variable"/>, as CI's root step does
/// (ADR-0072 Amendment 15). Elsewhere it is skipped and says which of those
/// it lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class ZfsConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to a root run with a ZFS folder named.</summary>
    public ZfsConditionAttribute()
        : base(ConditionMode.Include)
    {
        _skipReason = TestPlatform.SkipReason(TestPlatforms.Linux, "the helper's ZFS mechanism is Linux's")
            ?? (!Environment.IsPrivilegedProcess
                ? "Requires root: only root takes a ZFS snapshot and mounts it."
                : ZfsVolume.Folder is not { } folder
                    ? $"Requires a folder on a ZFS dataset named in {ZfsVolume.Variable}, as CI's root step names one."
                    : new LocalFileSystemSource().DescribeVolume(folder).FileSystem != "zfs"
                        ? $"{ZfsVolume.Variable} names {folder}, which is not on ZFS."
                        : null);
    }

    /// <inheritdoc />
    public override bool ShouldRun => _skipReason is null;

    /// <inheritdoc />
    public override string? IgnoreMessage => _skipReason;

    /// <summary>
    /// A group of its own, so that beside a platform condition it narrows the
    /// test to both rather than running it where either holds.
    /// </summary>
    public override string GroupName => "Zfs";
}

/// <summary>
/// The ZFS pool CI's root step makes on a file, and what a test makes in it:
/// a dataset of its own beneath the one mounted at the folder named, and
/// snapshots of it taken without the helper.
/// </summary>
internal static class ZfsVolume
{
    /// <summary>The variable naming a folder on a ZFS dataset.</summary>
    public const string Variable = "FALLBACKPLAN_ZFS_FOLDER";

    /// <summary>The folder named, or null where none is.</summary>
    public static string? Folder =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>A new dataset of the test's own beneath the one at the folder named, mounted beneath it.</summary>
    /// <returns>Its mount point.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string NewDataset()
    {
        var name = $"t-{Guid.NewGuid().ToString("N")[..12]}";
        Run(Zfs, "create", $"{DatasetOf(Folder!)}/{name}");
        return Path.Combine(Folder!, name);
    }

    /// <summary>Destroys a test's dataset, every snapshot of it with it, wherever it is mounted from.</summary>
    /// <param name="mountPoint">Its mount point.</param>
    [UnsupportedOSPlatform("windows")]
    public static void Destroy(string mountPoint)
    {
        if (Directory.Exists(mountPoint))
        {
            Run(Zfs, "destroy", "-r", "-f", DatasetOf(mountPoint));
        }
    }

    /// <summary>The dataset mounted at a path, as the helper's own probe finds it.</summary>
    /// <param name="mountPoint">The path.</param>
    /// <returns>The dataset.</returns>
    public static string DatasetOf(string mountPoint) => Describe(mountPoint).Source!;

    /// <summary>The volume a path is on, as the helper's own probe finds it.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The volume.</returns>
    public static VolumeDescription Describe(string path) => new LocalFileSystemSource().DescribeVolume(path);

    /// <summary>The device a path is on, as a walk reports it live.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The device.</returns>
    public static ulong Device(string path) => new LocalFileSystemSource().DeviceOf(path)!.Value;

    /// <summary>The names of a dataset's snapshots, each after its <c>@</c>, as ZFS lists them.</summary>
    /// <param name="mountPoint">The dataset's mount point.</param>
    /// <returns>The names, in order.</returns>
    [UnsupportedOSPlatform("windows")]
    public static IReadOnlyList<string> Snapshots(string mountPoint) =>
        [.. Run(Zfs, "list", "-H", "-t", "snapshot", "-o", "name", "-d", "1", DatasetOf(mountPoint))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line[(line.IndexOf('@', StringComparison.Ordinal) + 1)..])
            .Order(StringComparer.Ordinal)];

    /// <summary>The helper's mark on a snapshot, or <c>-</c> where it carries none.</summary>
    /// <param name="snapshot">The snapshot's full name.</param>
    /// <returns>The mark's value.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string MarkOf(string snapshot) => Run(Zfs, "get", "-H", "-o", "value", ZfsMechanism.Mark, snapshot).Trim();

    /// <summary>Whether something is mounted at <paramref name="path"/>, by this process's own table.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The mount's options, or null where nothing is mounted there.</returns>
    public static string? MountedAt(string path) => BtrfsVolume.MountedAt(path);

    /// <summary>Runs a command, failing the test with what it said where it fails.</summary>
    /// <param name="file">The command.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>What it wrote to its output.</returns>
    public static string Run(string file, params string[] arguments) =>
        BtrfsVolume.Run(file.Contains('/', StringComparison.Ordinal) || OperatingSystem.IsWindows() ? file : SystemPrograms.Standard.Find(file), arguments);

    [UnsupportedOSPlatform("windows")]
    private static string Zfs => ZfsMechanism.Zfs;
}

/// <summary>
/// The helper with its ZFS mechanism, running in this process as root, at an
/// address of its own, its probe the real one.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class ZfsHelper : IAsyncDisposable
{
    private bool _stopped;

    private ZfsHelper(string address, SnapshotHelperServer server)
    {
        Address = address;
        Server = server;
    }

    /// <summary>The helper's folder.</summary>
    public string Address { get; }

    public SnapshotHelperServer Server { get; }

    /// <summary>Where the helper shows the snapshot of that name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The path.</returns>
    public string Shown(string name) => Path.Combine(Address, "zfs", name);

    /// <summary>A client of this helper, as the agent asks it.</summary>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client() => new(Address) { AnswerWithin = TimeSpan.FromSeconds(30) };

    /// <summary>The agent's provider, asking this helper.</summary>
    /// <returns>The provider.</returns>
    public SnapshotHelperCapture Provider() => new(new LocalFileSystemSource().DescribeVolume, Client());

    /// <summary>Starts a helper, at a new address or at one another helper used before it.</summary>
    /// <param name="address">The address; a new one where null.</param>
    /// <returns>The helper.</returns>
    public static async Task<ZfsHelper> StartAsync(string? address = null)
    {
        address ??= RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var server = await SnapshotHelperServer.StartAsync(
            new SnapshotHelperOptions(address, Self.Account) { Mechanisms = [new ZfsMechanism(address, new ProcessCommands())] },
            CancellationToken.None);
        return new ZfsHelper(address, server);
    }

    /// <summary>Takes a snapshot of the dataset holding a path, failing the test where it is refused.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The answer.</returns>
    public async Task<HelperMessage.Taken> TakeAsync(string path)
    {
        var answer = await Client().AskAsync(new HelperMessage.Take(path), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
        return taken;
    }

    /// <summary>Stops the helper, which releases what it holds. A second stop does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await Server.DisposeAsync();
        }
    }

    /// <summary>Stops the helper and removes its folder, once nothing in it is mounted.</summary>
    public async ValueTask DisposeAndRemoveAsync()
    {
        await DisposeAsync();
        if (Directory.Exists(Address))
        {
            Directory.Delete(Address, recursive: true);
        }
    }
}
