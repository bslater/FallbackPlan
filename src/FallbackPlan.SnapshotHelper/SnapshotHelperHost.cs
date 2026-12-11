using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// The snapshot helper as a process (ADR-0072 Amendment 3): started naming the
/// account it admits, and optionally an address other than its own and a key
/// other than its own to record VSS's shadow copies in, it listens until it is
/// stopped.
/// </summary>
/// <remarks>
/// <para>
/// <c>--admit</c> takes a user id or a user's name on Linux and macOS, a
/// security identifier or an account's name on Windows. The account is the
/// agent's, which the service definitions the agent's <c>install
/// --snapshot-helper</c> prints name (ADR-0072 Amendment 5).
/// </para>
/// <para>
/// <c>--records</c> takes a registry key beneath <c>HKEY_LOCAL_MACHINE</c>
/// or <c>HKEY_CURRENT_USER</c>, <see cref="ShadowCopyRecordKey.Default"/>
/// unless given, and is refused otherwise wherever the helper runs; only
/// VSS's mechanism records there (ADR-0072 Amendment 10). The service
/// definitions name none, so a helper a service manager runs records in the
/// default key, and two helpers given one key would reap each other's.
/// </para>
/// <para>
/// Its log is its output, one line a record (<see cref="HelperLog"/>). A start
/// that fails is said on its error stream and logged, and exits non-zero.
/// </para>
/// </remarks>
internal static class SnapshotHelperHost
{
    /// <summary>Runs the helper.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="output">Where its log goes.</param>
    /// <param name="error">Where it says why it did not start.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>0 once stopped, 1 where it could not listen, 2 where the command line is wrong.</returns>
    public static Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RunAsync(args, output, error, events: null, cancellationToken);

    /// <summary>Runs the helper, handing each record of its log to another sink as well.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="output">Where its log goes.</param>
    /// <param name="error">Where it says why it did not start.</param>
    /// <param name="events">Where each record is also handed, by level, event id and line, or null.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>0 once stopped, 1 where it could not listen, 2 where the command line is wrong.</returns>
    public static async Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error, Action<LogLevel, int, string>? events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        using var logging = new HelperLog(output, TimeProvider.System, events);
        var log = logging.CreateLogger(typeof(SnapshotHelperHost).FullName!);

        // Said where a person starting it by hand reads it, and logged where a
        // service manager keeps what it writes.
        async Task<int> RefusedAsync(int code, string why, string said)
        {
            await error.WriteLineAsync(said).ConfigureAwait(false);
            Log.NotStarted(log, why);
            return code;
        }

        string? admit = null;
        string? address = null;
        var records = ShadowCopyRecordKey.Default;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--admit" when index + 1 < args.Length:
                    admit = args[++index];
                    break;
                case "--address" when index + 1 < args.Length:
                    address = args[++index];
                    break;
                case "--records" when index + 1 < args.Length:
                    records = args[++index];
                    break;
                default:
                    var unknown = Strings.FormatSnapshotHelperHost_UnknownArgument(args[index]);
                    return await RefusedAsync(2, unknown, $"{unknown}{Environment.NewLine}{Strings.SnapshotHelperHost_Usage}").ConfigureAwait(false);
            }
        }

        if (admit is null)
        {
            return await RefusedAsync(2, Strings.SnapshotHelperHost_Usage, Strings.SnapshotHelperHost_Usage).ConfigureAwait(false);
        }

        if (AccountOf(admit) is not { } admitted)
        {
            var unknown = Strings.FormatSnapshotHelperHost_NoAccount(admit);
            return await RefusedAsync(2, unknown, unknown).ConfigureAwait(false);
        }

        if (ShadowCopyRecordKey.Split(records) is null)
        {
            var notAKey = Strings.FormatShadowCopyRecords_NotAKey(records, ShadowCopyRecordKey.Default);
            return await RefusedAsync(2, notAKey, notAKey).ConfigureAwait(false);
        }

        address ??= SnapshotHelperAddress.Default;
        SnapshotHelperServer server;
        try
        {
            server = await SnapshotHelperServer.StartAsync(
                new SnapshotHelperOptions(address, admitted)
                {
                    Mechanisms = OperatingSystem.IsLinux()
                        ? [new BtrfsMechanism(address), new ZfsMechanism(address, new ProcessCommands()), new LvmMechanism(address, new ProcessCommands())]
                        : OperatingSystem.IsWindows() ? [new VssMechanism(new RegistryShadowCopyRecords(records))]
                        : OperatingSystem.IsMacOS() ? [new ApfsMechanism(address, new ProcessCommands())]
                        : [],
                    Logging = logging,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or SocketException)
        {
            return await RefusedAsync(1, refused.Message, Strings.FormatSnapshotHelperHost_NotStarted(refused.Message)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped while it was starting, as a service manager may stop it:
            // it served nothing, and gave its address back.
            return 0;
        }

        await using (server.ConfigureAwait(false))
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped, as a service manager or Ctrl+C stops it.
            }
        }

        return 0;
    }

    /// <summary>The account a name or number names, in the form the helper admits it by; null where the machine knows none.</summary>
    private static string? AccountOf(string named)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsAccountOf(named);
        }

        return uint.TryParse(named, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            ? userId.ToString(CultureInfo.InvariantCulture)
            : FileOwnership.UserId(named)?.ToString(CultureInfo.InvariantCulture);
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsAccountOf(string named)
    {
        try
        {
            var account = named.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(named)
                : (SecurityIdentifier)new NTAccount(named).Translate(typeof(SecurityIdentifier));
            return account.Value;
        }
        catch (Exception unknown) when (unknown is IdentityNotMappedException or ArgumentException or SystemException)
        {
            return null;
        }
    }
}
