using System.Runtime.InteropServices;
using System.Security;

namespace FallbackPlan.Agent;

/// <summary>What a generated service definition needs to name (ADR-0033).</summary>
/// <param name="ExecutablePath">The absolute path of the agent executable to run.</param>
/// <param name="ArchivesRoot">The root holding one staging archive per backup set (<c>--archives</c>, ADR-0034).</param>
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

/// <summary>
/// Generates the artifact that registers the agent with an operating system's
/// service manager (ADR-0033): a systemd unit, a launchd job, or the Windows
/// <c>sc.exe</c> commands. These are printed for an operator or an installer to
/// apply — the agent never registers itself, so what would run is inspectable
/// first. The generation is pure text and carries no platform calls, so it is the
/// same on every host and testable on any of them; what it needs of this process,
/// the runtime it runs on, is asked by <see cref="SharedRuntimeRoot"/> beforehand.
/// </summary>
public static class ServiceUnit
{
    private const string Description = "FallbackPlan backup service";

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

    /// <summary>The run arguments common to every target, in order.</summary>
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

        // systemd honours double quotes around each word, so a path with a space
        // survives; embedded quotes are escaped. It expands $NAME, ${NAME} and
        // its %-specifiers inside quotes as much as out, so a $ or a % is
        // written as its literal, or the agent runs on another directory
        // (ADR-0033 Amendment 4).
        var command = string.Join(' ',
            CommandWords(options).Select(SystemdQuote));

        var lines = new List<string>
        {
            "[Unit]",
            $"Description={Description}",
            "After=network-online.target",
            "Wants=network-online.target",
            string.Empty,
            "[Service]",
            "Type=simple",
        };

        if (options.RuntimeRoot is not null)
        {
            lines.Add($"Environment={SystemdEnvironmentQuote($"DOTNET_ROOT={options.RuntimeRoot}")}");
        }

        lines.Add($"ExecStart={command}");

        if (options.Account is not null)
        {
            lines.Add($"User={options.Account}");
        }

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

        var lines = new List<string>
        {
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>",
            "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" "
                + "\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">",
            "<plist version=\"1.0\">",
            "<dict>",
            "    <key>Label</key>",
            $"    <string>{Xml(options.LaunchdLabel)}</string>",
            "    <key>ProgramArguments</key>",
            "    <array>",
        };

        foreach (var argument in CommandWords(options))
        {
            lines.Add($"        <string>{Xml(argument)}</string>");
        }

        lines.Add("    </array>");
        if (options.Account is not null)
        {
            lines.Add("    <key>UserName</key>");
            lines.Add($"    <string>{Xml(options.Account)}</string>");
        }

        if (options.RuntimeRoot is not null)
        {
            lines.Add("    <key>EnvironmentVariables</key>");
            lines.Add("    <dict>");
            lines.Add("        <key>DOTNET_ROOT</key>");
            lines.Add($"        <string>{Xml(options.RuntimeRoot)}</string>");
            lines.Add("    </dict>");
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

        // sc.exe wants the whole command as one quoted binPath value, with the
        // inner quotes that protect the exe path and each argument escaped.
        var inner = string.Join(' ',
            CommandWords(options).Select(WindowsInnerQuote));
        var binPath = inner.Replace("\"", "\\\"");

        // The service's own virtual account where no other is named: it has no
        // password, and holds nothing but what it is granted, so the state
        // directory and the archives root are granted to it once it exists,
        // before it starts (ADR-0033 Amendment 3).
        var account = options.Account ?? $"NT SERVICE\\{options.ServiceName}";
        var create = $"sc.exe create {options.ServiceName} binPath= \"{binPath}\" start= auto obj= \"{account}\"";

        var lines = new[]
        {
            create,
            $"sc.exe description {options.ServiceName} \"{Description}\"",
            Grant(options.StateDirectory, account),
            Grant(options.ArchivesRoot, account),
            $"sc.exe start {options.ServiceName}",
        };
        return string.Join('\n', lines) + '\n';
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
