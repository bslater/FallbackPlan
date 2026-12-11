using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper as systemd runs it (ADR-0072 Amendment 5;
/// FR-SNP-017), in ADR-0033 Amendment 4's shape. The unit the agent's
/// <c>install --snapshot-helper</c> prints, applied as its own guidance says,
/// is enabled and started by a live systemd under every hardening setting it
/// carries. The helper listens at its own address, its socket given to the
/// account the unit names; it runs in the machine's own mount namespace, so a
/// volume snapshot it shows is read by a process outside the unit; a take and
/// a release round-trip through the agent's client; its log reaches the
/// journal; and systemd's stop ends it cleanly, exit status 0, releasing what
/// it held and removing its socket, after which it starts again. Under the
/// same unit it takes and releases a ZFS snapshot, whose programs run as its
/// children (ADR-0072 Amendment 15), and an LVM thin snapshot, whose program
/// suspends the logical volume and writes LVM's own records (Amendment 17).
/// A helper refused as it starts is a
/// failure systemd records with its exit status, and the journal holds why.
/// </summary>
/// <remarks>
/// Registering a unit needs root, and a take needs a Btrfs file system, a
/// ZFS pool or a thin LVM pool: CI's root step has all four, and is where
/// this runs. A container runs no systemd, so
/// these are skipped there, saying so. They run alone: the helper reaps the
/// Btrfs file system's top level as it starts, which every Btrfs test shares,
/// and its unit's name and its address are the machine's own.
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class SnapshotHelperSystemdServiceTests : IDisposable
{
    private const string Systemd = "systemd is Linux's service manager; launchd's and the SCM's are their own classes";

    private const string Units = "/etc/systemd/system";

    private const string Admitted = "nobody";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly List<string> _registered = [];
    private readonly List<string> _subvolumes = [];
    private readonly List<string> _datasets = [];

    private readonly List<string> _logicalVolumes = [];
    private readonly string _scratch = Directory.CreateTempSubdirectory("fbp-helper-systemd-").FullName;

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    [BtrfsCondition]
    public async Task RegisteredAsInstallPrintsIt_ItListensInTheMachinesMountNamespace_TakesAndReleases_AndStopsCleanly()
    {
        var name = ServiceUnit.SnapshotHelperName;
        Assert.IsFalse(File.Exists(UnitPath(name)), $"a snapshot helper is registered on this machine already, as {name}; this test would replace it");
        Apply(Install());

        var subvolume = BtrfsVolume.NewSubvolume();
        _subvolumes.Add(subvolume);
        File.WriteAllText(Path.Combine(subvolume, "notes.txt"), "as it was");
        var socket = SnapshotHelperAddress.SocketIn(SnapshotHelperAddress.Default);
        var client = new SnapshotHelperClient(SnapshotHelperAddress.Default) { AnswerWithin = Wait };

        for (var start = 1; start <= 2; start++)
        {
            if (start > 1)
            {
                Systemctl("start", name);
            }

            await UntilAsync(() => Property(name, "ActiveState") == "active" && File.Exists(socket), $"start {start}: the helper never listened");

            // Given to the account the unit admits, which alone but root may connect.
            Assert.AreEqual(FileOwnership.UserId(Admitted)!.Value.ToString(CultureInfo.InvariantCulture), Run("stat", "-c", "%u", socket).Output.Trim(), $"start {start}: the socket's owner");

            // The machine's own mount namespace: the unit took none of its own.
            var pid = Property(name, "MainPID");
            Assert.AreEqual(new FileInfo("/proc/self/ns/mnt").LinkTarget, new FileInfo($"/proc/{pid}/ns/mnt").LinkTarget, $"start {start}: its mount namespace");

            // What it shows is read here, outside the unit, as the agent reads it.
            var answer = await client.AskAsync(new HelperMessage.Take(subvolume), CancellationToken.None);
            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, $"start {start}: {answer}");
            Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "notes.txt")), $"start {start}: the volume snapshot is seen outside the unit");
            Assert.AreEqual(new HelperMessage.Released(taken.Name), await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));

            // One still held as systemd stops it is released by the stop.
            var held = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(subvolume), CancellationToken.None);

            Systemctl("stop", name);
            Assert.AreEqual("inactive", Property(name, "ActiveState"), $"start {start}: stopped, not failed");
            Assert.AreEqual("success", Property(name, "Result"), $"start {start}: systemd's stop is a clean shutdown");
            Assert.AreEqual("0", Property(name, "ExecMainStatus"), $"start {start}: the helper exited 0");
            Assert.IsFalse(File.Exists(socket), $"start {start}: the socket outlived the helper");
            Assert.IsNull(BtrfsVolume.MountedAt(held.Root), $"start {start}: what it held is no longer shown");
            using (var top = new BtrfsTopLevel(subvolume))
            {
                Assert.IsEmpty(top.KeptNames, $"start {start}: and no longer kept");
            }
        }

        // Its log, its output, is the journal's.
        await UntilAsync(
            () => Run("journalctl", "--unit", name, "--no-pager", "--output", "cat").Output.Contains("  4201 ", StringComparison.Ordinal),
            "the helper's log never reached the journal");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    [ZfsCondition]
    public async Task UnderEveryHardeningSettingItsUnitCarries_ItTakesAndReleasesAZfsSnapshot()
    {
        var name = ServiceUnit.SnapshotHelperName;
        Assert.IsFalse(File.Exists(UnitPath(name)), $"a snapshot helper is registered on this machine already, as {name}; this test would replace it");
        Apply(Install());

        var dataset = ZfsVolume.NewDataset();
        _datasets.Add(dataset);
        File.WriteAllText(Path.Combine(dataset, "notes.txt"), "as it was");
        var socket = SnapshotHelperAddress.SocketIn(SnapshotHelperAddress.Default);
        var client = new SnapshotHelperClient(SnapshotHelperAddress.Default) { AnswerWithin = Wait };
        await UntilAsync(() => Property(name, "ActiveState") == "active" && File.Exists(socket), "the helper never listened");

        // zfs and mount run as the unit's children, under its capability
        // bounding set and NoNewPrivileges.
        var answer = await client.AskAsync(new HelperMessage.Take(dataset), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
        File.WriteAllText(Path.Combine(dataset, "notes.txt"), "as it is now");
        Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "notes.txt")), "the snapshot is seen outside the unit");
        Assert.AreEqual(new HelperMessage.Released(taken.Name), await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        Assert.IsEmpty(ZfsVolume.Snapshots(dataset), "and destroyed");

        Systemctl("stop", name);
        Assert.AreEqual("0", Property(name, "ExecMainStatus"), "the helper exited 0");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    [LvmCondition]
    public async Task UnderEveryHardeningSettingItsUnitCarries_ItTakesAndReleasesAnLvmSnapshot()
    {
        var name = ServiceUnit.SnapshotHelperName;
        Assert.IsFalse(File.Exists(UnitPath(name)), $"a snapshot helper is registered on this machine already, as {name}; this test would replace it");
        Apply(Install());

        var volume = LvmVolume.NewVolume();
        _logicalVolumes.Add(volume);
        File.WriteAllText(Path.Combine(volume, "notes.txt"), "as it was");
        var socket = SnapshotHelperAddress.SocketIn(SnapshotHelperAddress.Default);
        var client = new SnapshotHelperClient(SnapshotHelperAddress.Default) { AnswerWithin = Wait };
        await UntilAsync(() => Property(name, "ActiveState") == "active" && File.Exists(socket), "the helper never listened");

        // lvm and mount run as the unit's children, under its capability
        // bounding set and NoNewPrivileges.
        var answer = await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
        File.WriteAllText(Path.Combine(volume, "notes.txt"), "as it is now");
        Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "notes.txt")), "the snapshot is seen outside the unit");
        Assert.AreEqual(new HelperMessage.Released(taken.Name), await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        Assert.IsEmpty(LvmVolume.Snapshots(volume), "and removed");

        Systemctl("stop", name);
        Assert.AreEqual("0", Property(name, "ExecMainStatus"), "the helper exited 0");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    public async Task AHelperRefusedAsItStarts_IsAFailureSystemdRecords_WithItsExitStatus_AndTheJournalSaysWhy()
    {
        // Its own unit name: it never listens, so it takes nothing of the machine's.
        var name = "fallbackplan-test-" + Guid.NewGuid().ToString("N")[..12];
        _registered.Add(name);
        File.WriteAllText(UnitPath(name), ServiceUnit.SnapshotHelperSystemd(new SnapshotHelperUnitOptions(
            Path.Combine(AppContext.BaseDirectory, "FallbackPlan.SnapshotHelper"), "no-such-account-fbp-4242", ServiceUnit.SharedRuntimeRoot())));
        Systemctl("daemon-reload");
        Systemctl("start", name);

        var status = string.Empty;
        await UntilAsync(
            () =>
            {
                var properties = Run("systemctl", "show", name, "--property=Result,ExecMainStatus").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split('=', 2))
                    .Where(pair => pair.Length == 2)
                    .ToDictionary(pair => pair[0], pair => pair[1].Trim(), StringComparer.Ordinal);
                status = properties.GetValueOrDefault("ExecMainStatus", string.Empty);
                return properties.GetValueOrDefault("Result") == "exit-code";
            },
            "systemd never recorded the refused helper as failed");

        Assert.AreEqual("2", status, "systemd records the helper's own exit status");
        await UntilAsync(
            () => Run("journalctl", "--unit", name, "--no-pager", "--output", "cat").Output.Contains("no-such-account-fbp-4242", StringComparison.Ordinal),
            "the journal never said why");
    }

    public void Dispose()
    {
        foreach (var name in _registered)
        {
            _ = Run("systemctl", "disable", "--now", name);
            _ = Run("systemctl", "reset-failed", name);
            File.Delete(UnitPath(name));
        }

        if (_registered.Count > 0)
        {
            _ = Run("systemctl", "daemon-reload");
        }

        BtrfsVolume.Delete([.. _subvolumes]);
        foreach (var dataset in _datasets)
        {
            ZfsVolume.Destroy(dataset);
        }

        foreach (var volume in _logicalVolumes)
        {
            LvmVolume.Destroy(volume);
        }

        // The folder the helper made, once nothing it showed is mounted there.
        var folder = SnapshotHelperAddress.Default;
        if (_registered.Contains(ServiceUnit.SnapshotHelperName) && Directory.Exists(folder)
            && !File.ReadAllLines("/proc/self/mountinfo").Any(line => line.Split(' ')[4].StartsWith(folder + "/", StringComparison.Ordinal)))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.Delete(_scratch, recursive: true);
    }

    private static string UnitPath(string name) => Path.Combine(Units, $"{name}.service");

    private static string AgentApphost()
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        return apphost;
    }

    /// <summary>The unit, the file it is written to and the command that applies it, as the agent's install prints them.</summary>
    private Printed Install()
    {
        var (exitCode, unit, guidance) = Run(
            AgentApphost(),
            "install", "--snapshot-helper", "--target", "systemd", "--user", Admitted,
            "--archives", Path.Combine(_scratch, "archives"), "--state", Path.Combine(_scratch, "state"));
        Assert.AreEqual(0, exitCode, $"install failed: {guidance}");

        const string Marker = "# To apply: write it to ";
        var apply = guidance.Split('\n').SingleOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
        Assert.IsNotNull(apply, $"install printed no guidance to apply its unit: {guidance}");

        var destination = apply[Marker.Length..apply.IndexOf(", then", StringComparison.Ordinal)];
        var command = apply[(apply.IndexOf('`', StringComparison.Ordinal) + 1)..apply.LastIndexOf('`')];
        Assert.AreEqual(UnitPath(ServiceUnit.SnapshotHelperName), destination, "install names the unit's own file");

        _registered.Add(ServiceUnit.SnapshotHelperName);
        return new Printed(unit, destination, command);
    }

    /// <summary>Writes the unit where the guidance says and runs its command, as an operator would.</summary>
    private static void Apply(Printed printed)
    {
        File.WriteAllText(printed.Destination, printed.Unit);
        var (exitCode, output, error) = Run("/bin/sh", "-c", printed.Command);
        Assert.AreEqual(0, exitCode, $"`{printed.Command}` failed: {output}{error}");
    }

    private static void Systemctl(params string[] arguments)
    {
        var (exitCode, output, error) = Run("systemctl", arguments);
        Assert.AreEqual(0, exitCode, $"systemctl {string.Join(' ', arguments)} failed: {output}{error}");
    }

    /// <summary>One of a unit's properties, as <c>systemctl show</c> gives it.</summary>
    private static string Property(string name, string property) =>
        Run("systemctl", "show", name, $"--property={property}", "--value").Output.Trim();

    private static (int ExitCode, string Output, string Error) Run(string fileName, params string[] arguments)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.IsTrue(process.WaitForExit(Wait), $"{fileName} did not finish");
        return (process.ExitCode, output.Result, error.Result);
    }

    private static async Task UntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail(because);
            }

            await Task.Delay(200);
        }
    }

    private sealed record Printed(string Unit, string Destination, string Command);
}
