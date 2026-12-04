using System.Diagnostics;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent as systemd runs it (ADR-0033 Amendment 4; FR-SVC-008,
/// FR-SVC-002). The unit <c>install</c> prints, applied as its own guidance
/// says, is enabled and started by a live systemd and listens. systemd's stop
/// is a clean shutdown, exit status 0, and the writer lock and the socket are
/// free for the next start. An agent that ends on its own with an error is a
/// failure systemd records with the agent's exit status: one refused as it
/// starts, and a second unit refused the writer role another holds, which
/// leaves the first listening. And a state directory whose path holds a
/// <c>$</c> and a <c>%</c> is the directory the agent runs on.
/// </summary>
/// <remarks>
/// Registering a unit needs root. CI's Linux runner runs the suite as another
/// account, so this class runs there in a step of its own, as root, and is
/// skipped in the suite's own step; a container is root but runs no systemd.
/// The units run as root, the definition's default where no account is
/// named, and so does the client that connects to them.
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
public sealed class AgentSystemdServiceTests : IDisposable
{
    private const string Systemd = "systemd is Linux's service manager; launchd's and the SCM's are their own classes";

    private const string Units = "/etc/systemd/system";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly HostHarness _harness = new();
    private readonly List<string> _registered = [];
    private readonly List<string> _scratch = [];

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    public async Task RegisteredAsInstallPrintsIt_SystemdStartsItListening_StopsItCleanly_AndStartsItAgain()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        var name = NewUnitName();
        Apply(Install(name, _harness.ArchivesRoot, _harness.StateDirectory));

        for (var start = 1; start <= 2; start++)
        {
            if (start > 1)
            {
                Systemctl("start", name);
            }

            await UntilAsync(
                () => Property(name, "ActiveState") == "active" && LocalEndpoint.Exists(_harness.StateDirectory),
                $"start {start}: the service never listened");
            await DescribeAsync(_harness.StateDirectory);

            // systemctl stop returns once the unit's processes have gone.
            Systemctl("stop", name);
            Assert.AreEqual("inactive", Property(name, "ActiveState"), $"start {start}: stopped, not failed");
            Assert.AreEqual("success", Property(name, "Result"), $"start {start}: systemd's stop is a clean shutdown");
            Assert.AreEqual("0", Property(name, "ExecMainStatus"), $"start {start}: the agent exited 0");

            // The listener removes its socket as the agent unwinds, and the
            // writer lock goes with it: a second start that listens is one
            // that took the lock the first gave back.
            Assert.IsFalse(LocalEndpoint.Exists(_harness.StateDirectory), $"start {start}: the socket outlived the service");
        }
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    public async Task AnAgentThatEndsOnItsOwnWithAnError_IsAFailureSystemdRecords_WithTheAgentsExitStatus()
    {
        // A run that refuses as it starts: a log level nobody recognises is
        // refused with exit code 1 before anything else is opened (ADR-0043 §6).
        var name = NewUnitName();
        var unit = WithArguments(Generated(_harness.StateDirectory), "--log-level", "no-such-level");
        Register(name, unit);
        Systemctl("start", name);

        // The unit restarts on failure, so the status is read while it waits
        // to, in one reading: a restart resets both.
        var failed = await FailedAsync(name);
        Assert.AreEqual("1", failed, "systemd records the agent's own exit status");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    public async Task ASecondUnitOnAStateDirectoryAnotherHolds_IsAFailureSystemdRecords_AndTheFirstListensOn()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");
        var unit = Generated(_harness.StateDirectory);

        var holder = NewUnitName();
        Register(holder, unit);
        Systemctl("start", holder);
        await UntilAsync(() => LocalEndpoint.Exists(_harness.StateDirectory), "the first unit never listened");

        // The second is refused the writer role as its runtime starts, and
        // exits 1 (FR-SVC-002).
        var refused = NewUnitName();
        Register(refused, unit);
        Systemctl("start", refused);
        Assert.AreEqual("1", await FailedAsync(refused), "systemd records the refused agent's exit status");

        Assert.AreEqual("active", Property(holder, "ActiveState"), "the unit holding the writer role runs on");
        await DescribeAsync(_harness.StateDirectory);
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.Linux, Systemd)]
    public async Task AStateDirectoryWhosePathHoldsADollarAndAPercent_IsTheOneTheAgentRunsOn()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        // The harness's state directory, reached through a path systemd would
        // otherwise read as an environment variable and two specifiers.
        var odd = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "fbp-systemd-" + Guid.NewGuid().ToString("N")[..12])).FullName;
        _scratch.Add(odd);
        var state = Path.Combine(odd, "state $HOME 100%h%%");
        File.CreateSymbolicLink(state, _harness.StateDirectory);

        var name = NewUnitName();
        Apply(Install(name, _harness.ArchivesRoot, state));

        await UntilAsync(() => LocalEndpoint.Exists(state), "the agent never listened on the state directory it was given");
        await DescribeAsync(state);
    }

    public void Dispose()
    {
        foreach (var name in _registered)
        {
            _ = Run("systemctl", ["disable", "--now", name]);
            _ = Run("systemctl", ["reset-failed", name]);
            File.Delete(UnitPath(name));
        }

        if (_registered.Count > 0)
        {
            _ = Run("systemctl", ["daemon-reload"]);
        }

        foreach (var directory in _scratch)
        {
            Directory.Delete(directory, recursive: true);
        }

        _harness.Dispose();
    }

    /// <summary>A unit name no other test or run shares.</summary>
    private static string NewUnitName() => "fallbackplan-test-" + Guid.NewGuid().ToString("N")[..12];

    private static string UnitPath(string name) => Path.Combine(Units, $"{name}.service");

    private static string Apphost()
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        return apphost;
    }

    /// <summary>The unit, the file it is written to and the command that applies it, as <c>install</c> prints them.</summary>
    private Printed Install(string name, string archivesRoot, string stateDirectory)
    {
        var (exitCode, unit, guidance) = Run(
            Apphost(),
            ["install", "--target", "systemd", "--archives", archivesRoot, "--state", stateDirectory, "--name", name]);
        Assert.AreEqual(0, exitCode, $"install failed: {guidance}");

        const string Marker = "# To apply: write it to ";
        var apply = guidance.Split('\n').SingleOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
        Assert.IsNotNull(apply, $"install printed no guidance to apply its unit: {guidance}");

        var destination = apply[Marker.Length..apply.IndexOf(", then", StringComparison.Ordinal)];
        var opens = apply.IndexOf('`', StringComparison.Ordinal);
        var command = apply[(opens + 1)..apply.LastIndexOf('`')];
        Assert.AreEqual(UnitPath(name), destination, "install names the unit's own file");

        _registered.Add(name);
        return new Printed(unit, destination, command);
    }

    /// <summary>Writes the unit where the guidance says and runs its command, as an operator would.</summary>
    private static void Apply(Printed printed)
    {
        File.WriteAllText(printed.Destination, printed.Unit);
        var (exitCode, output, error) = Run("/bin/sh", ["-c", printed.Command]);
        Assert.AreEqual(0, exitCode, $"`{printed.Command}` failed: {output}{error}");
    }

    /// <summary>The unit <c>install</c> would print for the harness's archives and this state directory.</summary>
    private string Generated(string stateDirectory) =>
        ServiceUnit.Systemd(new ServiceUnitOptions(
            Apphost(), _harness.ArchivesRoot, stateDirectory, Account: null, "fallbackplan-test",
            LaunchdLabel: "org.fallbackplan.test", RemoteInterface: null, RemotePort: null, ServiceUnit.SharedRuntimeRoot()));

    /// <summary>The unit with these words added to its command line.</summary>
    private static string WithArguments(string unit, params string[] words)
    {
        var line = unit.Split('\n').Single(text => text.StartsWith("ExecStart=", StringComparison.Ordinal));
        return unit.Replace(line, line + string.Concat(words.Select(word => $" \"{word}\"")), StringComparison.Ordinal);
    }

    private void Register(string name, string unit)
    {
        _registered.Add(name);
        File.WriteAllText(UnitPath(name), unit);
        Systemctl("daemon-reload");
    }

    private static async Task DescribeAsync(string stateDirectory)
    {
        using var timeout = new CancellationTokenSource(Wait);
        await using var client = await LocalServiceClient.ConnectAsync(stateDirectory, "systemd-service-test", timeout.Token);
        Assert.IsInstanceOfType<Api.ServiceDescriptionResult>(
            await client.ExecuteAsync(new Api.DescribeServiceCommand(), timeout.Token));
    }

    private static void Systemctl(params string[] arguments)
    {
        var (exitCode, output, error) = Run("systemctl", arguments);
        Assert.AreEqual(0, exitCode, $"systemctl {string.Join(' ', arguments)} failed: {output}{error}");
    }

    /// <summary>
    /// The exit status systemd recorded once the unit's main process failed,
    /// read in the same reading as the result that says it did.
    /// </summary>
    private static async Task<string> FailedAsync(string name)
    {
        var status = string.Empty;
        await UntilAsync(
            () =>
            {
                var (_, output, _) = Run("systemctl", ["show", name, "--property=Result,ExecMainStatus"]);
                var properties = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split('=', 2))
                    .Where(pair => pair.Length == 2)
                    .ToDictionary(pair => pair[0], pair => pair[1].Trim(), StringComparer.Ordinal);
                status = properties.GetValueOrDefault("ExecMainStatus", string.Empty);
                return properties.GetValueOrDefault("Result") == "exit-code";
            },
            $"systemd never recorded {name} as failed");
        return status;
    }

    /// <summary>One of a unit's properties, as <c>systemctl show</c> gives it.</summary>
    private static string Property(string name, string property)
    {
        var (_, output, _) = Run("systemctl", ["show", name, $"--property={property}", "--value"]);
        return output.Trim();
    }

    private static (int ExitCode, string Output, string Error) Run(string fileName, IEnumerable<string> arguments)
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
