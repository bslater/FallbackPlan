using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// How the helper runs a program (ADR-0072 Amendments 14 and 15; FR-SNP-017):
/// one that cannot be started is an <see cref="IOException"/> naming it, as a
/// failure the mechanisms already handle, so a machine without a file
/// system's tools is one whose volume snapshots of that kind are none, not a
/// helper that cannot sweep.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class ProcessCommandsTests
{
    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "The helper runs programs by their POSIX paths")]
    public async Task AProgramThatCannotBeStarted_IsAnIOExceptionNamingIt()
    {
        var missing = Path.Combine(Path.GetTempPath(), "fbp-" + Guid.NewGuid().ToString("n")[..12], "no-such-program");

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await new ProcessCommands().RunAsync(missing, [], CancellationToken.None));

        Assert.Contains(missing, refused.Message, StringComparison.Ordinal);
    }
}
