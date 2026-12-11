using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Restricts a test to a root run on Linux that names a folder on a thin LVM
/// logical volume in <see cref="LvmVolume.Variable"/>, as CI's root step does
/// (ADR-0072 Amendment 17). Elsewhere it is skipped and says which of those
/// it lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class LvmConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to a root run with a folder on a thin logical volume named.</summary>
    public LvmConditionAttribute()
        : base(ConditionMode.Include)
    {
        _skipReason = TestPlatform.SkipReason(TestPlatforms.Linux, "the helper's LVM mechanism is Linux's")
            ?? (!Environment.IsPrivilegedProcess
                ? "Requires root: only root takes an LVM snapshot and mounts it."
                : LvmVolume.Folder is not { } folder
                    ? $"Requires a folder on a thin LVM logical volume named in {LvmVolume.Variable}, as CI's root step names one."
                    : new LocalFileSystemSource().DescribeVolume(folder).Offer is not VolumeSnapshotOffer.Lvm
                        ? $"{LvmVolume.Variable} names {folder}, which is not on a thin LVM logical volume."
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
    public override string GroupName => "Lvm";
}

/// <summary>
/// The thin pool CI's root step makes on a loop device, and what a test makes
/// in it: a thin logical volume of its own, its file system made and mounted
/// beneath the folder named, and snapshots of it taken without the helper.
/// </summary>
internal static class LvmVolume
{
    /// <summary>The variable naming a folder on a thin logical volume.</summary>
    public const string Variable = "FALLBACKPLAN_LVM_FOLDER";

    /// <summary>The folder named, or null where none is.</summary>
    public static string? Folder =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>The volume group holding the folder named.</summary>
    public static string Group => Offer(Folder!).VolumeGroup;

    /// <summary>
    /// A new thin logical volume of the test's own in the pool of the one at
    /// the folder named, with <paramref name="fileSystem"/> made on it and
    /// mounted beneath that folder.
    /// </summary>
    /// <param name="fileSystem">The file system to make: ext4, or xfs, which is made no smaller than 300 MiB.</param>
    /// <returns>Its mount point.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string NewVolume(string fileSystem = "ext4")
    {
        var name = $"t-{Guid.NewGuid().ToString("N")[..12]}";
        var folder = Offer(Folder!);
        var pool = Run(Lvm, "lvs", "--noheadings", "-o", "pool_lv", $"{folder.VolumeGroup}/{folder.LogicalVolume}").Trim();
        Run(Lvm, "lvcreate", "--thin", "--virtualsize", fileSystem == "xfs" ? "320m" : "64m", "--name", name, $"{folder.VolumeGroup}/{pool}");
        Run($"mkfs.{fileSystem}", "-q", $"/dev/{folder.VolumeGroup}/{name}");
        var mountPoint = Path.Combine(Folder!, name);
        Directory.CreateDirectory(mountPoint);
        Run("mount", $"/dev/{folder.VolumeGroup}/{name}", mountPoint);
        return mountPoint;
    }

    /// <summary>A logical volume of the test's own that is not thin, its file system made and mounted beneath the folder named.</summary>
    /// <returns>Its mount point.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string NewThickVolume()
    {
        var name = $"t-{Guid.NewGuid().ToString("N")[..12]}";
        Run(Lvm, "lvcreate", "--size", "32m", "--name", name, Group);
        Run("mkfs.ext4", "-q", $"/dev/{Group}/{name}");
        var mountPoint = Path.Combine(Folder!, name);
        Directory.CreateDirectory(mountPoint);
        Run("mount", $"/dev/{Group}/{name}", mountPoint);
        return mountPoint;
    }

    /// <summary>
    /// Removes a test's logical volume, every snapshot of it with it, once
    /// its mount is gone.
    /// </summary>
    /// <param name="mountPoint">Its mount point.</param>
    [UnsupportedOSPlatform("windows")]
    public static void Destroy(string mountPoint)
    {
        if (MountedAt(mountPoint) is not null)
        {
            Run("umount", mountPoint);
        }

        var name = Path.GetFileName(mountPoint);
        foreach (var snapshot in Snapshots(mountPoint))
        {
            Run(Lvm, "lvremove", "--yes", $"{Group}/{snapshot}");
        }

        Run(Lvm, "lvremove", "--yes", $"{Group}/{name}");
        if (Directory.Exists(mountPoint))
        {
            Directory.Delete(mountPoint);
        }
    }

    /// <summary>The names of the snapshots LVM holds of a test's logical volume, in order.</summary>
    /// <param name="mountPoint">The logical volume's mount point.</param>
    /// <returns>The names.</returns>
    [UnsupportedOSPlatform("windows")]
    public static IReadOnlyList<string> Snapshots(string mountPoint) =>
        [.. Run(Lvm, "lvs", "--noheadings", "--separator", "|", "-o", "lv_name,origin", Group)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|'))
            .Where(fields => fields is [_, var origin] && origin == Path.GetFileName(mountPoint))
            .Select(fields => fields[0])
            .Order(StringComparer.Ordinal)];

    /// <summary>A logical volume's tags, as LVM lists them.</summary>
    /// <param name="name">The logical volume's name in <see cref="Group"/>.</param>
    /// <returns>Its tags.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string[] TagsOf(string name) =>
        Run(Lvm, "lvs", "--noheadings", "-o", "lv_tags", $"{Group}/{name}").Trim().Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A logical volume's attributes, as LVM lists them: the second says whether it is written.</summary>
    /// <param name="name">The logical volume's name in <see cref="Group"/>.</param>
    /// <returns>Its attributes.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string AttributesOf(string name) => Run(Lvm, "lvs", "--noheadings", "-o", "lv_attr", $"{Group}/{name}").Trim();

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
    public static string? MountedAt(string path) => BtrfsVolume.MountedAt(path);

    /// <summary>Runs a command, failing the test with what it said where it fails.</summary>
    /// <param name="file">The command.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>What it wrote to its output.</returns>
    public static string Run(string file, params string[] arguments) =>
        BtrfsVolume.Run(file.Contains('/', StringComparison.Ordinal) || OperatingSystem.IsWindows() ? file : SystemPrograms.Standard.Find(file), arguments);

    private static VolumeSnapshotOffer.Lvm Offer(string path)
    {
        Assert.IsInstanceOfType<VolumeSnapshotOffer.Lvm>(Describe(path).Offer, out var offer, path);
        return offer;
    }

    [UnsupportedOSPlatform("windows")]
    private static string Lvm => LvmMechanism.Lvm;
}

/// <summary>
/// The helper with its LVM mechanism, running in this process as root, at an
/// address of its own, its probe the real one.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LvmHelper : IAsyncDisposable
{
    private bool _stopped;

    private LvmHelper(string address, SnapshotHelperServer server)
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
    public string Shown(string name) => Path.Combine(Address, "lvm", name);

    /// <summary>A client of this helper, as the agent asks it.</summary>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client() => new(Address) { AnswerWithin = TimeSpan.FromSeconds(30) };

    /// <summary>The agent's provider, asking this helper.</summary>
    /// <returns>The provider.</returns>
    public SnapshotHelperCapture Provider() => new(new LocalFileSystemSource().DescribeVolume, Client());

    /// <summary>Starts a helper, at a new address or at one another helper used before it.</summary>
    /// <param name="address">The address; a new one where null.</param>
    /// <returns>The helper.</returns>
    public static async Task<LvmHelper> StartAsync(string? address = null)
    {
        address ??= RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var server = await SnapshotHelperServer.StartAsync(
            new SnapshotHelperOptions(address, Self.Account) { Mechanisms = [new LvmMechanism(address, new ProcessCommands())] },
            CancellationToken.None);
        return new LvmHelper(address, server);
    }

    /// <summary>Takes a snapshot of the logical volume holding a path, failing the test where it is refused.</summary>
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
