using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Why a target did not make a FIFO, a junction or a file's compression is
/// one whole clause for each reason (NFR-UX-002, ADR-0031 Amendment 37).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's, and the target's own refusal
/// was written three times with its error code set into it. Each is now a
/// resource of the domain project's own, the refusal one resource shared by
/// all three, with the error code in a hole and written invariantly. What a
/// restore makes on each platform is held by <see cref="MountPointsTests"/>
/// and <see cref="FileCompressionTests"/>; this class does not establish
/// FR-RST-004.
/// </remarks>
[TestClass]
public sealed class TargetRefusalSentencesTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-target-refusal-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "only Windows keeps compression and makes a junction")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void OnPosix_WhatThePlatformDoesNotMake_IsOneClauseEach()
    {
        var file = Carrier();

        Assert.AreEqual("this platform keeps no compression", FileCompression.OfThisPlatform.Apply(file, compressed: true));
        Assert.AreEqual("this platform makes no junction", MountPoints.OfThisPlatform.Make(Path.Combine(_root, "junction"), _root));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "only POSIX makes a FIFO")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void OnPosix_AFifoTheTargetRefuses_SaysSo_WithItsErrorCode() =>
        Assert.AreEqual("refused by the target (error 17)", SpecialFiles.TryMakeFifo(Carrier()));

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows keeps compression and makes a junction, and makes no FIFO")]
    [PlatformTrait(TestPlatforms.Windows)]
    public void OnWindows_EachRefusal_IsOneClause()
    {
        var file = Carrier();

        Assert.AreEqual("this platform makes no FIFOs", SpecialFiles.TryMakeFifo(Path.Combine(_root, "fifo")));
        Assert.AreEqual("something already stands at its name", MountPoints.OfThisPlatform.Make(file, _root));
        Assert.AreEqual("refused by the target", FileCompression.OfThisPlatform.Apply(Path.Combine(_root, "absent.bin"), compressed: true));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private string Carrier()
    {
        var file = Path.Combine(_root, "carrier.bin");
        File.WriteAllText(file, "main");
        return file;
    }
}
