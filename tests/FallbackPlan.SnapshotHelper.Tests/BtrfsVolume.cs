using System.Diagnostics;
using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Restricts a test to a root run on Linux that names a folder on a Btrfs
/// subvolume in <see cref="BtrfsVolume.Variable"/>, as CI's root step does
/// (ADR-0072 Amendment 4). Elsewhere it is skipped and says which of those it
/// lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class BtrfsConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to a root run with a Btrfs folder named.</summary>
    public BtrfsConditionAttribute()
        : base(ConditionMode.Include)
    {
        _skipReason = TestPlatform.SkipReason(TestPlatforms.Linux, "Btrfs is a Linux file system")
            ?? (!Environment.IsPrivilegedProcess
                ? "Requires root: only root takes a Btrfs volume snapshot and mounts it."
                : BtrfsVolume.Folder is not { } folder
                    ? $"Requires a folder on a Btrfs subvolume named in {BtrfsVolume.Variable}, as CI's root step names one."
                    : new LocalFileSystemSource().DescribeVolume(folder).FileSystem != "btrfs"
                        ? $"{BtrfsVolume.Variable} names {folder}, which is not on Btrfs."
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
    public override string GroupName => "Btrfs";
}

/// <summary>
/// The Btrfs file system CI's root step makes on a loop device, and what a
/// test makes in it: a subvolume of its own under the folder it names, and,
/// to look where the helper keeps its volume snapshots, the file system's
/// top level mounted for a moment.
/// </summary>
internal static class BtrfsVolume
{
    /// <summary>The variable naming a folder on a Btrfs subvolume.</summary>
    public const string Variable = "FALLBACKPLAN_BTRFS_FOLDER";

    /// <summary>The folder named, or null where none is.</summary>
    public static string? Folder =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>A new subvolume of the test's own, under the folder named, or under <paramref name="parent"/>.</summary>
    /// <param name="parent">The folder to make it in.</param>
    /// <returns>Its path.</returns>
    public static string NewSubvolume(string? parent = null)
    {
        var path = Path.Combine(parent ?? Folder!, $"t-{Guid.NewGuid().ToString("N")[..12]}");
        Run("btrfs", "subvolume", "create", path);
        return path;
    }

    /// <summary>Deletes subvolumes, each after any nested in it, leaving none of a test's behind.</summary>
    /// <param name="subvolumes">The subvolumes, outermost first.</param>
    public static void Delete(params string[] subvolumes)
    {
        foreach (var subvolume in subvolumes.Reverse().Where(Directory.Exists))
        {
            Run("btrfs", "subvolume", "delete", subvolume);
        }
    }

    /// <summary>The volume a path is on, as the helper's own probe finds it.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The volume.</returns>
    public static VolumeDescription Describe(string path) => new LocalFileSystemSource().DescribeVolume(path);

    /// <summary>The device a path is on, as a walk reports it live.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The device.</returns>
    public static ulong Device(string path) => new LocalFileSystemSource().DeviceOf(path)!.Value;

    /// <summary>Whether something is mounted at <paramref name="path"/>, by this process's own table.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The mount's options, or null where nothing is mounted there.</returns>
    public static string? MountedAt(string path) =>
        File.ReadAllLines("/proc/self/mountinfo")
            .Select(line => line.Split(' '))
            .Where(fields => fields.Length > 5 && fields[4] == path)
            .Select(fields => fields[5])
            .LastOrDefault();

    /// <summary>Runs a command, failing the test with what it said where it fails.</summary>
    /// <param name="file">The command.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>What it wrote to its output.</returns>
    public static string Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"{file} {string.Join(' ', arguments)}: {error}");
        return output;
    }
}

/// <summary>
/// The top level of the Btrfs file system a path is on, mounted for a test to
/// look at, under a folder of the test's own, and unmounted as it is disposed.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class BtrfsTopLevel : IDisposable
{
    public BtrfsTopLevel(string onTheVolumeOf)
    {
        var volume = BtrfsVolume.Describe(onTheVolumeOf);
        Path = System.IO.Path.Combine("/tmp", $"fbp-top-{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(Path);
        BtrfsVolume.Run("mount", "-t", "btrfs", "-o", "subvolid=5", volume.Source!, Path);
    }

    /// <summary>Where it is mounted.</summary>
    public string Path { get; }

    /// <summary>The folder at the top level the helper keeps its volume snapshots in.</summary>
    public string Kept => System.IO.Path.Combine(Path, BtrfsMechanism.Container);

    /// <summary>The names of the volume snapshots kept there now.</summary>
    public IReadOnlyList<string> KeptNames =>
        Directory.Exists(Kept) ? [.. Directory.EnumerateDirectories(Kept).Select(System.IO.Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)] : [];

    public void Dispose()
    {
        BtrfsVolume.Run("umount", Path);
        Directory.Delete(Path);
    }
}

/// <summary>
/// The helper with its Btrfs mechanism, running in this process as root, at
/// an address of its own, its probe the real one.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class BtrfsHelper : IAsyncDisposable
{
    private bool _stopped;

    private BtrfsHelper(string address, SnapshotHelperServer server)
    {
        Address = address;
        Server = server;
    }

    /// <summary>The helper's folder.</summary>
    public string Address { get; }

    public SnapshotHelperServer Server { get; }

    /// <summary>Where the helper shows the volume snapshot of that name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The path.</returns>
    public string Shown(string name) => Path.Combine(Address, "snapshots", name);

    /// <summary>A client of this helper, as the agent asks it.</summary>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client() => new(Address) { AnswerWithin = TimeSpan.FromSeconds(30) };

    /// <summary>The agent's provider, asking this helper.</summary>
    /// <returns>The provider.</returns>
    public SnapshotHelperCapture Provider() => new(new LocalFileSystemSource().DescribeVolume, Client());

    /// <summary>Starts a helper, at a new address or at one another helper used before it.</summary>
    /// <param name="address">The address; a new one where null.</param>
    /// <returns>The helper.</returns>
    public static async Task<BtrfsHelper> StartAsync(string? address = null)
    {
        address ??= RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var server = await SnapshotHelperServer.StartAsync(
            new SnapshotHelperOptions(address, Self.Account) { Mechanisms = [new BtrfsMechanism(address)] },
            CancellationToken.None);
        return new BtrfsHelper(address, server);
    }

    /// <summary>Takes a volume snapshot of the volume holding a path, failing the test where it is refused.</summary>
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
