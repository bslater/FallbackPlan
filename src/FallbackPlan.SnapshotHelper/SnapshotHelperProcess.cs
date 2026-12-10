using System.Runtime.InteropServices;
using FallbackPlan.Domain;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// The snapshot helper under the operating system's process model (ADR-0072
/// Amendment 5), in the agent's <c>ServiceProcessHost</c>'s shape (ADR-0033):
/// a foreground process whose Ctrl+C and the <c>SIGTERM</c> systemd and
/// launchd send become one cancellation, or, where the Windows Service Control
/// Manager started it, the SCM's handshake. Either way the helper stops the
/// same way: it answers what it is serving, releases what it holds, removes
/// its socket and exits 0.
/// </summary>
/// <remarks>
/// The agent's host is not shared: the helper may not reference the agent
/// (ADR-0072 Amendment 3), and the SCM handshake's package may not reach the
/// assemblies both do, which the standalone recovery tool loads. Only the rule
/// that tells the SCM apart is shared, from Domain.
/// </remarks>
internal static class SnapshotHelperProcess
{
    /// <summary>Runs the helper under the lifetime this process was started with.</summary>
    /// <param name="args">The command line.</param>
    /// <param name="output">Where its log goes, at a console or under systemd or launchd.</param>
    /// <param name="error">Where it says why it did not start.</param>
    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (OperatingSystem.IsWindows() && ServiceControlManager.StartedThisProcess())
        {
            return SnapshotHelperService.Run(args);
        }

        using var stopping = new CancellationTokenSource();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = true;
            stopping.Cancel();
        };

        // Without it, SIGTERM ends the process outright: nothing held is
        // released and the socket is left behind.
        using var terminated = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
        {
            signal.Cancel = true;
            stopping.Cancel();
        });

        return await SnapshotHelperHost.RunAsync(args, output, error, stopping.Token).ConfigureAwait(false);
    }
}
