using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// Restricts a test to a root run on macOS, as CI's root step runs it
/// (ADR-0072 Amendment 14). Elsewhere it is skipped and says which of those
/// it lacks.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class ApfsConditionAttribute : ConditionBaseAttribute
{
    private readonly string? _skipReason;

    /// <summary>Restricts the test to a root run on macOS.</summary>
    public ApfsConditionAttribute()
        : base(ConditionMode.Include) =>
        _skipReason = TestPlatform.SkipReason(TestPlatforms.MacOs, "an APFS local snapshot is macOS's")
            ?? (!Environment.IsPrivilegedProcess
                ? "Requires root: only root takes a local snapshot and mounts it."
                : null);

    /// <inheritdoc />
    public override bool ShouldRun => _skipReason is null;

    /// <inheritdoc />
    public override string? IgnoreMessage => _skipReason;

    /// <summary>
    /// A group of its own, so that beside a platform condition it narrows the
    /// test to both rather than running it where either holds.
    /// </summary>
    public override string GroupName => "Apfs";
}

/// <summary>
/// What an APFS test reads and looks at: a folder of its own on the runner's
/// data volume, at a path with no link in it that a firmlink reaches the
/// volume by; the volume the probe finds it on; a file read through a mount
/// the helper answered; and what macOS's own <c>tmutil</c> and <c>mount</c>
/// list, oracles beside the mechanism's own records.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class ApfsVolume
{
    /// <summary>A new folder of the test's own, beneath <c>/private/tmp</c>, which <c>/private</c> reaches the data volume by.</summary>
    /// <returns>Its path.</returns>
    public static string NewFolder() =>
        Directory.CreateDirectory(Path.Combine("/private/tmp", "fbp-apfs-" + Guid.NewGuid().ToString("n")[..12])).FullName;

    /// <summary>The volume a path is on, as the helper's own probe finds it, failing the test where it offers no APFS volume snapshot.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The volume.</returns>
    public static VolumeDescription Describe(string path)
    {
        var volume = new LocalFileSystemSource().DescribeVolume(path);
        Assert.IsInstanceOfType<VolumeSnapshotOffer.Apfs>(
            volume.Offer, $"{path} is on {volume.FileSystem} at {volume.MountPoint}, which offers {volume.Offer}");
        Console.WriteLine($"{path} is on {volume.FileSystem} at {volume.MountPoint}, from {volume.Source}");
        return volume;
    }

    /// <summary>A file read through a mount the helper answered, where the agent would read it.</summary>
    /// <param name="file">The file, where it is declared.</param>
    /// <param name="root">The root the helper answered.</param>
    /// <param name="base">The mount point it answered.</param>
    /// <returns>What the file held when the local snapshot was taken.</returns>
    public static string ReadThrough(string file, string root, string @base)
    {
        var read = SnapshotHelperCapture.ReadPath(
            SnapshotHelperCapture.OnDataVolume(SnapshotHelperCapture.Resolved(file), @base), root, @base, windows: false);
        Assert.IsNotNull(read, $"{file} is not beneath {@base}");
        return File.ReadAllText(read);
    }

    /// <summary>The local snapshots <c>tmutil</c> lists of the volume at a mount point.</summary>
    /// <param name="mountPoint">The mount point.</param>
    /// <returns>Their names.</returns>
    public static async Task<List<string>> LocalSnapshotsAsync(string mountPoint)
    {
        var listed = await new ProcessCommands().RunAsync(ApfsMechanism.Tmutil, ["listlocalsnapshots", mountPoint], CancellationToken.None);
        Assert.IsTrue(listed.Succeeded, listed.Said);
        return [.. listed.Output
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("com.apple.TimeMachine.", StringComparison.Ordinal))];
    }

    /// <summary>
    /// What macOS says of a refused local snapshot, for the record of the
    /// failure: its version and protections, whether this process may read
    /// what only Full Disk Access reads, what <c>tmutil</c> answers asked of
    /// the volume and of the root, and what the log says of the refusal.
    /// </summary>
    /// <param name="mountPoint">The volume's mount point.</param>
    /// <returns>Each command and what it answered.</returns>
    public static async Task<string> DiagnoseAsync(string mountPoint)
    {
        var commands = new ProcessCommands();
        var report = new System.Text.StringBuilder();
        string[][] asked =
        [
            ["/usr/bin/sw_vers"],
            ["/usr/bin/csrutil", "status"],
            ["/usr/sbin/sysctl", "kern.hv_vmm_present"],
            ["/usr/bin/id"],
            ["/usr/bin/tmutil", "destinationinfo"],
            ["/usr/bin/tmutil", "listlocalsnapshots", mountPoint],
            ["/usr/bin/tmutil", "localsnapshot", mountPoint],
            ["/usr/bin/tmutil", "localsnapshot", "/"],
            ["/bin/ls", "-l", "/Library/Application Support/com.apple.TCC/TCC.db"],
            ["/usr/bin/head", "-c", "16", "/Library/Application Support/com.apple.TCC/TCC.db"],
            ["/usr/bin/sqlite3", "/Library/Application Support/com.apple.TCC/TCC.db",
                "select client, client_type, auth_value from access where service = 'kTCCServiceSystemPolicyAllFiles'"],
            ["/usr/bin/log", "show", "--last", "3m", "--style", "compact", "--predicate",
                "process == \"tmutil\" OR process == \"backupd\" OR process == \"backupd-helper\" OR process == \"tccd\" OR eventMessage CONTAINS[c] \"snapshot\""],
        ];
        foreach (var command in asked)
        {
            CommandOutcome answered;
            try
            {
                answered = await commands.RunAsync(command[0], command[1..], CancellationToken.None);
            }
            catch (System.ComponentModel.Win32Exception missing)
            {
                report.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"$ {string.Join(' ', command)}: {missing.Message}");
                continue;
            }

            var lines = (answered.Output + answered.Error).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            report.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"$ {string.Join(' ', command)} (exit {answered.ExitCode})");
            foreach (var line in lines.TakeLast(80))
            {
                report.AppendLine("  " + line);
            }
        }

        return report.ToString();
    }

    /// <summary>What <c>mount</c> lists mounted at a folder, or null where nothing is; <c>mount</c> names a mount point with its links resolved.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>Its line, naming what is mounted and how.</returns>
    public static async Task<string?> MountedAtAsync(string folder)
    {
        var mounted = await new ProcessCommands().RunAsync("/sbin/mount", [], CancellationToken.None);
        Assert.IsTrue(mounted.Succeeded, mounted.Said);
        return mounted.Output
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.Contains($" on {SnapshotHelperCapture.Resolved(folder)} (", StringComparison.Ordinal));
    }
}

/// <summary>A helper with the APFS mechanism, at an address of its own.</summary>
[SupportedOSPlatform("macos")]
internal sealed class ApfsHelper : IAsyncDisposable
{
    private ApfsHelper(string address, SnapshotHelperServer server)
    {
        Address = address;
        Server = server;
    }

    /// <summary>The helper's folder, holding its socket, its records and its mounts.</summary>
    public string Address { get; }

    public SnapshotHelperServer Server { get; }

    /// <summary>A client of this helper, as the agent asks it, waiting as long as a local snapshot may take.</summary>
    /// <returns>The client.</returns>
    public SnapshotHelperClient Client() => new(Address) { AnswerWithin = TimeSpan.FromMinutes(3) };

    /// <summary>The agent's provider, asking this helper, over the real probe.</summary>
    /// <returns>The provider.</returns>
    public SnapshotHelperCapture Provider() => new(new LocalFileSystemSource().DescribeVolume, Client());

    /// <summary>Starts a helper at a folder of its own.</summary>
    /// <returns>The helper.</returns>
    public static async Task<ApfsHelper> StartAsync()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        var server = await SnapshotHelperServer.StartAsync(
            new SnapshotHelperOptions(address, Self.Account) { Mechanisms = [new ApfsMechanism(address, new ProcessCommands())] },
            CancellationToken.None);
        return new ApfsHelper(address, server);
    }

    /// <summary>Stops the helper, which releases what it holds, and deletes its folder.</summary>
    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        try
        {
            Directory.Delete(Address, recursive: true);
        }
        catch (IOException)
        {
            // A test's leftovers in the temporary directory are not a failure of it.
        }
    }
}
