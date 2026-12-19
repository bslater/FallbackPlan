using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// How the helper runs a program (ADR-0072 Amendments 14, 15 and 18; FR-SNP-017):
/// one that cannot be started is an <see cref="IOException"/> naming it, as a
/// failure the mechanisms already handle, so a machine without a file
/// system's tools is one whose volume snapshots of that kind are none, not a
/// helper that cannot sweep. A bare name is found where the system keeps
/// its programs, and nowhere else.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class ProcessCommandsTests
{
    [TestMethod]
    public void AProgramThatSaysNothing_FailsWithItsExitCode()
    {
        // What a failure says is the program's own words, and its exit code
        // only where it said nothing (NFR-UX-002, ADR-0031 Amendment 65).
        Assert.AreEqual("exit code 3", new CommandOutcome(3, " ", string.Empty).Said);
        Assert.AreEqual("refused output", new CommandOutcome(3, " output ", " refused ").Said);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "The helper runs programs by their POSIX paths")]
    public async Task AProgramThatCannotBeStarted_IsAnIOExceptionNamingIt()
    {
        var missing = Path.Combine(Path.GetTempPath(), "fbp-" + Guid.NewGuid().ToString("n")[..12], "no-such-program");

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await new ProcessCommands().RunAsync(missing, [], CancellationToken.None));

        Assert.Contains(missing, refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "The helper finds its programs by name on Linux")]
    public async Task ABareName_IsRunWhereTheSystemKeepsIt()
    {
        var ran = await new ProcessCommands().RunAsync("true", [], CancellationToken.None);

        Assert.IsTrue(ran.Succeeded, ran.Said);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "The helper finds its programs by name on Linux")]
    public async Task ABareNameFoundNowhereTheHelperMayRunIt_IsAnIOException_NeverASearchOfThePath()
    {
        // The search path is the environment's, which root's service does
        // not choose; a program found only there is not run.
        var nowhere = new SystemPrograms(
            [Path.Combine(Path.GetTempPath(), "fbp-" + Guid.NewGuid().ToString("n")[..12])],
            SystemPrograms.Standard.Stat,
            SystemPrograms.Standard.LinkOf);

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await new ProcessCommands(nowhere).RunAsync("true", [], CancellationToken.None));

        Assert.Contains("No 'true' the helper may run", refused.Message, StringComparison.Ordinal);
    }
}
