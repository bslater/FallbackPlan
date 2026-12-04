using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent as launchd runs it (ADR-0033 Amendment 5; FR-SVC-008,
/// FR-SVC-002). The LaunchDaemon <c>install</c> prints, applied as its own
/// guidance says, is loaded by a live launchd and listens. launchd's stop
/// signal is a clean shutdown, exit code 0, after which the job's keep-alive
/// starts the agent again on the writer role the first gave back; booting the
/// job out stops it and frees the socket. An agent that ends on its own with
/// an error is a failure launchd records with the agent's exit code: one
/// refused as it starts, and a second job refused the writer role another
/// holds, which leaves the first listening.
/// </summary>
/// <remarks>
/// Loading a LaunchDaemon needs root. CI's macOS runner runs the suite as
/// another account, so this class runs there in a step of its own, as root,
/// and is skipped in the suite's own step. The jobs run as root, the
/// definition's default where no account is named, and so does the client
/// that connects to them.
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
public sealed partial class AgentLaunchdServiceTests : IDisposable
{
    private const string Launchd = "launchd is macOS's service manager; systemd's and the SCM's are their own classes";

    private const string Daemons = "/Library/LaunchDaemons";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly HostHarness _harness = new();
    private readonly List<string> _loaded = [];

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.MacOs, Launchd)]
    public async Task LoadedAsInstallPrintsIt_ListensAndStopsCleanly_KeptAliveOnTheRoleItGaveBack_AndBootedOut()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        var label = NewLabel();
        Apply(Install(label, _harness.ArchivesRoot, _harness.StateDirectory));

        await UntilAsync(
            () => Job(label).Pid is not null && LocalEndpoint.Exists(_harness.StateDirectory),
            "the job never listened");
        await DescribeAsync(_harness.StateDirectory);
        var first = Job(label).Pid;

        // launchd's own stop signal. The job keeps the agent alive, so it
        // starts a second, which listens only once it holds the writer role
        // the first gave back.
        Launchctl("kill", "SIGTERM", $"system/{label}");
        await UntilAsync(
            () => Job(label) is { LastExitCode: "0", Pid: { } pid } && pid != first,
            "the job never recorded a clean exit and started again");
        await UntilAsync(() => LocalEndpoint.Exists(_harness.StateDirectory), "the second start never listened");
        await DescribeAsync(_harness.StateDirectory);

        // Booting the job out stops it for good, and the socket goes with it.
        Launchctl("bootout", $"system/{label}");
        await UntilAsync(() => !LocalEndpoint.Exists(_harness.StateDirectory), "the socket outlived the job");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.MacOs, Launchd)]
    public async Task AnAgentThatEndsOnItsOwnWithAnError_IsAFailureLaunchdRecords_WithTheAgentsExitCode()
    {
        // A run that refuses as it starts: a log level nobody recognises is
        // refused with exit code 1 before anything else is opened (ADR-0043 §6).
        var label = NewLabel();
        Bootstrap(label, Generated(label, _harness.StateDirectory, "--log-level", "no-such-level"));

        // The job keeps the agent alive, so the code is read as it waits to
        // start it again.
        await UntilAsync(() => Job(label).LastExitCode is not null, "launchd never recorded the agent's exit");
        Assert.AreEqual("1", Job(label).LastExitCode, "launchd records the agent's own exit code");
    }

    [TestMethod]
    [ServiceManagerCondition(TestPlatforms.MacOs, Launchd)]
    public async Task ASecondJobOnAStateDirectoryAnotherHolds_IsAFailureLaunchdRecords_AndTheFirstListensOn()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        var holder = NewLabel();
        Bootstrap(holder, Generated(holder, _harness.StateDirectory));
        await UntilAsync(() => LocalEndpoint.Exists(_harness.StateDirectory), "the first job never listened");
        var holding = Job(holder).Pid;

        // The second is refused the writer role as its runtime starts, and
        // exits 1 (FR-SVC-002).
        var refused = NewLabel();
        Bootstrap(refused, Generated(refused, _harness.StateDirectory));
        await UntilAsync(() => Job(refused).LastExitCode is not null, "launchd never recorded the refusal");
        Assert.AreEqual("1", Job(refused).LastExitCode, "launchd records the refused agent's exit code");

        Assert.AreEqual(holding, Job(holder).Pid, "the job holding the writer role runs on, never restarted");
        await DescribeAsync(_harness.StateDirectory);
    }

    public void Dispose()
    {
        foreach (var label in _loaded)
        {
            _ = Run("launchctl", ["bootout", $"system/{label}"]);
            File.Delete(PlistPath(label));
        }

        _harness.Dispose();
    }

    /// <summary>A label no other test or run shares.</summary>
    private static string NewLabel() => "org.fallbackplan.test." + Guid.NewGuid().ToString("N")[..12];

    private static string PlistPath(string label) => Path.Combine(Daemons, $"{label}.plist");

    private static string Apphost()
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        return apphost;
    }

    /// <summary>The job, the file it is written to and the command that loads it, as <c>install</c> prints them.</summary>
    private Printed Install(string label, string archivesRoot, string stateDirectory)
    {
        var (exitCode, plist, guidance) = Run(
            Apphost(),
            ["install", "--target", "launchd", "--archives", archivesRoot, "--state", stateDirectory, "--name", label]);
        Assert.AreEqual(0, exitCode, $"install failed: {guidance}");

        const string Marker = "# To apply: write it to ";
        var apply = guidance.Split('\n').SingleOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
        Assert.IsNotNull(apply, $"install printed no guidance to load its job: {guidance}");

        var destination = apply[Marker.Length..apply.IndexOf(' ', Marker.Length)];
        var command = apply[(apply.IndexOf('`', StringComparison.Ordinal) + 1)..apply.LastIndexOf('`')];
        Assert.AreEqual(PlistPath(label), destination, "install names the job's own file");

        _loaded.Add(label);
        return new Printed(plist, destination, command);
    }

    /// <summary>Writes the job where the guidance says and runs its command, as an operator would.</summary>
    private static void Apply(Printed printed)
    {
        File.WriteAllText(printed.Destination, printed.Plist);
        var (exitCode, output, error) = Run("/bin/sh", ["-c", printed.Command]);
        Assert.AreEqual(0, exitCode, $"`{printed.Command}` failed: {output}{error}");
    }

    /// <summary>The job <c>install</c> would print for the harness's archives and this state directory, with these words added.</summary>
    private string Generated(string label, string stateDirectory, params string[] words)
    {
        var plist = ServiceUnit.Launchd(new ServiceUnitOptions(
            Apphost(), _harness.ArchivesRoot, stateDirectory, Account: null, "fallbackplan-test",
            label, RemoteInterface: null, RemotePort: null, ServiceUnit.SharedRuntimeRoot()));
        const string End = "    </array>";
        return plist.Replace(
            End,
            string.Concat(words.Select(word => $"        <string>{word}</string>\n")) + End,
            StringComparison.Ordinal);
    }

    private void Bootstrap(string label, string plist)
    {
        _loaded.Add(label);
        File.WriteAllText(PlistPath(label), plist);
        Launchctl("bootstrap", "system", PlistPath(label));
    }

    private static async Task DescribeAsync(string stateDirectory)
    {
        using var timeout = new CancellationTokenSource(Wait);
        await using var client = await LocalServiceClient.ConnectAsync(stateDirectory, "launchd-service-test", timeout.Token);
        Assert.IsInstanceOfType<Api.ServiceDescriptionResult>(
            await client.ExecuteAsync(new Api.DescribeServiceCommand(), timeout.Token));
    }

    private static void Launchctl(params string[] arguments)
    {
        var (exitCode, output, error) = Run("launchctl", arguments);
        Assert.AreEqual(0, exitCode, $"launchctl {string.Join(' ', arguments)} failed: {output}{error}");
    }

    /// <summary>The job's process and the exit code of its last, as <c>launchctl print</c> shows them.</summary>
    private static JobState Job(string label)
    {
        var (_, output, _) = Run("launchctl", ["print", $"system/{label}"]);
        var pid = PidLine().Match(output);
        var exit = LastExitLine().Match(output);
        return new JobState(
            pid.Success ? int.Parse(pid.Groups[1].Value, CultureInfo.InvariantCulture) : null,
            exit.Success ? exit.Groups[1].Value : null);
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

    [GeneratedRegex(@"^\s*pid = (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex PidLine();

    /// <summary>A code a job has exited with; "(never exited)" is no code at all.</summary>
    [GeneratedRegex(@"^\s*last exit code = (-?\d+)", RegexOptions.Multiline)]
    private static partial Regex LastExitLine();

    private sealed record Printed(string Plist, string Destination, string Command);

    private sealed record JobState(int? Pid, string? LastExitCode);
}
