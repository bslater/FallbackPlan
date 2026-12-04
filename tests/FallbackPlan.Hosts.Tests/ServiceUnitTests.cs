using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The service-manager definitions the <c>install</c> verb generates (ADR-0033).
/// Pure text with no platform calls, so each target is checked on any host — the
/// point being that what an operator would apply names the right executable, the
/// right <c>--archives</c>/<c>--state</c>, a restart policy, and the account the
/// keystore unlock is scoped to. On Windows a service named no account runs as
/// its own virtual account, which needs no password, and the commands grant it
/// the state directory and the archives root (ADR-0033 Amendment 3; FR-SVC-008).
/// A systemd unit and a launchd job given the root of the runtime the agent runs
/// on tell the agent where it is (ADR-0033 Amendment 5). Each runs the agent
/// itself, never merely the host that loaded it: its apphost where one sits
/// beside it, else that host running the agent's assembly (ADR-0033 Amendment 6).
/// </summary>
[TestClass]
public sealed class ServiceUnitTests
{
    private static ServiceUnitOptions Options(
        string? account = "fbp", string? remoteInterface = null, string? remotePort = null) =>
        new(
            "/opt/fallbackplan/fallbackplan-agent",
            "/srv/repo",
            "/var/lib/fallbackplan",
            account,
            "FallbackPlan",
            "com.fallbackplan.agent",
            remoteInterface,
            remotePort);

    [TestMethod]
    public void Systemd_NamesTheExecCommandRestartPolicyAndBootTarget()
    {
        var unit = ServiceUnit.Systemd(Options());

        Assert.Contains("Type=simple", unit, StringComparison.Ordinal);
        Assert.Contains("ExecStart=", unit, StringComparison.Ordinal);
        Assert.Contains("/opt/fallbackplan/fallbackplan-agent", unit, StringComparison.Ordinal);
        Assert.Contains("--archives", unit, StringComparison.Ordinal);
        Assert.Contains("/srv/repo", unit, StringComparison.Ordinal);
        Assert.Contains("--state", unit, StringComparison.Ordinal);
        Assert.Contains("/var/lib/fallbackplan", unit, StringComparison.Ordinal);
        Assert.Contains("User=fbp", unit, StringComparison.Ordinal);
        Assert.Contains("Restart=on-failure", unit, StringComparison.Ordinal);
        Assert.Contains("WantedBy=multi-user.target", unit, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Systemd_APathHoldingADollarOrAPercent_IsWrittenAsItsLiteral()
    {
        // systemd expands $NAME, ${NAME} and its %-specifiers in a command
        // line, inside quotes as much as out, so a path holding either ran the
        // agent on another directory. $$ and %% are their literals.
        var unit = ServiceUnit.Systemd(Options() with { StateDirectory = "/var/lib/fbp $HOME ${USER} 100%h" });

        var execStart = unit.Split('\n').Single(line => line.StartsWith("ExecStart=", StringComparison.Ordinal));
        Assert.Contains("\"/var/lib/fbp $$HOME $${USER} 100%%h\"", execStart, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Systemd_WithoutAnAccount_OmitsTheUserLine()
    {
        var unit = ServiceUnit.Systemd(Options(account: null));

        Assert.DoesNotContain("User=", unit, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Systemd_WithARemoteBinding_CarriesTheRemoteFlags()
    {
        var unit = ServiceUnit.Systemd(Options(remoteInterface: "0.0.0.0", remotePort: "9000"));

        Assert.Contains("--remote-interface", unit, StringComparison.Ordinal);
        Assert.Contains("0.0.0.0", unit, StringComparison.Ordinal);
        Assert.Contains("--remote-port", unit, StringComparison.Ordinal);
        Assert.Contains("9000", unit, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Launchd_HasTheLabelProgramArgumentsAndBootKeys()
    {
        var plist = ServiceUnit.Launchd(Options());

        Assert.Contains("<key>Label</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>com.fallbackplan.agent</string>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>ProgramArguments</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>--archives</string>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>/srv/repo</string>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>KeepAlive</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>UserName</key>", plist, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Systemd_WithARuntimeRoot_TellsTheAgentWhereItsRuntimeIs()
    {
        // A service starts with almost none of the environment its operator
        // had, so an agent whose runtime is not where the apphost looks unaided
        // is told where it is; systemd expands % specifiers here too.
        var unit = ServiceUnit.Systemd(Options() with { RuntimeRoot = "/opt/dotnet 10% \"x\"" });

        Assert.Contains("\nEnvironment=\"DOTNET_ROOT=/opt/dotnet 10%% \\\"x\\\"\"\n", unit, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Launchd_WithARuntimeRoot_TellsTheAgentWhereItsRuntimeIs()
    {
        var plist = ServiceUnit.Launchd(Options() with { RuntimeRoot = "/Users/me/.dotnet & co" });

        Assert.Contains(
            "    <key>EnvironmentVariables</key>\n    <dict>\n        <key>DOTNET_ROOT</key>\n"
                + "        <string>/Users/me/.dotnet &amp; co</string>\n    </dict>\n",
            plist,
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void WithoutARuntimeRoot_NoDefinitionSetsAnEnvironment()
    {
        Assert.DoesNotContain("Environment=", ServiceUnit.Systemd(Options()), StringComparison.Ordinal);
        Assert.DoesNotContain("EnvironmentVariables", ServiceUnit.Launchd(Options()), StringComparison.Ordinal);
    }

    [TestMethod]
    public void WithTheAgentsAssembly_EveryDefinitionRunsItThroughTheHostNamed()
    {
        var options = Options() with
        {
            ExecutablePath = "/usr/share/dotnet/dotnet",
            AgentAssembly = "/opt/fbp/FallbackPlan.Agent.dll",
        };

        Assert.Contains(
            "ExecStart=\"/usr/share/dotnet/dotnet\" \"/opt/fbp/FallbackPlan.Agent.dll\" \"run\"",
            ServiceUnit.Systemd(options),
            StringComparison.Ordinal);
        Assert.Contains(
            "<string>/usr/share/dotnet/dotnet</string>\n        <string>/opt/fbp/FallbackPlan.Agent.dll</string>\n"
                + "        <string>run</string>",
            ServiceUnit.Launchd(options),
            StringComparison.Ordinal);
        Assert.Contains(
            "binPath= \"\\\"/usr/share/dotnet/dotnet\\\" \\\"/opt/fbp/FallbackPlan.Agent.dll\\\" \\\"run\\\"",
            ServiceUnit.Windows(options),
            StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheAgentsCommand_IsItsApphost_WhereOneSitsBesideIt_WhateverHostLoadedIt()
    {
        var apphost = Path.Combine("/opt/fbp", "FallbackPlan.Agent");

        var launch = ServiceUnit.AgentCommand(
            "/opt/fbp", "FallbackPlan.Agent", "/usr/share/dotnet/dotnet", windows: false, path => path == apphost);

        Assert.AreEqual(new AgentLaunch(apphost, Assembly: null), launch);
    }

    [TestMethod]
    public void TheAgentsCommand_OnWindows_IsItsExe()
    {
        var apphost = Path.Combine("C:\\fbp", "FallbackPlan.Agent.exe");

        var launch = ServiceUnit.AgentCommand(
            "C:\\fbp", "FallbackPlan.Agent", "C:\\Program Files\\dotnet\\dotnet.exe", windows: true, path => path == apphost);

        Assert.AreEqual(new AgentLaunch(apphost, Assembly: null), launch);
    }

    [TestMethod]
    public void TheAgentsCommand_WithoutAnApphost_IsTheHostThatLoadedIt_RunningTheAgentsAssembly()
    {
        var assembly = Path.Combine("/opt/fbp", "FallbackPlan.Agent.dll");

        var launch = ServiceUnit.AgentCommand(
            "/opt/fbp", "FallbackPlan.Agent", "/usr/share/dotnet/dotnet", windows: false, path => path == assembly);

        Assert.AreEqual(new AgentLaunch("/usr/share/dotnet/dotnet", assembly), launch);
    }

    [TestMethod]
    public void TheAgentsCommand_WithNeitherBesideIt_IsTheProcessItself_AsASingleFileAgentIs()
    {
        var launch = ServiceUnit.AgentCommand(
            "/opt/fbp", "FallbackPlan.Agent", "/opt/fbp/fallbackplan-agent", windows: false, _ => false);

        Assert.AreEqual(new AgentLaunch("/opt/fbp/fallbackplan-agent", Assembly: null), launch);
    }

    [TestMethod]
    public void Windows_CreatesAnAutoStartServiceWithAQuotedBinPath()
    {
        var commands = ServiceUnit.Windows(Options(account: null));

        Assert.Contains("sc.exe create FallbackPlan", commands, StringComparison.Ordinal);
        Assert.Contains("start= auto", commands, StringComparison.Ordinal);
        // The exe path and each argument are quoted inside the single binPath
        // value, so a space in the path survives sc.exe's own parsing.
        Assert.Contains("binPath= \"\\\"/opt/fallbackplan/fallbackplan-agent\\\"", commands, StringComparison.Ordinal);
        Assert.Contains("sc.exe start FallbackPlan", commands, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Windows_WithoutAnAccount_RunsAsTheServicesOwnVirtualAccount_GrantedItsDirectoriesBeforeItStarts()
    {
        var commands = ServiceUnit.Windows(Options(account: null)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var create = Array.FindIndex(commands, line => line.StartsWith("sc.exe create FallbackPlan ", StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, create, "the service is created");
        Assert.EndsWith(" obj= \"NT SERVICE\\FallbackPlan\"", commands[create], "as its own account, which has no password");

        var state = Array.IndexOf(commands, "icacls \"/var/lib/fallbackplan\" /grant \"NT SERVICE\\FallbackPlan:(OI)(CI)M\"");
        var archives = Array.IndexOf(commands, "icacls \"/srv/repo\" /grant \"NT SERVICE\\FallbackPlan:(OI)(CI)M\"");
        var start = Array.IndexOf(commands, "sc.exe start FallbackPlan");
        Assert.IsGreaterThan(create, state, "the state directory is granted once the account exists");
        Assert.IsGreaterThan(create, archives, "and the archives root");
        Assert.IsGreaterThan(Math.Max(state, archives), start, "both before the service starts");
    }

    [TestMethod]
    public void Windows_WithAnAccount_SetsObj_AndGrantsThatAccountItsDirectories()
    {
        var commands = ServiceUnit.Windows(Options(account: ".\\fbpsvc"));

        Assert.Contains("obj= \".\\fbpsvc\"", commands, StringComparison.Ordinal);
        Assert.Contains("icacls \"/var/lib/fallbackplan\" /grant \".\\fbpsvc:(OI)(CI)M\"", commands, StringComparison.Ordinal);
        Assert.Contains("icacls \"/srv/repo\" /grant \".\\fbpsvc:(OI)(CI)M\"", commands, StringComparison.Ordinal);
    }
}
