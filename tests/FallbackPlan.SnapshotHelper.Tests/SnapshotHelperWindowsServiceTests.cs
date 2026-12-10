using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper as the Windows Service Control Manager runs it
/// (ADR-0072 Amendment 5; FR-SNP-017), in ADR-0033 Amendment 1's
/// shape. Registered by the <c>sc.exe</c> commands the agent's <c>install
/// --snapshot-helper</c> prints, run verbatim, it runs as LocalSystem and a
/// live SCM starts it. Its pipe admits the agent's virtual account by the
/// security identifier the commands name, the helper's own account and the
/// administrators, and refuses the network. A take and a release round-trip
/// through the agent's client: the helper, as LocalSystem, takes a shadow
/// copy of the volume holding a folder, which the test reads through as it
/// was, recording it in the key it takes by default (ADR-0072 Amendment 10),
/// and releases it and its record; a release of a name it never took is
/// refused. The
/// SCM's stop is a clean shutdown, exit code 0,
/// and the pipe goes; a second start listens again; and its log reaches the
/// Application event log under the service's name. A helper refused as it
/// starts is a stopped service with its own exit code. And the agent, as its
/// own service and its own virtual account, backs a set that asks up through
/// a shadow copy the helper takes for it, reading beneath the name the helper
/// answers as that account and no administrator (ADR-0072 Amendment 12;
/// FR-SNP-016).
/// </summary>
/// <remarks>
/// <para>
/// CI's Windows runner is elevated, and runs this in the suite's own step. It
/// runs alone: the service's name and the helper's pipe are the machine's own.
/// </para>
/// <para>
/// 2026-12 (ADR-0072 Amendment 9): until the helper's host gave it the VSS
/// mechanism, no mechanism took a shadow copy, and this test held that the
/// take was refused, saying so. It now holds that the take is a shadow copy.
/// </para>
/// </remarks>
[TestClass]
[TestCategory("ServiceManager")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class SnapshotHelperWindowsServiceTests : IDisposable
{
    private const string Elevated = "only an elevated process may register a service with the Service Control Manager";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly List<string> _registered = [];
    private readonly string _scratch = Directory.CreateTempSubdirectory("fbp-helper-scm-").FullName;

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public async Task RegisteredAsInstallPrintsIt_ItsPipeAdmitsTheAgentsAccount_ItAnswers_AndTheScmStopsItCleanly()
    {
        var name = ServiceUnit.SnapshotHelperServiceName;
        Assert.IsFalse(
            ServiceController.GetServices().Any(service => service.ServiceName == name),
            $"a snapshot helper is registered on this machine already, as {name}; this test would replace it");
        var since = DateTime.Now.AddSeconds(-5);

        // Every line as an operator would paste it, the start among them.
        _registered.Add(name);
        foreach (var line in Install().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            RunInShell(line);
        }

        Assert.AreEqual("LocalSystem", StartName(name), "the helper runs as LocalSystem");
        var agent = new SecurityIdentifier(ServiceUnit.VirtualAccountSid("FallbackPlan"));
        var client = new SnapshotHelperClient(SnapshotHelperAddress.Default) { AnswerWithin = Wait };

        using var service = new ServiceController(name);
        for (var start = 1; start <= 2; start++)
        {
            if (start > 1)
            {
                service.Start();
            }

            service.WaitForStatus(ServiceControllerStatus.Running, Wait);
            await UntilAsync(() => PipeExists(SnapshotHelperAddress.Default), $"start {start}: the helper never listened");

            // Who it admits, read from the pipe itself.
            using (var pipe = new NamedPipeClientStream(
                ".", SnapshotHelperAddress.Default, PipeAccessRights.ReadWrite, PipeOptions.None,
                TokenImpersonationLevel.Identification, HandleInheritability.None))
            {
                pipe.Connect((int)Wait.TotalMilliseconds);
                var rules = pipe.GetAccessControl()
                    .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<PipeAccessRule>()
                    .ToList();
                CollectionAssert.AreEquivalent(
                    new IdentityReference[]
                    {
                        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                        agent,
                        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    },
                    rules.Where(rule => rule.AccessControlType == AccessControlType.Allow).Select(rule => rule.IdentityReference).ToList(),
                    $"start {start}: its own account, the agent's by the identifier the commands name, and the administrators");
                Assert.IsTrue(
                    rules.Any(rule => rule.AccessControlType == AccessControlType.Deny
                        && rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null))),
                    $"start {start}: and nobody over the network");
            }

            // Through the agent's client: a shadow copy, taken by the
            // service's own account and read by this process.
            var file = Path.Combine(_scratch, $"start-{start}.txt");
            File.WriteAllText(file, "as it was");
            var take = await client.AskAsync(new HelperMessage.Take(_scratch), CancellationToken.None);
            Assert.IsInstanceOfType<HelperMessage.Taken>(take, out var taken, $"start {start}: {take}");
            File.WriteAllText(file, "as it is now");
            Assert.AreEqual("as it was", VssVolume.ReadThrough(file, taken.Root, taken.Base), $"start {start}");
            Assert.IsTrue(
                TestRecordKeys.Read(ShadowCopyRecordKey.Default).ContainsKey(taken.Name),
                $"start {start}: recorded in the key the helper takes by default, which LocalSystem made the administrators'");
            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None),
                $"start {start}");
            Assert.IsFalse(Directory.Exists(taken.Root), $"start {start}: the shadow copy's root is still there once released");
            Assert.IsFalse(TestRecordKeys.Read(ShadowCopyRecordKey.Default).ContainsKey(taken.Name), $"start {start}: its record went with it");
            Assert.IsInstanceOfType<HelperMessage.Refused>(
                await client.AskAsync(new HelperMessage.Release("fallbackplan-never-taken"), CancellationToken.None));

            service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
            Assert.AreEqual(0, Win32ExitCode(name), $"start {start}: the SCM's stop is a clean shutdown");
            await UntilAsync(() => !PipeExists(SnapshotHelperAddress.Default), $"start {start}: the pipe outlived the service");
        }

        Assert.IsTrue(Logged(name, 4200, since), "its start reached the event log");
        Assert.IsTrue(Logged(name, 4201, since), "its stop reached the event log");
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    [VssCondition]
    public async Task TheAgentAsItsOwnVirtualAccount_BacksUpASetThatAsks_ThroughAShadowCopyTheHelperTakes()
    {
        Assert.IsFalse(
            ServiceController.GetServices().Any(service => service.ServiceName == ServiceUnit.SnapshotHelperServiceName),
            $"a snapshot helper is registered on this machine already, as {ServiceUnit.SnapshotHelperServiceName}; this test would replace it");
        var agentName = "FallbackPlanTest" + Guid.NewGuid().ToString("N")[..12];
        var folder = VssVolume.NewFolder();
        try
        {
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "a file the agent's account may read");
            var state = Path.Combine(_scratch, "state");
            var archives = Path.Combine(_scratch, "archives");
            await ServiceRig.InstallAsync(state, archives, folder, asks: true);

            // The agent as install prints it: its own virtual account, granted
            // the state directory and the archives root.
            _registered.Add(agentName);
            var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent.exe");
            foreach (var line in ServiceUnit.Windows(new ServiceUnitOptions(
                apphost, archives, state, Account: null, agentName,
                LaunchdLabel: "org.fallbackplan.test", RemoteInterface: null, RemotePort: null)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                RunInShell(line);
            }

            Assert.AreEqual($"NT SERVICE\\{agentName}", StartName(agentName), "the agent runs as its own account");

            // What a person backing a folder up grants the service's account,
            // which exists once the service does.
            RunInShell($"icacls \"{folder}\" /grant \"NT SERVICE\\{agentName}:(OI)(CI)RX\"");

            // The helper as install prints it for that agent, admitting its account.
            _registered.Add(ServiceUnit.SnapshotHelperServiceName);
            foreach (var line in Install(agentName).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                RunInShell(line);
            }

            using (var helper = new ServiceController(ServiceUnit.SnapshotHelperServiceName))
            {
                helper.WaitForStatus(ServiceControllerStatus.Running, Wait);
            }

            await UntilAsync(() => PipeExists(SnapshotHelperAddress.Default), "the helper never listened");
            using (var agent = new ServiceController(agentName))
            {
                agent.WaitForStatus(ServiceControllerStatus.Running, Wait);
            }

            await UntilAsync(() => LocalEndpoint.Exists(state), "the agent never listened");

            // An administrator asks the agent for a backup, as the console would.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await using var client = await LocalServiceClient.ConnectAsync(state, "virtual-account-test", timeout.Token);
            Assert.IsInstanceOfType<SessionResult>(
                await client.ExecuteAsync(new LoginCommand(ServiceRig.Owner, ServiceRig.Password), timeout.Token), out _);
            Assert.IsInstanceOfType<JobAcceptedResult>(
                await client.ExecuteAsync(new RunBackupCommand("docs", Full: false), timeout.Token), out var accepted);
            JobDescriptor? job = null;
            while (job is null || !JobStateStore.HasSettled(job.State))
            {
                await Task.Delay(200, timeout.Token);
                Assert.IsInstanceOfType<JobsResult>(
                    await client.ExecuteAsync(new ListJobsCommand(ActiveOnly: false), timeout.Token), out var jobs);
                job = jobs.Jobs.SingleOrDefault(row => row.Id == accepted.JobId);
            }

            Assert.AreEqual(Domain.Jobs.JobState.Complete, job.State, job.Detail);
            Assert.IsInstanceOfType<SnapshotsResult>(
                await client.ExecuteAsync(new ListSnapshotsCommand(), timeout.Token), out var listed);
            var snapshot = Assert.ContainsSingle(listed.Snapshots);
            Assert.AreEqual(
                (byte)ConsistencyMethod.Vss,
                snapshot.ConsistencyMethod,
                $"read through a shadow copy as the agent's own account, not live: {job.Detail}");
            Assert.AreEqual(1, snapshot.Files);

            // The job is settled when its snapshot is published, and the
            // release follows it.
            await UntilAsync(
                () => TestRecordKeys.Read(ShadowCopyRecordKey.Default).Count == 0,
                "the shadow copy was not released once the backup ended, nor its record with it");
        }
        finally
        {
            StopAll();
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [PrivilegedPlatformCondition(TestPlatforms.Windows, Elevated)]
    public void AHelperRefusedAsItStarts_IsAFailureTheScmRecords_WithItsExitCode()
    {
        // Its own service name: it never listens, so it takes nothing of the machine's.
        var name = "FallbackPlanTest" + Guid.NewGuid().ToString("N")[..12];
        _registered.Add(name);
        var helper = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.SnapshotHelper.exe");
        RunScExe("create", name, "binPath=", $"\"{helper}\" \"--admit\" \"no-such-account-fbp-4242\"", "start=", "demand");

        using var service = new ServiceController(name);
        try
        {
            service.Start();
        }
        catch (InvalidOperationException)
        {
            // Stopped before the start was answered; the status below says how.
        }

        service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
        Assert.AreEqual(2, Win32ExitCode(name), "the SCM records the helper's own exit code, not a clean stop");
    }

    public void Dispose()
    {
        StopAll();
        foreach (var name in _registered)
        {
            _ = Run("sc.exe", "delete", name);
        }

        // A service marked for deletion is listed until the SCM lets go of
        // it, and the next test asks that the helper's name is not.
        var deadline = DateTime.UtcNow + Wait;
        while (ServiceController.GetServices().Any(service => _registered.Contains(service.ServiceName)) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(200);
        }

        Directory.Delete(_scratch, recursive: true);
    }

    /// <summary>Stops every service the test registered, so that what they hold of the scratch folder is let go.</summary>
    private void StopAll()
    {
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
        }
    }

    /// <summary>The commands the agent's install prints for the helper, for this machine.</summary>
    /// <param name="agentName">The agent's service name, where it is not the default.</param>
    private string Install(string? agentName = null)
    {
        var apphost = Path.Combine(AppContext.BaseDirectory, "FallbackPlan.Agent.exe");
        Assert.IsTrue(File.Exists(apphost), $"the agent apphost is not in the test output directory: {apphost}");
        string[] name = agentName is null ? [] : ["--name", agentName];
        var (exitCode, output) = Run(
            apphost,
            [
                "install", "--snapshot-helper", "--target", "windows",
                "--archives", Path.Combine(_scratch, "archives"), "--state", Path.Combine(_scratch, "state"), .. name,
            ]);
        Assert.AreEqual(0, exitCode, $"install failed: {output}");
        return string.Join('\n', output.Split('\n').Where(line => line.StartsWith("sc.exe", StringComparison.Ordinal)));
    }

    private static bool PipeExists(string name) => Directory.EnumerateFiles(@"\\.\pipe\", name).Any();

    /// <summary>Whether the Application event log holds an event of this id from this source since then.</summary>
    private static bool Logged(string source, long eventId, DateTime since)
    {
        using var log = new EventLog("Application");
        var entries = log.Entries;
        for (var index = entries.Count - 1; index >= 0; index--)
        {
            var entry = entries[index];
            if (entry.TimeGenerated < since)
            {
                return false;
            }

            if (entry.Source == source && entry.InstanceId == eventId)
            {
                return true;
            }
        }

        return false;
    }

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

    private static void RunScExe(params string[] arguments)
    {
        var (exitCode, output) = Run("sc.exe", arguments);
        Assert.AreEqual(0, exitCode, $"sc.exe {string.Join(' ', arguments)} failed: {output}");
    }

    /// <summary>The account the SCM runs a service as, as <c>sc.exe qc</c> shows it.</summary>
    private static string StartName(string name)
    {
        var (_, output) = Run("sc.exe", "qc", name);
        var line = output.Split('\n').FirstOrDefault(text => text.Contains("SERVICE_START_NAME", StringComparison.Ordinal));
        Assert.IsNotNull(line, $"sc.exe qc {name} showed no account: {output}");
        return line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    }

    /// <summary>The Win32 exit code the SCM holds for a stopped service, as <c>sc.exe query</c> shows it.</summary>
    private static int Win32ExitCode(string name)
    {
        var (_, output) = Run("sc.exe", "query", name);
        var line = output.Split('\n').FirstOrDefault(text => text.Contains("WIN32_EXIT_CODE", StringComparison.Ordinal));
        Assert.IsNotNull(line, $"sc.exe query {name} showed no exit code: {output}");
        var value = line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim().Split(' ')[0];
        return int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    private static (int ExitCode, string Output) Run(string fileName, params string[] arguments)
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
