using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper as launchd runs it (ADR-0072 Amendment 5;
/// FR-SNP-017), in ADR-0033 Amendment 5's shape. The LaunchDaemon the agent's
/// <c>install --snapshot-helper</c> prints, written where its guidance says and
/// loaded with its command, listens at the helper's own address, its socket
/// given to the account the job names. A take and a release round-trip through
/// the agent's client: the job takes an APFS local snapshot and mounts it where
/// the agent, outside the job, reads a file as it was (ADR-0072 Amendment 14),
/// and releases it, unmounted and deleted. launchd's stop signal is a clean
/// exit with code 0 that releases what the helper holds, after which the job's
/// keep-alive starts it again; booting the job out stops it for good and
/// removes its socket; and its log is kept in the file the job names, which is
/// root's alone.
/// </summary>
/// <remarks>
/// Loading a LaunchDaemon needs root, so this runs in CI's root step on its
/// macOS runner, and is skipped elsewhere. It runs alone: the job's label and
/// the helper's address are the machine's own.
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
[DoNotParallelize]
[SupportedOSPlatform("macos")]
public sealed partial class SnapshotHelperLaunchdServiceTests : IDisposable
{
    private const string Launchd = "launchd is macOS's service manager; systemd's and the SCM's are their own classes";

    private const string Daemons = "/Library/LaunchDaemons";

    private const string Admitted = "nobody";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly string _scratch = Directory.CreateTempSubdirectory("fbp-helper-launchd-").FullName;
    private bool _loaded;
    private bool _logWasThere;

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.MacOs, Launchd)]
    public async Task LoadedAsInstallPrintsIt_ItListensAndAnswers_StopsCleanly_IsKeptAlive_AndIsBootedOut()
    {
        var label = ServiceUnit.SnapshotHelperLabel;
        Assert.IsFalse(File.Exists(PlistPath(label)), $"a snapshot helper is loaded on this machine already, as {label}; this test would replace it");
        _logWasThere = File.Exists(ServiceUnit.SnapshotHelperLaunchdLog);
        Apply(Install());
        _loaded = true;

        var socket = SnapshotHelperAddress.SocketIn(SnapshotHelperAddress.Default);
        await UntilAsync(() => Job(label).Pid is not null && File.Exists(socket), "the job never listened");
        Assert.AreEqual(
            FileOwnership.UserId(Admitted)!.Value.ToString(CultureInfo.InvariantCulture),
            Run("stat", "-f", "%u", socket).Output.Trim(),
            "the socket is the account's the job admits");

        // Through the agent's client: the job takes a local snapshot of the
        // volume the scratch folder is on, read here, outside the job.
        var notes = Path.Combine(_scratch, "notes.txt");
        File.WriteAllText(notes, "as it was");
        var client = new SnapshotHelperClient(SnapshotHelperAddress.Default) { AnswerWithin = Wait };
        var clock = Stopwatch.StartNew();
        var answer = await client.AskAsync(new HelperMessage.Take(_scratch), CancellationToken.None);
        Console.WriteLine($"take answered in {clock.Elapsed.TotalSeconds:F1} s: {answer}");
        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
        File.WriteAllText(notes, "as it is now");
        Assert.AreEqual("as it was", ApfsVolume.ReadThrough(notes, taken.Root, taken.Base), "the local snapshot is read outside the job");
        Assert.AreEqual(new HelperMessage.Released(taken.Name), await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        Assert.IsNull(await ApfsVolume.MountedAtAsync(taken.Root), "released, unmounted");
        Assert.IsInstanceOfType<HelperMessage.Refused>(
            await client.AskAsync(new HelperMessage.Release("fallbackplan-never-taken"), CancellationToken.None));

        // launchd's own stop signal releases what the helper holds; the
        // keep-alive starts it again.
        var before = await ApfsVolume.LocalSnapshotsAsync(taken.Base);
        var held = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(_scratch), CancellationToken.None);
        var made = Assert.ContainsSingle((await ApfsVolume.LocalSnapshotsAsync(held.Base)).Except(before));
        var first = Job(label).Pid;
        Launchctl("kill", "SIGTERM", $"system/{label}");
        await UntilAsync(
            () => Job(label) is { LastExitCode: "0", Pid: { } pid } && pid != first,
            "the job never recorded a clean exit and started again");
        await UntilAsync(() => File.Exists(socket), "the second start never listened");
        Assert.IsNull(await ApfsVolume.MountedAtAsync(held.Root), "what it held as launchd stopped it is no longer mounted");
        Assert.DoesNotContain(made, await ApfsVolume.LocalSnapshotsAsync(held.Base), "nor kept");

        // Booting the job out stops it for good, and the socket goes with it.
        Launchctl("bootout", $"system/{label}");
        _loaded = false;
        await UntilAsync(() => !File.Exists(socket), "the socket outlived the job");

        var log = File.ReadAllText(ServiceUnit.SnapshotHelperLaunchdLog);
        Assert.Contains("  4200 ", log, StringComparison.Ordinal);
        Assert.Contains("  4201 ", log, StringComparison.Ordinal);
        if (!_logWasThere)
        {
            const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            Assert.AreEqual((UnixFileMode)0, File.GetUnixFileMode(ServiceUnit.SnapshotHelperLaunchdLog) & Others, "the log launchd made is root's alone");
        }
    }

    public void Dispose()
    {
        if (_loaded)
        {
            _ = Run("launchctl", "bootout", $"system/{ServiceUnit.SnapshotHelperLabel}");
        }

        File.Delete(PlistPath(ServiceUnit.SnapshotHelperLabel));
        if (!_logWasThere)
        {
            File.Delete(ServiceUnit.SnapshotHelperLaunchdLog);
        }

        if (Directory.Exists(SnapshotHelperAddress.Default))
        {
            Directory.Delete(SnapshotHelperAddress.Default, recursive: true);
        }

        Directory.Delete(_scratch, recursive: true);
    }

    private static string PlistPath(string label) => Path.Combine(Daemons, $"{label}.plist");

    private static string AgentApphost()
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        return apphost;
    }

    /// <summary>The job, the file it is written to and the command that loads it, as the agent's install prints them.</summary>
    private Printed Install()
    {
        var (exitCode, plist, guidance) = Run(
            AgentApphost(),
            "install", "--snapshot-helper", "--target", "launchd", "--user", Admitted,
            "--archives", Path.Combine(_scratch, "archives"), "--state", Path.Combine(_scratch, "state"));
        Assert.AreEqual(0, exitCode, $"install failed: {guidance}");

        const string Marker = "# To apply: write it to ";
        var apply = guidance.Split('\n').SingleOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
        Assert.IsNotNull(apply, $"install printed no guidance to load its job: {guidance}");

        var destination = apply[Marker.Length..apply.IndexOf(' ', Marker.Length)];
        var command = apply[(apply.IndexOf('`', StringComparison.Ordinal) + 1)..apply.LastIndexOf('`')];
        Assert.AreEqual(PlistPath(ServiceUnit.SnapshotHelperLabel), destination, "install names the job's own file");
        return new Printed(plist, destination, command);
    }

    /// <summary>Writes the job where the guidance says and runs its command, as an operator would.</summary>
    private static void Apply(Printed printed)
    {
        File.WriteAllText(printed.Destination, printed.Plist);
        var (exitCode, output, error) = Run("/bin/sh", "-c", printed.Command);
        Assert.AreEqual(0, exitCode, $"`{printed.Command}` failed: {output}{error}");
    }

    private static void Launchctl(params string[] arguments)
    {
        var (exitCode, output, error) = Run("launchctl", arguments);
        Assert.AreEqual(0, exitCode, $"launchctl {string.Join(' ', arguments)} failed: {output}{error}");
    }

    /// <summary>The job's process and the exit code of its last, as <c>launchctl print</c> shows them.</summary>
    private static JobState Job(string label)
    {
        var output = Run("launchctl", "print", $"system/{label}").Output;
        var pid = PidLine().Match(output);
        var exit = LastExitLine().Match(output);
        return new JobState(
            pid.Success ? int.Parse(pid.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            exit.Success ? exit.Groups[1].Value : null);
    }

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

    [GeneratedRegex(@"^\s*pid = (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex PidLine();

    /// <summary>A code a job has exited with; "(never exited)" is no code at all.</summary>
    [GeneratedRegex(@"^\s*last exit code = (-?\d+)", RegexOptions.Multiline)]
    private static partial Regex LastExitLine();

    private sealed record Printed(string Plist, string Destination, string Command);

    private sealed record JobState(int? Pid, string? LastExitCode);
}
