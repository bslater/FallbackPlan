using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// The snapshot helper as a process (ADR-0072 Amendment 3): started naming the
/// account it admits, and optionally an address other than its own, it
/// listens until it is stopped.
/// </summary>
/// <remarks>
/// <c>--admit</c> takes a user id or a user's name on Linux and macOS, a
/// security identifier or an account's name on Windows. The account is the
/// agent's: the service definition that names it is a later step's, and the
/// command line names it until then.
/// </remarks>
internal static class SnapshotHelperHost
{
    /// <summary>Runs the helper.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="output">Where it says where it listens.</param>
    /// <param name="error">Where it says why it did not start.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>0 once stopped, 1 where it could not listen, 2 where the command line is wrong.</returns>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        string? admit = null;
        string? address = null;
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
                default:
                    await error.WriteLineAsync(Strings.FormatSnapshotHelperHost_UnknownArgument(args[index])).ConfigureAwait(false);
                    await error.WriteLineAsync(Strings.SnapshotHelperHost_Usage).ConfigureAwait(false);
                    return 2;
            }
        }

        if (admit is null)
        {
            await error.WriteLineAsync(Strings.SnapshotHelperHost_Usage).ConfigureAwait(false);
            return 2;
        }

        if (AccountOf(admit) is not { } admitted)
        {
            await error.WriteLineAsync(Strings.FormatSnapshotHelperHost_NoAccount(admit)).ConfigureAwait(false);
            return 2;
        }

        address ??= SnapshotHelperAddress.Default;
        SnapshotHelperServer server;
        try
        {
            server = await SnapshotHelperServer.StartAsync(
                new SnapshotHelperOptions(address, admitted)
                {
                    Mechanisms = OperatingSystem.IsLinux() ? [new BtrfsMechanism(address)] : [],
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or SocketException)
        {
            await error.WriteLineAsync(Strings.FormatSnapshotHelperHost_NotStarted(refused.Message)).ConfigureAwait(false);
            return 1;
        }

        await using (server.ConfigureAwait(false))
        {
            await output.WriteLineAsync(Strings.FormatSnapshotHelperHost_Listening(server.Address, admit)).ConfigureAwait(false);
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
