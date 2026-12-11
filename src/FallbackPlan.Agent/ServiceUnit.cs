using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace FallbackPlan.Agent;

/// <summary>What a generated service definition needs to name (ADR-0033).</summary>
/// <param name="ExecutablePath">The absolute path of the agent executable to run.</param>
/// <param name="ArchivesRoot">The root an older build kept one staging archive per backup set under (<c>--archives</c>, ADR-0034).</param>
/// <param name="StateDirectory">The state directory it holds the writer role for (<c>--state</c>).</param>
/// <param name="Account">
/// The account the service runs as, or null for the platform default: root
/// for systemd and launchd, and on Windows the service's own virtual account,
/// <c>NT SERVICE\&lt;name&gt;</c> (ADR-0033 Amendment 3). The write credential
/// <c>setup</c> stores must be readable by this account (ADR-0042 §5,
/// ADR-0044).
/// </param>
/// <param name="ServiceName">The service's name for systemd and the Windows SCM.</param>
/// <param name="LaunchdLabel">The reverse-DNS label for the launchd job.</param>
/// <param name="RemoteInterface">The interface to bind the remote binding on, or null for off.</param>
/// <param name="RemotePort">The remote-binding port, or null for off.</param>
/// <param name="RuntimeRoot">
/// The root of the shared .NET runtime the agent runs on, which a systemd unit
/// and a launchd job pass to it as <c>DOTNET_ROOT</c>, or null to pass none
/// (ADR-0033 Amendment 5). A service starts with almost none of its operator's
/// environment, so a runtime the apphost found only through that variable is
/// not found under the service manager unless the definition names it.
/// </param>
/// <param name="AgentAssembly">
/// The agent's assembly, when <paramref name="ExecutablePath"/> is the host that
/// loads it rather than the agent's own apphost, or null (ADR-0033 Amendment 6).
/// </param>
public sealed record ServiceUnitOptions(
    string ExecutablePath,
    string ArchivesRoot,
    string StateDirectory,
    string? Account,
    string ServiceName,
    string LaunchdLabel,
    string? RemoteInterface,
    string? RemotePort,
    string? RuntimeRoot = null,
    string? AgentAssembly = null);

/// <summary>The command that starts the agent: an executable, and the agent's assembly when that executable is only its host.</summary>
/// <param name="Executable">The executable to run: the agent's apphost, or the host that loads its assembly.</param>
/// <param name="Assembly">The agent's assembly for <paramref name="Executable"/> to run, or null when it is the agent.</param>
internal sealed record AgentLaunch(string Executable, string? Assembly);

/// <summary>What the snapshot helper's service definition needs to name (ADR-0072 Amendment 5).</summary>
/// <param name="ExecutablePath">The helper's apphost, or the host that loads its assembly.</param>
/// <param name="Admitted">
/// The account the helper admits besides root or the administrators, as its
/// <c>--admit</c> names it: the agent's, as the agent's own definition runs it.
/// </param>
/// <param name="RuntimeRoot">The shared runtime's root, passed as <c>DOTNET_ROOT</c> on systemd and launchd, or null (ADR-0033 Amendment 5).</param>
/// <param name="HelperAssembly">The helper's assembly, when <paramref name="ExecutablePath"/> is the host that loads it, or null (ADR-0033 Amendment 6).</param>
public sealed record SnapshotHelperUnitOptions(
    string ExecutablePath,
    string Admitted,
    string? RuntimeRoot = null,
    string? HelperAssembly = null);

/// <summary>
/// Generates the artifact that registers the agent with an operating system's
/// service manager (ADR-0033): a systemd unit, a launchd job, or the Windows
/// <c>sc.exe</c> commands. These are printed for an operator or an installer to
/// apply — the agent never registers itself, so what would run is inspectable
/// first. The generation is pure text and carries no platform calls, so it is the
/// same on every host and testable on any of them; what it needs of this process,
/// the runtime it runs on, is asked by <see cref="SharedRuntimeRoot"/> beforehand.
/// </summary>
/// <remarks>
/// The snapshot helper's definitions are made here too (ADR-0072 Amendment 5),
/// by the same builders, since the helper may not reference the agent and the
/// account it admits is the one the agent's own definition runs as.
/// </remarks>
public static class ServiceUnit
{
    /// <summary>The snapshot helper's systemd unit's name.</summary>
    public const string SnapshotHelperName = "fallbackplan-snapshot-helper";

    /// <summary>The snapshot helper's Windows service's name, and the source its events are logged under.</summary>
    public const string SnapshotHelperServiceName = "FallbackPlanSnapshotHelper";

    /// <summary>The snapshot helper's launchd label.</summary>
    public const string SnapshotHelperLabel = "com.fallbackplan.snapshot-helper";

    /// <summary>Where launchd keeps what the snapshot helper writes: its log.</summary>
    public const string SnapshotHelperLaunchdLog = "/var/log/fallbackplan-snapshot-helper.log";

    private const string Description = "FallbackPlan backup service";

    private const string HelperDescription = "FallbackPlan snapshot helper";

    private const string HelperAssemblyName = "FallbackPlan.SnapshotHelper";

    private const string AgentAssemblyName = "FallbackPlan.Agent";

    /// <summary>
    /// What the helper's unit sets beyond the agent's: hardening that leaves
    /// the machine's mount namespace alone, and why nothing else is set.
    /// </summary>
    private static readonly string[] HelperHardening =
    [
        "# The helper runs in the machine's own mount namespace. The agent reads",
        "# the volume snapshots it mounts beneath /run, and a namespace of the",
        "# helper's own would show them to nobody (ADR-0072 Amendment 4). So",
        "# nothing here gives it one: no PrivateMounts, PrivateTmp, PrivateDevices,",
        "# ProtectSystem, ProtectHome, ProtectKernel*, ReadOnlyPaths or any other",
        "# setting that does. MemoryDenyWriteExecute is left out too: the runtime",
        "# compiles the code it runs.",
        "NoNewPrivileges=yes",
        "# Mounting and deleting a volume snapshot; reaching, and copying, a",
        "# subvolume another account owns; giving its socket to the account it",
        "# admits.",
        "CapabilityBoundingSet=CAP_SYS_ADMIN CAP_DAC_READ_SEARCH CAP_FOWNER CAP_CHOWN",
        "RestrictAddressFamilies=AF_UNIX",
        "RestrictNamespaces=yes",
        "LockPersonality=yes",
        "RestrictRealtime=yes",
        "RestrictSUIDSGID=yes",
        "SystemCallArchitectures=native",
    ];

    /// <summary>
    /// The command that starts this agent, whatever host loaded it: its apphost
    /// where one sits beside its assembly; else the host that loaded it,
    /// running the agent's assembly; else, with neither beside it, the process
    /// itself, as a single-file agent is (ADR-0033 Amendment 6).
    /// </summary>
    /// <param name="baseDirectory">The directory the agent's assembly was loaded from.</param>
    /// <param name="assemblyName">The agent's assembly name, which its apphost is named after.</param>
    /// <param name="processPath">The executable this process was started from, or null where it cannot say.</param>
    /// <param name="windows">Whether an apphost here carries the <c>.exe</c> extension.</param>
    /// <param name="exists">Whether a file exists.</param>
    /// <returns>The command, or null when nothing can name it.</returns>
    internal static AgentLaunch? AgentCommand(
        string baseDirectory, string assemblyName, string? processPath, bool windows, Func<string, bool> exists)
    {
        var apphost = Path.Combine(baseDirectory, windows ? $"{assemblyName}.exe" : assemblyName);
        if (exists(apphost))
        {
            return new AgentLaunch(apphost, Assembly: null);
        }

        if (processPath is null)
        {
            return null;
        }

        var assembly = Path.Combine(baseDirectory, $"{assemblyName}.dll");
        return exists(assembly) ? new AgentLaunch(processPath, assembly) : new AgentLaunch(processPath, Assembly: null);
    }

    /// <summary>
    /// The command that starts the snapshot helper deployed beside this agent:
    /// its apphost; else, where the agent was loaded by a host because it has
    /// no apphost either, that host running the helper's assembly; else none
    /// (ADR-0072 Amendment 5, by ADR-0033 Amendment 6's rule).
    /// </summary>
    /// <param name="baseDirectory">The directory the agent's assembly was loaded from, beside which the helper is deployed.</param>
    /// <param name="processPath">The executable this process was started from, or null where it cannot say.</param>
    /// <param name="windows">Whether an apphost here carries the <c>.exe</c> extension.</param>
    /// <param name="exists">Whether a file exists.</param>
    /// <returns>The command, or null when no helper is deployed beside the agent.</returns>
    internal static AgentLaunch? HelperCommand(string baseDirectory, string? processPath, bool windows, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var apphost = Path.Combine(baseDirectory, windows ? $"{HelperAssemblyName}.exe" : HelperAssemblyName);
        if (exists(apphost))
        {
            return new AgentLaunch(apphost, Assembly: null);
        }

        // Only a host loads an assembly it is given; the agent's own apphost,
        // or a single-file agent, runs the agent and nothing else.
        var assembly = Path.Combine(baseDirectory, $"{HelperAssemblyName}.dll");
        return AgentCommand(baseDirectory, AgentAssemblyName, processPath, windows, exists) is { Assembly: not null } agent
            && exists(assembly)
                ? new AgentLaunch(agent.Executable, assembly)
                : null;
    }

    /// <summary>
    /// The account the snapshot helper admits, as its <c>--admit</c> names it:
    /// the one the agent's definition for the same target runs as. That is the
    /// account named, or, where none is, root on systemd and launchd, and on
    /// Windows the agent's virtual account by its security identifier, which
    /// Windows derives from the service's name whether or not the service
    /// exists yet (ADR-0033 Amendment 3).
    /// </summary>
    /// <param name="target">systemd, launchd or windows.</param>
    /// <param name="account">The account the agent's definition names, or null.</param>
    /// <param name="serviceName">The agent's service name.</param>
    /// <returns>The account.</returns>
    public static string AdmittedAccount(string target, string? account, string serviceName) =>
        account ?? (target == "windows" ? VirtualAccountSid(serviceName) : "root");

    /// <summary>
    /// The security identifier of a service's virtual account,
    /// <c>NT SERVICE\&lt;name&gt;</c>: <c>S-1-5-80-</c> and the SHA-1 of the
    /// service's name in upper case, as UTF-16, read as five little-endian
    /// 32-bit numbers.
    /// </summary>
    /// <param name="serviceName">The service's name.</param>
    /// <returns>The identifier.</returns>
    public static string VirtualAccountSid(string serviceName)
    {
        ArgumentNullException.ThrowIfNull(serviceName);

        // An identifier Windows defines by this hash, not a secret it protects.
#pragma warning disable CA5350
        var hash = SHA1.HashData(Encoding.Unicode.GetBytes(serviceName.ToUpperInvariant()));
#pragma warning restore CA5350
        var parts = new string[5];
        for (var part = 0; part < parts.Length; part++)
        {
            parts[part] = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(part * 4)).ToString(CultureInfo.InvariantCulture);
        }

        return "S-1-5-80-" + string.Join('-', parts);
    }

    /// <summary>
    /// The root of the shared .NET runtime this process runs on, or null when
    /// the process carries its own runtime, as a self-contained publish does.
    /// </summary>
    /// <returns>The directory that holds <c>shared/Microsoft.NETCore.App</c>, or null.</returns>
    public static string? SharedRuntimeRoot()
    {
        // A shared runtime's own library lies at
        // <root>/shared/Microsoft.NETCore.App/<version>/; a self-contained
        // publish keeps it beside the application instead.
        var library = new DirectoryInfo(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()));
        var framework = library.Parent;
        var shared = framework?.Parent;
        return framework?.Name == "Microsoft.NETCore.App" && shared?.Name == "shared"
            ? shared.Parent?.FullName
            : null;
    }

    /// <summary>Every word of the command line that runs the agent, the executable first.</summary>
    private static IEnumerable<string> CommandWords(ServiceUnitOptions options)
    {
        yield return options.ExecutablePath;
        if (options.AgentAssembly is not null)
        {
            yield return options.AgentAssembly;
        }

        foreach (var argument in RunArguments(options))
        {
            yield return argument;
        }
    }

    /// <summary>Every word of the command line that runs the snapshot helper, the executable first.</summary>
    private static IEnumerable<string> HelperWords(SnapshotHelperUnitOptions options)
    {
        yield return options.ExecutablePath;
        if (options.HelperAssembly is not null)
        {
            yield return options.HelperAssembly;
        }

        yield return "--admit";
        yield return options.Admitted;
    }

    /// <summary>The run arguments common to every target, in order.</summary>
    private static IEnumerable<string> RunArguments(ServiceUnitOptions options)
    {
        yield return "run";
        yield return "--archives";
        yield return options.ArchivesRoot;
        yield return "--state";
        yield return options.StateDirectory;

        if (options.RemoteInterface is not null && options.RemotePort is not null)
        {
            yield return "--remote-interface";
            yield return options.RemoteInterface;
            yield return "--remote-port";
            yield return options.RemotePort;
        }
    }

    /// <summary>A systemd service unit (Linux).</summary>
    public static string Systemd(ServiceUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SystemdUnit(
            Description,
            ["After=network-online.target", "Wants=network-online.target"],
            CommandWords(options),
            options.RuntimeRoot,
            options.Account,
            serviceLines: []);
    }

    /// <summary>
    /// The snapshot helper's systemd unit: root, admitting the agent's account,
    /// in the machine's own mount namespace (ADR-0072 Amendments 4 and 5).
    /// </summary>
    public static string SnapshotHelperSystemd(SnapshotHelperUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SystemdUnit(HelperDescription, unitLines: [], HelperWords(options), options.RuntimeRoot, account: null, HelperHardening);
    }

    private static string SystemdUnit(
        string description,
        IEnumerable<string> unitLines,
        IEnumerable<string> command,
        string? runtimeRoot,
        string? account,
        IEnumerable<string> serviceLines)
    {
        // systemd honours double quotes around each word, so a path with a space
        // survives; embedded quotes are escaped. It expands $NAME, ${NAME} and
        // its %-specifiers inside quotes as much as out, so a $ or a % is
        // written as its literal, or the service runs on another directory
        // (ADR-0033 Amendment 4).
        var lines = new List<string> { "[Unit]", $"Description={description}" };
        lines.AddRange(unitLines);
        lines.Add(string.Empty);
        lines.Add("[Service]");
        lines.Add("Type=simple");

        if (runtimeRoot is not null)
        {
            lines.Add($"Environment={SystemdEnvironmentQuote($"DOTNET_ROOT={runtimeRoot}")}");
        }

        lines.Add($"ExecStart={string.Join(' ', command.Select(SystemdQuote))}");

        if (account is not null)
        {
            lines.Add($"User={account}");
        }

        lines.AddRange(serviceLines);
        lines.Add("Restart=on-failure");
        lines.Add("RestartSec=5");
        lines.Add(string.Empty);
        lines.Add("[Install]");
        lines.Add("WantedBy=multi-user.target");
        return string.Join('\n', lines) + '\n';
    }

    /// <summary>A launchd LaunchDaemon property list (macOS).</summary>
    public static string Launchd(ServiceUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LaunchdJob(options.LaunchdLabel, CommandWords(options), options.Account, options.RuntimeRoot, log: null);
    }

    /// <summary>
    /// The snapshot helper's LaunchDaemon: root, admitting the agent's account,
    /// what it writes kept in <see cref="SnapshotHelperLaunchdLog"/>
    /// (ADR-0072 Amendment 5).
    /// </summary>
    public static string SnapshotHelperLaunchd(SnapshotHelperUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LaunchdJob(SnapshotHelperLabel, HelperWords(options), account: null, options.RuntimeRoot, SnapshotHelperLaunchdLog);
    }

    private static string LaunchdJob(string label, IEnumerable<string> arguments, string? account, string? runtimeRoot, string? log)
    {
        var lines = new List<string>
        {
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>",
            "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" "
                + "\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">",
            "<plist version=\"1.0\">",
            "<dict>",
            "    <key>Label</key>",
            $"    <string>{Xml(label)}</string>",
            "    <key>ProgramArguments</key>",
            "    <array>",
        };

        foreach (var argument in arguments)
        {
            lines.Add($"        <string>{Xml(argument)}</string>");
        }

        lines.Add("    </array>");
        if (account is not null)
        {
            lines.Add("    <key>UserName</key>");
            lines.Add($"    <string>{Xml(account)}</string>");
        }

        if (runtimeRoot is not null)
        {
            lines.Add("    <key>EnvironmentVariables</key>");
            lines.Add("    <dict>");
            lines.Add("        <key>DOTNET_ROOT</key>");
            lines.Add($"        <string>{Xml(runtimeRoot)}</string>");
            lines.Add("    </dict>");
        }

        // A LaunchDaemon's streams go nowhere unless a file is named for them.
        // The file launchd makes for them is root's alone by the job's umask,
        // 077 in a property list's decimal, since a log names the paths it was
        // asked about.
        if (log is not null)
        {
            lines.Add("    <key>StandardOutPath</key>");
            lines.Add($"    <string>{Xml(log)}</string>");
            lines.Add("    <key>StandardErrorPath</key>");
            lines.Add($"    <string>{Xml(log)}</string>");
            lines.Add("    <key>Umask</key>");
            lines.Add("    <integer>63</integer>");
        }

        lines.Add("    <key>RunAtLoad</key>");
        lines.Add("    <true/>");
        lines.Add("    <key>KeepAlive</key>");
        lines.Add("    <true/>");
        lines.Add("</dict>");
        lines.Add("</plist>");
        return string.Join('\n', lines) + '\n';
    }

    /// <summary>The <c>sc.exe</c> commands that register the Windows service.</summary>
    public static string Windows(ServiceUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The service's own virtual account where no other is named: it has no
        // password, and holds nothing but what it is granted, so the state
        // directory and the archives root are granted to it once it exists,
        // before it starts (ADR-0033 Amendment 3).
        var account = options.Account ?? $"NT SERVICE\\{options.ServiceName}";
        var lines = new[]
        {
            ScCreate(options.ServiceName, CommandWords(options), account),
            $"sc.exe description {options.ServiceName} \"{Description}\"",
            Grant(options.StateDirectory, account),
            Grant(options.ArchivesRoot, account),
            $"sc.exe start {options.ServiceName}",
        };
        return string.Join('\n', lines) + '\n';
    }

    /// <summary>
    /// The <c>sc.exe</c> commands that register the snapshot helper as a
    /// Windows service running as LocalSystem, admitting the agent's account
    /// (ADR-0072 Amendment 5). LocalSystem needs nothing granted.
    /// </summary>
    public static string SnapshotHelperWindows(SnapshotHelperUnitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var lines = new[]
        {
            ScCreate(SnapshotHelperServiceName, HelperWords(options), "LocalSystem"),
            $"sc.exe description {SnapshotHelperServiceName} \"{HelperDescription}\"",
            $"sc.exe start {SnapshotHelperServiceName}",
        };
        return string.Join('\n', lines) + '\n';
    }

    private static string ScCreate(string serviceName, IEnumerable<string> command, string account)
    {
        // sc.exe wants the whole command as one quoted binPath value, with the
        // inner quotes that protect the exe path and each argument escaped.
        var inner = string.Join(' ', command.Select(WindowsInnerQuote));
        var binPath = inner.Replace("\"", "\\\"");
        return $"sc.exe create {serviceName} binPath= \"{binPath}\" start= auto obj= \"{account}\"";
    }

    /// <summary>Modify on a directory, inherited by what it holds and will hold.</summary>
    private static string Grant(string directory, string account) =>
        $"icacls \"{directory}\" /grant \"{account}:(OI)(CI)M\"";

    private static string SystemdQuote(string value) =>
        $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "$$").Replace("%", "%%")}\"";

    /// <summary>
    /// An assignment quoted for systemd's <c>Environment=</c>, which reads C
    /// escapes inside quotes and expands its %-specifiers, though not <c>$</c>.
    /// </summary>
    private static string SystemdEnvironmentQuote(string value) =>
        $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%")}\"";

    private static string WindowsInnerQuote(string value) => $"\"{value}\"";

    private static string Xml(string value) => SecurityElement.Escape(value) ?? value;
}
