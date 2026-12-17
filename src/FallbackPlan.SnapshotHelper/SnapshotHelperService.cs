using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// Bridges the Windows Service Control Manager to <see cref="SnapshotHelperHost"/>
/// (ADR-0072 Amendment 5), as the agent's own bridge does (ADR-0033
/// Amendment 1). The SCM starts the process; this reports it running, and on
/// the SCM's stop cancels the helper and waits for it to answer what it is
/// serving and release what it holds before the process exits.
/// </summary>
/// <remarks>
/// <para>
/// The helper's arguments come from the service's image path, which the
/// printed definition recorded, so <see cref="OnStart"/>'s start parameters
/// are ignored. A helper that ends on its own — refused at start, as by an
/// account the machine does not know or a pipe another process holds — sets
/// the exit code the SCM records first, since the SCM records a service's, not
/// its process's.
/// </para>
/// <para>
/// A service's output goes nowhere, so each record of the helper's log is
/// written to the Application event log under the service's name, with its
/// event id and a type for its level.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class SnapshotHelperService : ServiceBase
{
    /// <summary>The exit code for a helper that threw rather than return one.</summary>
    private const int Threw = 1;

    /// <summary>How long a helper that ended on its own waits for the SCM to have reported its start.</summary>
    private static readonly TimeSpan StartReported = TimeSpan.FromSeconds(30);

    private readonly string[] _arguments;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ManualResetEventSlim _started = new();
    private Task<int>? _run;
    private bool _refusedAtStart;

    private SnapshotHelperService(string[] arguments)
    {
        _arguments = arguments;

        // Its own records reach the event log; ServiceBase's would only say
        // again that it started and stopped. No name is set: a process that
        // runs one service is told its name by the SCM as it starts.
        AutoLog = false;
        CanShutdown = true;
    }

    /// <summary>Runs the helper under the SCM until the SCM stops it, and returns its exit code.</summary>
    /// <param name="arguments">The command line the service's image path holds.</param>
    /// <returns>The exit code.</returns>
    public static int Run(string[] arguments)
    {
        using var service = new SnapshotHelperService(arguments);
        try
        {
            Run(service);
        }
        catch (InvalidOperationException) when (service._refusedAtStart)
        {
            // The start's own failure, which the SCM was told with the helper's
            // exit code; ServiceBase throws it again once its dispatcher returns.
        }

        return service._run?.GetAwaiter().GetResult() ?? 0;
    }

    /// <inheritdoc/>
    protected override void OnStart(string[] args)
    {
        var source = ServiceName;
        _run = SnapshotHelperHost.RunAsync(
            _arguments, TextWriter.Null, TextWriter.Null, (level, id, line) => Record(source, level, id, line), _stopping.Token);

        // A start refused before this returns fails the start itself, which
        // ServiceBase reports when this throws, with the exit code set first.
        if (_run.IsCompleted && ExitCodeOf(_run) != 0)
        {
            ExitCode = ExitCodeOf(_run);
            _refusedAtStart = true;
            throw new InvalidOperationException(
                Strings.FormatSnapshotHelperService_RefusedToStart(ExitCode));
        }

        _run.ContinueWith(EndedOnItsOwn, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _started.Set();
    }

    /// <inheritdoc/>
    protected override void OnStop() => StopAndWait();

    /// <inheritdoc/>
    protected override void OnShutdown() => StopAndWait();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stopping.Dispose();
            _started.Dispose();
        }

        base.Dispose(disposing);
    }

    private static int ExitCodeOf(Task<int> run) => run.IsCompletedSuccessfully ? run.Result : Threw;

    /// <summary>One record, in the Application event log under the service's name.</summary>
    private static void Record(string source, LogLevel level, int eventId, string line)
    {
        var type = level >= LogLevel.Error ? EventLogEntryType.Error
            : level == LogLevel.Warning ? EventLogEntryType.Warning
            : EventLogEntryType.Information;
        try
        {
            EventLog.WriteEntry(source, line, type, eventId);
        }
        catch (Exception unrecorded) when (unrecorded
            is InvalidOperationException or ArgumentException or Win32Exception or System.Security.SecurityException)
        {
            // A record the event log refuses is lost; the helper serves on.
        }
    }

    /// <summary>Stops the service under a helper that ended without being asked to, saying how it ended.</summary>
    private void EndedOnItsOwn(Task<int> run)
    {
        if (_stopping.IsCancellationRequested)
        {
            // The SCM's stop or shutdown ended it, and OnStop reports that.
            return;
        }

        ExitCode = ExitCodeOf(run);

        // ServiceBase reports the start after OnStart returns, so a stop
        // reported before it would be overwritten. Stop once the SCM holds the
        // start.
        _started.Wait();
        try
        {
            using var self = new ServiceController(ServiceName);
            self.WaitForStatus(ServiceControllerStatus.Running, StartReported);
        }
        catch (Exception exception) when (exception
            is InvalidOperationException or System.ServiceProcess.TimeoutException or Win32Exception)
        {
            // The SCM cannot be asked, or never reported the start: stop all the same.
        }

        try
        {
            Stop();
        }
        catch (InvalidOperationException)
        {
            // The SCM is already stopping it.
        }
    }

    private void StopAndWait()
    {
        _stopping.Cancel();
        try
        {
            _run?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // The clean stop; not a failure.
        }
    }
}
