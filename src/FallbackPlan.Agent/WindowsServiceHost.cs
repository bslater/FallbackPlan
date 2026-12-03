using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;

namespace FallbackPlan.Agent;

/// <summary>
/// Bridges the Windows Service Control Manager to <see cref="AgentHost"/>
/// (ADR-0033). The SCM starts the process; this reports it running, and on the
/// SCM's stop it cancels the same token an interactive Ctrl+C would — then waits
/// for the agent to unwind and release the writer lock before the process exits.
/// </summary>
/// <remarks>
/// <para>
/// The agent's verb and options come from the service's own image path (the
/// command line the registration recorded), so <see cref="OnStart"/>'s
/// start-parameter <c>args</c> are deliberately ignored. If the agent exits on
/// its own — a startup failure such as a refused writer role, or a
/// <c>--once</c> pass — the service transitions to stopped rather than lingering
/// as "running" over a process that has gone.
/// </para>
/// <para>
/// The SCM records a service's exit code, not its process's, so an agent that
/// ends on its own sets it to its own exit code first (ADR-0033 Amendment 1):
/// left at 0, the SCM recorded every failure as a clean stop.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsServiceHost : ServiceBase
{
    /// <summary>The exit code for an agent that threw rather than return one.</summary>
    private const int Threw = 1;

    /// <summary>How long an agent that ended on its own waits for the SCM to have reported its start.</summary>
    private static readonly TimeSpan StartReported = TimeSpan.FromSeconds(30);

    private readonly string[] _arguments;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ManualResetEventSlim _started = new();
    private Task<int>? _run;
    private bool _refusedAtStart;

    private WindowsServiceHost(string[] arguments, TextWriter output, TextWriter error)
    {
        _arguments = arguments;
        _output = output;
        _error = error;

        // No name is set: a process that runs one service is told its name by
        // the SCM as it starts, and an agent that ends on its own asks the SCM
        // by that name whether its start has been reported.
        CanShutdown = true;
    }

    /// <summary>
    /// Runs the agent under the SCM, blocking until the manager stops it, and
    /// returns the agent's exit code.
    /// </summary>
    public static int Run(string[] arguments, TextWriter output, TextWriter error)
    {
        using var host = new WindowsServiceHost(arguments, output, error);
        try
        {
            Run(host);
        }
        catch (InvalidOperationException) when (host._refusedAtStart)
        {
            // The start's own failure, which the SCM was told with the agent's
            // exit code; ServiceBase throws it again once its dispatcher returns.
        }

        return host._run?.GetAwaiter().GetResult() ?? 0;
    }

    /// <summary>Whether the SCM, rather than anything else, started this process.</summary>
    /// <remarks>
    /// The SCM starts a service's process itself, in session 0 (ADR-0033
    /// Amendment 2). A window station that is not interactive says much less:
    /// a scheduled task's, a remote shell's and any other headless launch's is
    /// not either, and an agent that took one of those for the SCM handed
    /// itself to a dispatcher that could not reach it, and did nothing.
    /// </remarks>
    public static bool LaunchedByServiceControlManager()
    {
        if (ParentProcessId() is not { } parentId)
        {
            return false;
        }

        try
        {
            using var parent = Process.GetProcessById(parentId);
            return parent.SessionId == 0
                && string.Equals(parent.ProcessName, "services", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The parent has exited, or cannot be asked: not the SCM, which
            // outlives every service it starts.
            return false;
        }
    }

    /// <inheritdoc/>
    protected override void OnStart(string[] args)
    {
        _run = AgentHost.RunAsync(_arguments, _output, _error, _stopping.Token);

        // A run that ended with an error before this returns failed the start
        // itself. Throwing is how ServiceBase reports a start that failed, and
        // it reports the exit code set first. Stopping instead would race the
        // running state ServiceBase reports once this returns, which it does
        // without asking whether the service has stopped since.
        if (_run.IsCompleted && ExitCodeOf(_run) != 0)
        {
            ExitCode = ExitCodeOf(_run);
            _refusedAtStart = true;
            throw new InvalidOperationException(
                $"The agent refused to start, with exit code {ExitCode}; its log says why.");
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

    /// <summary>
    /// Stops the service under an agent that ended without being asked to,
    /// saying how it ended.
    /// </summary>
    private void EndedOnItsOwn(Task<int> run)
    {
        if (_stopping.IsCancellationRequested)
        {
            // The SCM's stop or shutdown ended it, and OnStop reports that.
            return;
        }

        ExitCode = ExitCodeOf(run);

        // ServiceBase reports the start after OnStart returns, outside the lock
        // its stop takes, so a stop it had already reported would be overwritten
        // by it. Stop once the SCM holds the start.
        _started.Wait();
        WaitUntilStartReported();

        try
        {
            Stop();
        }
        catch (InvalidOperationException)
        {
            // The SCM is already stopping us; nothing to do.
        }
    }

    private void WaitUntilStartReported()
    {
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
    }

    /// <summary>The process that started this one, as Windows recorded it, or null where it cannot say.</summary>
    private static unsafe int? ParentProcessId()
    {
        // PROCESS_BASIC_INFORMATION is six pointer-sized fields, the parent's
        // identifier last.
        const int ProcessBasicInformation = 0;
        const int Fields = 6;
        var information = stackalloc nint[Fields];
        var status = NtQueryInformationProcess(
            GetCurrentProcess(), ProcessBasicInformation, information, Fields * sizeof(nint), out _);
        return status == 0 ? (int)information[Fields - 1] : null;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(
        nint process, int informationClass, nint* information, int length, out int returned);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    private void StopAndWait()
    {
        _stopping.Cancel();
        try
        {
            _run?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // The clean-shutdown path; not a failure.
        }
    }
}
