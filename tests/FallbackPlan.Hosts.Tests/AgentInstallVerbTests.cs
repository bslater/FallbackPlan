using FallbackPlan.Agent;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The service host's <c>install</c> verb (ADR-0033): it prints the definition
/// that would register the agent as a service — to standard output, so it can be
/// redirected to a file — and never touches the system. The apply guidance and
/// the pre-seed reminder go to standard error. A definition for this platform
/// names the shared runtime the agent runs on, which a service would not
/// otherwise find where its operator put it (ADR-0033 Amendment 5; FR-SVC-008).
/// And it names the agent's own executable, not the host that loaded it
/// (ADR-0033 Amendment 6).
/// </summary>
[TestClass]
public sealed class AgentInstallVerbTests
{
    [TestMethod]
    public async Task Install_ForSystemd_PrintsTheUnitAndTheSetupReminder()
    {
        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/var/lib/fallbackplan", "--target", "systemd");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.Contains("[Service]", result.Output, StringComparison.Ordinal);
        Assert.Contains("WantedBy=multi-user.target", result.Output, StringComparison.Ordinal);
        // The reminder to run setup as the service account is guidance, so
        // it is on standard error, not in the redirectable artifact.
        Assert.Contains("setup --archives", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("setup --archives", result.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Install_WithNoTarget_DefaultsToThisPlatform()
    {
        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/var/lib/fallbackplan");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains("WantedBy=multi-user.target", result.Output, StringComparison.Ordinal);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Contains("<plist", result.Output, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("sc.exe create", result.Output, StringComparison.Ordinal);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a Windows service is given no runtime location (ADR-0033 Amendment 5)")]
    public async Task Install_ForThisPlatform_NamesTheSharedRuntimeTheAgentRunsOn()
    {
        // The shared runtime's own library sits at <root>/shared/Microsoft.NETCore.App/<version>/.
        var library = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var root = Path.GetFullPath(Path.Combine(library, "..", "..", ".."));

        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/var/lib/fallbackplan");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.Contains("DOTNET_ROOT", result.Output, StringComparison.Ordinal);
        Assert.Contains(root, result.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Install_ForAnotherPlatform_NamesNoRuntime()
    {
        // This machine's runtime is not the other machine's.
        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/var/lib/fallbackplan",
            "--target", OperatingSystem.IsLinux() ? "launchd" : "systemd");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.DoesNotContain("DOTNET_ROOT", result.Output, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Install_NamesTheAgentsOwnExecutable_NotTheHostThatLoadedIt()
    {
        // In process, the host is the test runner's, as it is the dotnet
        // host's when an operator runs `dotnet FallbackPlan.Agent.dll install`.
        // The agent's apphost sits beside its assembly in this directory.
        var apphost = Path.Combine(
            AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "FallbackPlan.Agent.exe" : "FallbackPlan.Agent");

        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/var/lib/fallbackplan", "--target", "launchd");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.Contains($"<string>{apphost}</string>\n        <string>run</string>", result.Output, StringComparison.Ordinal);
        Assert.Contains($"\"{apphost}\" setup --archives", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Install_ForAnUnknownTarget_IsRefused()
    {
        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync,
            "install", "--archives", "/srv/archives", "--state", "/s", "--target", "plan9");

        Assert.AreEqual(1, result.ExitCode);
        Assert.Contains("unknown --target", result.Error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Install_WithoutTheArchivesFlag_BakesTheDefaultIntoTheDefinition()
    {
        // Path flags stopped being a prerequisite when the paths gained
        // defaults (FR-SVC-016): a definition printed without --archives
        // names the default root explicitly, so the registered service runs
        // on exactly the installation a bare `run` would.
        var result = await HostHarness.RunAsync(
            AgentHost.RunAsync, "install", "--state", "/var/lib/fallbackplan");

        Assert.AreEqual(0, result.ExitCode, result.Error);
        Assert.Contains(FallbackPlan.Api.InstallationDefaults.ArchivesRoot, result.Output, StringComparison.Ordinal);

        // As the verb writes it for this platform: absolutised, which on
        // Windows puts a rooted POSIX path on the current drive.
        Assert.Contains(Path.GetFullPath("/var/lib/fallbackplan"), result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The state directory this verb names is the one the service will use once
    /// it exists — <c>/var/lib/fallbackplan</c> and its like — and the person
    /// running <c>install</c> is by definition the person who has not created it
    /// yet. Composing logging must not turn that into a failure.
    /// </summary>
    /// <remarks>
    /// The unwritable path is contrived rather than borrowed from the platform:
    /// its parent is an ordinary file, so no user can descend into it, root
    /// included. The defect this pins passed every local run precisely because
    /// those run as a user who can create anything, and failed CI on all three
    /// platforms at once.
    /// </remarks>
    [TestMethod]
    public async Task Install_WhenTheStateDirectoryCannotBeCreated_StillPrintsTheUnit()
    {
        var occupied = Path.Combine(Path.GetTempPath(), "fbp-install-" + Guid.NewGuid().ToString("n"));
        await File.WriteAllTextAsync(occupied, "a file has no children");

        try
        {
            var result = await HostHarness.RunAsync(
                AgentHost.RunAsync,
                "install", "--archives", "/srv/archives",
                "--state", Path.Combine(occupied, "state"), "--target", "systemd");

            Assert.AreEqual(0, result.ExitCode, result.Error);
            Assert.Contains("[Service]", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(occupied);
        }
    }

    /// <summary>
    /// "Never touches the system" includes not leaving a log directory behind.
    /// </summary>
    /// <remarks>
    /// Whoever runs this has enough privilege to register a service, and the
    /// state directory belongs to an account that does not exist yet — so a
    /// <c>logs</c> directory created here is one the service is about to be
    /// unable to write. Nothing in the type system stops the verb acquiring a
    /// file sink along with every other verb, so this asserts the absence.
    /// </remarks>
    [TestMethod]
    public async Task Install_WithAWritableStateDirectory_CreatesNothingInIt()
    {
        var state = Path.Combine(Path.GetTempPath(), "fbp-install-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(state);

        try
        {
            var result = await HostHarness.RunAsync(
                AgentHost.RunAsync,
                "install", "--archives", "/srv/archives", "--state", state, "--target", "systemd");

            Assert.AreEqual(0, result.ExitCode, result.Error);
            Assert.IsEmpty(Directory.GetFileSystemEntries(state));
        }
        finally
        {
            Directory.Delete(state, recursive: true);
        }
    }
}
