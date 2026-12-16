using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent as the Windows Service Control Manager runs it (ADR-0033
/// Amendment 1; FR-SVC-008, FR-SVC-002). Registered by the <c>sc.exe</c>
/// commands <c>install</c> prints, run verbatim, a live SCM starts it and it
/// listens. The SCM's stop is a clean shutdown, exit code 0, and the writer
/// lock and the pipe are free for the next start. An agent that ends on its
/// own with an error is a failure the SCM records with the agent's exit code,
/// where it was recorded as a clean stop: one refused as it starts, and a
/// second service refused the writer role another holds. And an agent started
/// headless by anything but the SCM, as a scheduled task or a remote shell
/// starts one, runs its verb as it would at a console (ADR-0033 Amendment 2).
/// A service running as another account is reached by an elevated client, and
/// its pipe admits the service's account and the administrators and no one
/// else (ADR-0222; FR-SVC-003).
/// </summary>
/// <remarks>
/// The services run as LocalSystem, the generated registration's default
/// account, which is not the test's. Most of these tests watch the pipe's
/// name appear and go; the one that connects does so as the elevated
/// administrator the test runs as.
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
[SupportedOSPlatform("windows")]
public sealed class AgentWindowsServiceTests : IDisposable
{
    private const string Elevated = "only an elevated process may register a service with the Service Control Manager";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly HostHarness _harness = new();
    private readonly List<string> _registered = [];
    private readonly List<string> _scheduled = [];

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public async Task RegisteredAsInstallPrintsIt_TheScmStartsItListening_StopsItCleanly_AndStartsItAgain()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        var name = NewServiceName();
        var printed = ServiceUnit.Windows(new ServiceUnitOptions(
            Apphost(), _harness.ArchivesRoot, _harness.StateDirectory, Account: null, name,
            LaunchdLabel: "org.fallbackplan.test", RemoteInterface: null, RemotePort: null));

        // Every line as an operator would paste it, the start among them.
        _registered.Add(name);
        foreach (var line in printed.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            RunInShell(line);
        }

        // Its own virtual account, which needs no password, granted the state
        // directory and the archives root by the printed commands (ADR-0033
        // Amendment 3).
        Assert.AreEqual($"NT SERVICE\\{name}", StartName(name), "the service runs as its own account");

        using var service = new ServiceController(name);
        for (var start = 1; start <= 2; start++)
        {
            if (start > 1)
            {
                service.Start();
            }

            service.WaitForStatus(ServiceControllerStatus.Running, Wait);
            await UntilAsync(
                () => LocalEndpoint.Exists(_harness.StateDirectory), $"start {start}: the service never listened");

            // And an administrator reaches it (ADR-0222).
            using (var timeout = new CancellationTokenSource(Wait))
            {
                await using var client = await LocalServiceClient.ConnectAsync(
                    _harness.StateDirectory, "windows-service-test", timeout.Token);
                Assert.IsInstanceOfType<Api.ServiceDescriptionResult>(
                    await client.ExecuteAsync(new Api.DescribeServiceCommand(), timeout.Token));
            }

            service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
            Assert.AreEqual(0, Win32ExitCode(name), $"start {start}: the SCM's stop is a clean shutdown");

            // The listener goes as the agent unwinds, before the service says
            // it has stopped, and the writer lock with it: a second start that
            // listens is one that took the lock the first gave back.
            await UntilAsync(
                () => !LocalEndpoint.Exists(_harness.StateDirectory), $"start {start}: the pipe outlived the service");
        }
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public void AnAgentThatEndsOnItsOwnWithAnError_IsAFailureTheScmRecords_WithTheAgentsExitCode()
    {
        // A run that refuses as it starts: a log level nobody recognises is
        // refused with exit code 1 before anything else is opened (ADR-0043 §6).
        var name = NewServiceName();
        _registered.Add(name);
        RunScExe(
            "create", name,
            "binPath=", Quoted(Apphost(), "run", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory,
                "--log-level", "no-such-level"),
            "start=", "demand");

        using var service = new ServiceController(name);
        StartAndWaitForStopped(service);

        Assert.AreEqual(1, Win32ExitCode(name), "the SCM records the agent's own exit code, not a clean stop");
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public async Task ASecondServiceOnAStateDirectoryAnotherHolds_IsAFailureTheScmRecords_AndTheFirstRunsOn()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");
        var command = Quoted(Apphost(), "run", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory);

        var holder = NewServiceName();
        _registered.Add(holder);
        RunScExe("create", holder, "binPath=", command, "start=", "demand");
        using var first = new ServiceController(holder);
        first.Start();
        first.WaitForStatus(ServiceControllerStatus.Running, Wait);
        await UntilAsync(() => LocalEndpoint.Exists(_harness.StateDirectory), "the first service never listened");

        // The second is refused the writer role once its runtime starts, after
        // the start has been reported, and exits 1 (FR-SVC-002).
        var refused = NewServiceName();
        _registered.Add(refused);
        RunScExe("create", refused, "binPath=", command, "start=", "demand");
        using var second = new ServiceController(refused);
        StartAndWaitForStopped(second);

        Assert.AreEqual(1, Win32ExitCode(refused), "the SCM records the refused agent's exit code, not a clean stop");
        first.Refresh();
        Assert.AreEqual(ServiceControllerStatus.Running, first.Status, "the service holding the writer role runs on");
        Assert.IsTrue(LocalEndpoint.Exists(_harness.StateDirectory), "and still listens");
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public async Task StartedHeadlessByAScheduledTask_NotByTheScm_AVerbRunsAsAtAConsole()
    {
        // A scheduled task runs as LocalSystem in session 0, whose window
        // station is no more interactive than a service's, as a remote shell's
        // is not either. Its parent is the task scheduler, not the SCM.
        var work = Directory.CreateDirectory(Path.Combine(_harness.WorkPath, "headless")).FullName;
        var printed = Path.Combine(work, "printed.txt");
        var exitCode = Path.Combine(work, "exit-code.txt");
        var script = Path.Combine(work, "install.cmd");
        await File.WriteAllTextAsync(script, string.Join("\r\n",
            $"@\"{Apphost()}\" install --archives \"{_harness.ArchivesRoot}\" --state \"{_harness.StateDirectory}\" > \"{printed}\" 2>&1",
            $"@> \"{exitCode}\" echo %ERRORLEVEL%",
            string.Empty));

        var task = NewServiceName();
        _scheduled.Add(task);
        RunScheduler("/create", "/tn", task, "/tr", $"\"{script}\"", "/sc", "once", "/st", "23:59", "/ru", "SYSTEM", "/f");
        RunScheduler("/run", "/tn", task);
        var code = string.Empty;
        await UntilAsync(
            () => (code = ReadOnceWritten(exitCode)).Length > 0, "the scheduled task never finished its verb");

        var output = await File.ReadAllTextAsync(printed);
        Assert.Contains("sc.exe create", output, StringComparison.Ordinal, $"install printed no registration: {output}");
        Assert.AreEqual("0", code.Trim(), output);
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public async Task AServiceRunningAsAnotherAccount_AnElevatedClientReachesIt_AndItsPipeAdmitsNoOneElse()
    {
        await _harness.CreateRepositoryAsync();
        _harness.WriteSourceFile("notes.txt", "hello");
        _harness.WriteConfiguration("every 1h");

        // LocalSystem, not the administrator this test runs as.
        var name = NewServiceName();
        _registered.Add(name);
        RunScExe(
            "create", name,
            "binPath=", Quoted(Apphost(), "run", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory),
            "start=", "demand");
        using var service = new ServiceController(name);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, Wait);
        await UntilAsync(() => LocalEndpoint.Exists(_harness.StateDirectory), "the service never listened");

        using var timeout = new CancellationTokenSource(Wait);
        await using (var client = await LocalServiceClient.ConnectAsync(
            _harness.StateDirectory, "windows-service-test", timeout.Token))
        {
            Assert.IsInstanceOfType<Api.ServiceDescriptionResult>(
                await client.ExecuteAsync(new Api.DescribeServiceCommand(), timeout.Token));
        }

        // Who else it admits, read from the pipe itself.
        using var pipe = new NamedPipeClientStream(
            ".", LocalEndpoint.AddressFor(_harness.StateDirectory), PipeAccessRights.ReadWrite,
            PipeOptions.None, TokenImpersonationLevel.None, HandleInheritability.None);
        pipe.Connect((int)Wait.TotalMilliseconds);
        var rules = pipe.GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();
        var allowed = rules.Where(rule => rule.AccessControlType == AccessControlType.Allow)
            .Select(rule => rule.IdentityReference)
            .ToList();
        CollectionAssert.AreEquivalent(
            new IdentityReference[]
            {
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            },
            allowed,
            "the service's own account and the administrators, and no one else");
        Assert.IsTrue(
            rules.Any(rule => rule.AccessControlType == AccessControlType.Deny
                && rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null))),
            "and nobody over the network");
    }

    public void Dispose()
    {
        foreach (var task in _scheduled)
        {
            _ = Run("schtasks.exe", ["/delete", "/tn", task, "/f"]);
        }

        foreach (var name in _registered)
        {
            try
            {
                using var service = new ServiceController(name);
                if (service.Status != ServiceControllerStatus.Stopped)
                {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ServiceProcess.TimeoutException)
            {
                // Never registered, or already gone: nothing to stop.
            }

            _ = Run("sc.exe", ["delete", name]);
        }

        _harness.Dispose();
    }

    /// <summary>
    /// Starts a service expected to end on its own, and waits for it to stop.
    /// One that ends quickly enough may have stopped before the SCM answers
    /// the start, which the SCM may then report as the start's failure.
    /// </summary>
    private static void StartAndWaitForStopped(ServiceController service)
    {
        try
        {
            service.Start();
        }
        catch (InvalidOperationException)
        {
            // Stopped before the start was answered; the status below says how.
        }

        service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
    }

    /// <summary>A service name no other test or run shares.</summary>
    private static string NewServiceName() => "FallbackPlanTest" + Guid.NewGuid().ToString("N")[..12];

    private static string Apphost()
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent.exe");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        return apphost;
    }

    /// <summary>A command line of quoted words, as a service's image path holds one.</summary>
    private static string Quoted(params string[] words) => string.Join(' ', words.Select(word => $"\"{word}\""));

    /// <summary>Runs one printed line through the shell an operator would paste it into.</summary>
    private static void RunInShell(string line)
    {
        var info = new ProcessStartInfo("cmd.exe")
        {
            // /s keeps the line exactly as printed between the outer quotes.
            Arguments = $"/d /s /c \"{line}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var (exitCode, output) = Run(info);
        Assert.AreEqual(0, exitCode, $"`{line}` failed: {output}");
    }

    private static void RunScheduler(params string[] arguments)
    {
        var (exitCode, output) = Run("schtasks.exe", arguments);
        Assert.AreEqual(0, exitCode, $"schtasks.exe {string.Join(' ', arguments)} failed: {output}");
    }

    private static void RunScExe(params string[] arguments)
    {
        var (exitCode, output) = Run("sc.exe", arguments);
        Assert.AreEqual(0, exitCode, $"sc.exe {string.Join(' ', arguments)} failed: {output}");
    }

    /// <summary>The account the SCM runs a service as, as <c>sc.exe qc</c> shows it.</summary>
    private static string StartName(string name)
    {
        var (_, output) = Run("sc.exe", ["qc", name]);
        var line = output.Split('\n').FirstOrDefault(text => text.Contains("SERVICE_START_NAME", StringComparison.Ordinal));
        Assert.IsNotNull(line, $"sc.exe qc {name} showed no account: {output}");
        return line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    }

    /// <summary>The Win32 exit code the SCM holds for a stopped service, as <c>sc.exe query</c> shows it.</summary>
    private static int Win32ExitCode(string name)
    {
        var (_, output) = Run("sc.exe", ["query", name]);
        var line = output.Split('\n').FirstOrDefault(text => text.Contains("WIN32_EXIT_CODE", StringComparison.Ordinal));
        Assert.IsNotNull(line, $"sc.exe query {name} showed no exit code: {output}");
        var value = line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Split(' ')[0];
        return int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static (int ExitCode, string Output) Run(string fileName, IEnumerable<string> arguments)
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

        return Run(info);
    }

    private static (int ExitCode, string Output) Run(ProcessStartInfo info)
    {
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.IsTrue(process.WaitForExit(Wait), $"{info.FileName} did not finish");
        return (process.ExitCode, output.Result + error.Result);
    }

    /// <summary>
    /// What a file holds once whoever wrote it has let it go, or nothing
    /// while it is missing or still held for writing.
    /// </summary>
    /// <remarks>
    /// cmd keeps its handle on a redirected file a moment after the bytes
    /// land, and a read that shares the file only with other readers is
    /// refused until it lets go.
    /// </remarks>
    private static string ReadOnceWritten(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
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
}
