using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FallbackPlan.Domain;

/// <summary>
/// Whether the Windows Service Control Manager started this process (ADR-0033
/// Amendment 2), asked by the agent and by the snapshot helper, each of which
/// hands itself to the SCM's handshake when it did and runs at a console when
/// it did not (ADR-0072 Amendment 5). The helper may not reference the agent,
/// so the one rule lives here, where both reach it.
/// </summary>
/// <remarks>
/// The SCM starts a service's process itself, in session 0. A window station
/// that is not interactive says much less: a scheduled task's, a remote
/// shell's and any other headless launch's is not either, and a process that
/// took one of those for the SCM handed itself to a dispatcher that could not
/// reach it, and did nothing.
/// </remarks>
[SupportedOSPlatform("windows")]
public static partial class ServiceControlManager
{
    /// <summary>Whether the SCM, rather than anything else, started this process.</summary>
    /// <returns>True only where this process's parent is the SCM's own, in session 0.</returns>
    public static bool StartedThisProcess()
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
}
