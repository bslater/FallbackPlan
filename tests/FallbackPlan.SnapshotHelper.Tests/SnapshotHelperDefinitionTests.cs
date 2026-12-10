using FallbackPlan.Agent;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper's service definitions (ADR-0072 Amendment 5;
/// FR-SNP-017), in ADR-0033's shape: printed by the agent's
/// <c>install --snapshot-helper</c>, never applied by it. Each runs the helper
/// as root or LocalSystem and names the agent's account as the one it admits:
/// the account the agent's own definition names, root where that names none,
/// and on Windows the agent's virtual account by the security identifier
/// Windows gives it. The systemd unit takes no mount namespace of its own,
/// since the agent reads what the helper mounts (ADR-0072 Amendment 4), and
/// says so; it is hardened by settings that leave the namespace alone. Each
/// runs the helper's own executable, through the agent's host where the helper
/// has none of its own, and names the runtime as the agent's does (ADR-0033
/// Amendments 5 and 6).
/// </summary>
[TestClass]
public sealed class SnapshotHelperDefinitionTests
{
    private const string Helper = "/opt/fallbackplan/FallbackPlan.SnapshotHelper";

    /// <summary>
    /// Every systemd setting that runs a unit in a mount namespace of its own,
    /// or that does where it is set at all (systemd.exec(5)).
    /// </summary>
    private static readonly string[] OwnMountNamespace =
    [
        "PrivateMounts", "PrivateTmp", "PrivateDevices", "PrivateNetwork", "PrivateUsers", "PrivateIPC",
        "ProtectSystem", "ProtectHome", "ProtectKernelTunables", "ProtectKernelModules", "ProtectKernelLogs",
        "ProtectControlGroups", "ProtectHostname", "ProtectClock", "ProtectProc", "ProcSubset",
        "ReadWritePaths", "ReadOnlyPaths", "InaccessiblePaths", "ExecPaths", "NoExecPaths",
        "BindPaths", "BindReadOnlyPaths", "TemporaryFileSystem", "MountAPIVFS", "MountFlags",
        "RootDirectory", "RootImage", "MountImages", "ExtensionImages", "ExtensionDirectories",
        "DynamicUser", "NetworkNamespacePath", "IPCNamespacePath", "LogNamespace",
    ];

    [TestMethod]
    public void TheSystemdUnit_RunsTheHelperAsRoot_AdmittingTheAgentsAccount_AndRestartsItOnFailure()
    {
        var unit = ServiceUnit.SnapshotHelperSystemd(new SnapshotHelperUnitOptions(Helper, "fallbackplan"));
        var lines = Settings(unit);

        Assert.AreEqual($"\"{Helper}\" \"--admit\" \"fallbackplan\"", lines["ExecStart"]);
        Assert.IsFalse(lines.ContainsKey("User"), "no User=: systemd runs it as root");
        Assert.AreEqual("simple", lines["Type"]);
        Assert.AreEqual("on-failure", lines["Restart"]);
        Assert.AreEqual("multi-user.target", lines["WantedBy"]);
        Assert.Contains("Description=FallbackPlan snapshot helper", unit, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheSystemdUnit_SetsNothingThatGivesItAMountNamespaceOfItsOwn_AndSaysWhy()
    {
        var unit = ServiceUnit.SnapshotHelperSystemd(new SnapshotHelperUnitOptions(Helper, "fallbackplan"));

        var setting = Settings(unit).Keys.Intersect(OwnMountNamespace, StringComparer.Ordinal).ToArray();
        Assert.IsEmpty(setting, $"the unit takes a mount namespace of its own: {string.Join(", ", setting)}");

        // Said in the unit, where somebody hardening it further reads it.
        var comment = string.Join(' ', unit.Split('\n').Where(line => line.StartsWith('#')).Select(line => line.TrimStart('#', ' ')));
        Assert.Contains("mount namespace", comment, StringComparison.Ordinal);
        Assert.Contains("ADR-0072 Amendment 4", comment, StringComparison.Ordinal);
        Assert.Contains("PrivateMounts", comment, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheSystemdUnit_IsHardenedBySettingsThatLeaveTheMountNamespaceAlone()
    {
        var lines = Settings(ServiceUnit.SnapshotHelperSystemd(new SnapshotHelperUnitOptions(Helper, "fallbackplan")));

        Assert.AreEqual("yes", lines["NoNewPrivileges"]);

        // Its socket, and nothing on a network.
        Assert.AreEqual("AF_UNIX", lines["RestrictAddressFamilies"]);

        // Mounting and deleting a volume snapshot; reaching, and taking one of,
        // a subvolume another account owns; giving its socket to the account
        // it admits. Each is what the helper fails without.
        Assert.AreEqual("CAP_SYS_ADMIN CAP_DAC_READ_SEARCH CAP_FOWNER CAP_CHOWN", lines["CapabilityBoundingSet"]);

        Assert.AreEqual("yes", lines["RestrictNamespaces"], "it makes no namespace, so it may be refused one");
        Assert.AreEqual("yes", lines["LockPersonality"]);
        Assert.AreEqual("yes", lines["RestrictRealtime"]);
        Assert.AreEqual("yes", lines["RestrictSUIDSGID"]);
        Assert.AreEqual("native", lines["SystemCallArchitectures"]);

        // The runtime's compiler writes the code it runs, which this refuses.
        Assert.IsFalse(lines.ContainsKey("MemoryDenyWriteExecute"));
    }

    [TestMethod]
    public void TheSystemdUnit_WritesAPathsDollarAndPercentAsTheirLiterals_AndNamesTheRuntime()
    {
        var unit = ServiceUnit.SnapshotHelperSystemd(new SnapshotHelperUnitOptions(
            "/opt/fall $back 100%/FallbackPlan.SnapshotHelper", "fallbackplan", RuntimeRoot: "/opt/dot%net"));
        var lines = Settings(unit);

        Assert.AreEqual("\"/opt/fall $$back 100%%/FallbackPlan.SnapshotHelper\" \"--admit\" \"fallbackplan\"", lines["ExecStart"]);
        Assert.AreEqual("\"DOTNET_ROOT=/opt/dot%%net\"", lines["Environment"]);
    }

    [TestMethod]
    public void TheLaunchdJob_RunsTheHelperAsRoot_AdmittingTheAgentsAccount_AndKeepsWhatItWrites()
    {
        var plist = ServiceUnit.SnapshotHelperLaunchd(new SnapshotHelperUnitOptions(Helper, "_fallbackplan", RuntimeRoot: "/usr/local/share/dotnet"));

        Assert.Contains($"<string>{ServiceUnit.SnapshotHelperLabel}</string>", plist, StringComparison.Ordinal);
        Assert.Contains(
            $"""
                <key>ProgramArguments</key>
                <array>
                    <string>{Helper}</string>
                    <string>--admit</string>
                    <string>_fallbackplan</string>
                </array>
            """,
            plist,
            StringComparison.Ordinal);
        Assert.DoesNotContain("UserName", plist, StringComparison.Ordinal);
        Assert.Contains("<key>DOTNET_ROOT</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>KeepAlive</key>", plist, StringComparison.Ordinal);

        // A LaunchDaemon's streams go nowhere unless named, and the helper's log
        // is what it writes there.
        Assert.Contains(
            $"<key>StandardOutPath</key>\n    <string>{ServiceUnit.SnapshotHelperLaunchdLog}</string>", plist, StringComparison.Ordinal);
        Assert.Contains(
            $"<key>StandardErrorPath</key>\n    <string>{ServiceUnit.SnapshotHelperLaunchdLog}</string>", plist, StringComparison.Ordinal);

        // What launchd makes for them is root's alone: 077, in decimal.
        Assert.Contains("<key>Umask</key>\n    <integer>63</integer>", plist, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheWindowsCommands_RunTheHelperAsLocalSystem_AdmittingTheAgentsAccount_AndStartIt()
    {
        var sid = ServiceUnit.VirtualAccountSid("FallbackPlan");
        var commands = ServiceUnit.SnapshotHelperWindows(new SnapshotHelperUnitOptions(
            @"C:\Program Files\FallbackPlan\FallbackPlan.SnapshotHelper.exe", sid)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var name = ServiceUnit.SnapshotHelperServiceName;
        Assert.AreEqual(
            $"sc.exe create {name} binPath= \"\\\"C:\\Program Files\\FallbackPlan\\FallbackPlan.SnapshotHelper.exe\\\" \\\"--admit\\\" \\\"{sid}\\\"\" start= auto obj= \"LocalSystem\"",
            commands[0]);
        Assert.AreEqual($"sc.exe description {name} \"FallbackPlan snapshot helper\"", commands[1]);
        Assert.AreEqual($"sc.exe start {name}", commands[^1]);
        Assert.IsFalse(commands.Any(command => command.StartsWith("icacls", StringComparison.Ordinal)), "LocalSystem needs no grant");
    }

    [TestMethod]
    public void TheVirtualAccountsSid_IsTheOneWindowsGivesTheService()
    {
        // The service's own account, NT SERVICE\<name>, is named by a hash of
        // its name: the installer's well-known one is this.
        Assert.AreEqual(
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", ServiceUnit.VirtualAccountSid("TrustedInstaller"));
        Assert.AreEqual(ServiceUnit.VirtualAccountSid("FALLBACKPLAN"), ServiceUnit.VirtualAccountSid("FallbackPlan"), "Windows names it in upper case");
        Assert.AreNotEqual(ServiceUnit.VirtualAccountSid("FallbackPlan"), ServiceUnit.VirtualAccountSid("Backups"));
    }

    [TestMethod]
    public void TheAccountAdmitted_IsTheOneTheAgentsDefinitionRunsItAs()
    {
        Assert.AreEqual("backup", ServiceUnit.AdmittedAccount("systemd", "backup", "FallbackPlan"));
        Assert.AreEqual("root", ServiceUnit.AdmittedAccount("systemd", account: null, "FallbackPlan"), "the agent's unit runs as root");
        Assert.AreEqual("_backup", ServiceUnit.AdmittedAccount("launchd", "_backup", "com.fallbackplan.agent"));
        Assert.AreEqual("root", ServiceUnit.AdmittedAccount("launchd", account: null, "com.fallbackplan.agent"));
        Assert.AreEqual(@"HOST\backup", ServiceUnit.AdmittedAccount("windows", @"HOST\backup", "FallbackPlan"));
        Assert.AreEqual(
            ServiceUnit.VirtualAccountSid("Backups"), ServiceUnit.AdmittedAccount("windows", account: null, "Backups"),
            "NT SERVICE\\Backups, by the identifier Windows gives it whether or not the agent's service exists yet");
    }

    [TestMethod]
    public void TheHelpersCommand_IsItsApphostBesideTheAgent_ElseTheAgentsHostRunningItsAssembly_ElseNone()
    {
        var beside = Path.Combine("/opt", "fbp");
        var apphost = Path.Combine(beside, "FallbackPlan.SnapshotHelper");
        var assembly = Path.Combine(beside, "FallbackPlan.SnapshotHelper.dll");
        var agentAssembly = Path.Combine(beside, "FallbackPlan.Agent.dll");

        Assert.AreEqual(
            new AgentLaunch(apphost, Assembly: null),
            ServiceUnit.HelperCommand(beside, "/usr/share/dotnet/dotnet", windows: false, _ => true));
        Assert.AreEqual(
            new AgentLaunch(Path.Combine(beside, "FallbackPlan.SnapshotHelper.exe"), Assembly: null),
            ServiceUnit.HelperCommand(beside, @"C:\dotnet\dotnet.exe", windows: true, _ => true));

        // Loaded by the dotnet host, with no apphost beside either assembly.
        Assert.AreEqual(
            new AgentLaunch("/usr/share/dotnet/dotnet", assembly),
            ServiceUnit.HelperCommand(beside, "/usr/share/dotnet/dotnet", windows: false, path => path == assembly || path == agentAssembly));

        // The agent's own apphost runs no assembly but the agent's.
        Assert.IsNull(ServiceUnit.HelperCommand(
            beside, Path.Combine(beside, "FallbackPlan.Agent"), windows: false, path => path == assembly || path == Path.Combine(beside, "FallbackPlan.Agent")));
        Assert.IsNull(ServiceUnit.HelperCommand(beside, "/usr/share/dotnet/dotnet", windows: false, path => path == agentAssembly));
    }

    [TestMethod]
    public async Task InstallForTheSnapshotHelper_PrintsItsDefinitionAlone_AdmittingTheAgentsAccount_AndHowToApplyIt()
    {
        var (code, output, error) = await InstallAsync("--snapshot-helper", "--target", "systemd", "--user", "backup");

        Assert.AreEqual(0, code, error);
        var lines = Settings(output);
        var helper = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "FallbackPlan.SnapshotHelper.exe" : "FallbackPlan.SnapshotHelper");
        Assert.StartsWith($"\"{helper.Replace("\\", "\\\\", StringComparison.Ordinal)}\"", lines["ExecStart"]);
        Assert.EndsWith("\"--admit\" \"backup\"", lines["ExecStart"]);
        Assert.DoesNotContain("\"run\"", output, StringComparison.Ordinal);
        Assert.Contains(
            "# To apply: write it to /etc/systemd/system/fallbackplan-snapshot-helper.service, then "
            + "`sudo systemctl daemon-reload && sudo systemctl enable --now fallbackplan-snapshot-helper`.",
            error,
            StringComparison.Ordinal);

        // It holds nothing setup gives, so nothing is said about setup.
        Assert.DoesNotContain("setup", error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task InstallForTheSnapshotHelper_OnWindows_AdmitsTheAgentsVirtualAccount_ByTheServiceNameGiven()
    {
        var (code, output, error) = await InstallAsync("--snapshot-helper", "--target", "windows", "--name", "Backups");

        Assert.AreEqual(0, code, error);
        Assert.Contains($"\\\"--admit\\\" \\\"{ServiceUnit.VirtualAccountSid("Backups")}\\\"", output, StringComparison.Ordinal);
        Assert.Contains($"sc.exe create {ServiceUnit.SnapshotHelperServiceName} ", output, StringComparison.Ordinal);
        Assert.Contains(@"NT SERVICE\Backups", error, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task InstallForTheSnapshotHelper_ForLaunchd_SaysWhereToWriteTheJobAndHowToLoadIt()
    {
        var (code, output, error) = await InstallAsync("--snapshot-helper", "--target", "launchd");

        Assert.AreEqual(0, code, error);
        Assert.Contains("<string>root</string>", output, StringComparison.Ordinal);
        Assert.Contains(
            $"# To apply: write it to /Library/LaunchDaemons/{ServiceUnit.SnapshotHelperLabel}.plist (owned by root), then "
            + $"`sudo launchctl load /Library/LaunchDaemons/{ServiceUnit.SnapshotHelperLabel}.plist`.",
            error,
            StringComparison.Ordinal);
    }

    /// <summary>A unit's settings by name, the last of each; comments and section headers left out.</summary>
    private static Dictionary<string, string> Settings(string unit)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in unit.Split('\n'))
        {
            var at = line.IndexOf('=', StringComparison.Ordinal);
            if (at > 0 && !line.StartsWith('#'))
            {
                settings[line[..at]] = line[(at + 1)..];
            }
        }

        return settings;
    }

    private static async Task<(int Code, string Output, string Error)> InstallAsync(params string[] words)
    {
        // A state directory and an archives root are named so nothing is made
        // where the machine's defaults are; the helper's definition uses neither.
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await AgentHost.RunAsync(
            ["install", "--archives", "/srv/archives", "--state", "/srv/state", .. words], output, error, CancellationToken.None);
        return (code, output.ToString(), error.ToString());
    }
}
