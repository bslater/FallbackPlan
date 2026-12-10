using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper's own executable, run as a service manager runs it
/// (ADR-0072 Amendment 5; FR-SNP-017): <c>SIGTERM</c>, the signal systemd and
/// launchd stop a service with, ends it cleanly, exit code 0, its stop logged
/// and its socket gone; and a start it refuses says why on its error stream
/// and exits non-zero. A process the SCM did not start is not taken for one,
/// by the rule the helper's host shares with the agent's. The SCM's stop is
/// held by <see cref="SnapshotHelperWindowsServiceTests"/>, on CI's Windows
/// runner.
/// </summary>
[TestClass]
public sealed class SnapshotHelperProcessTests
{
    private const int Sigterm = 15;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "SIGTERM is a POSIX signal; the SCM's stop is SnapshotHelperWindowsServiceTests'")]
    public async Task OnSigterm_ItStopsCleanly_ExitingZero_LoggingItsStop_AndRemovingItsSocket()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var helper = Start("--admit", Self.Account, "--address", address);
        var output = helper.StandardOutput.ReadToEndAsync();
        var error = helper.StandardError.ReadToEndAsync();
        try
        {
            var socket = SnapshotHelperAddress.SocketIn(address);
            await SnapshotHelperSurfaceTests.Eventually(() => File.Exists(socket) || helper.HasExited);
            Assert.IsTrue(File.Exists(socket), $"the helper never listened: {await error}");

            Assert.AreEqual(0, kill(helper.Id, Sigterm), "kill(SIGTERM) failed");

            Assert.IsTrue(helper.WaitForExit(TimeSpan.FromSeconds(30)), "the helper did not exit after SIGTERM");
            Assert.AreEqual(0, helper.ExitCode, await error);
            Assert.IsFalse(File.Exists(socket), "its socket goes as it stops");
            Assert.Contains("  4201 ", await output, StringComparison.Ordinal);
        }
        finally
        {
            if (!helper.HasExited)
            {
                helper.Kill();
            }

            Directory.Delete(address, recursive: true);
        }
    }

    [TestMethod]
    public async Task StartedWithoutAnAccountToAdmit_ItSaysWhyOnItsErrorStream_AndExitsNonZero()
    {
        using var helper = Start();
        var error = helper.StandardError.ReadToEndAsync();
        _ = helper.StandardOutput.ReadToEndAsync();

        Assert.IsTrue(helper.WaitForExit(TimeSpan.FromSeconds(30)), "the helper did not exit");
        Assert.AreEqual(2, helper.ExitCode);
        Assert.Contains("--admit", await error, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only the Windows SCM starts a process it must be told apart from")]
    [SupportedOSPlatform("windows")]
    public void AProcessTheScmDidNotStart_IsNotTakenForOne_SoItRunsAsAtAConsole()
    {
        // This test's process was started by the test runner, not by the SCM:
        // the rule both hosts ask (ADR-0033 Amendment 2) must say so.
        Assert.IsFalse(ServiceControlManager.StartedThisProcess());
    }

    private static Process Start(params string[] arguments)
    {
        var executable = Path.Combine(
            AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "FallbackPlan.SnapshotHelper.exe" : "FallbackPlan.SnapshotHelper");
        Assert.IsTrue(File.Exists(executable), $"the helper's apphost is not in the test output directory: {executable}");
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }
}
