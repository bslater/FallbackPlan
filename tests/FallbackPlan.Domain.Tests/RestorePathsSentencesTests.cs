using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Why a restored path is refused, and why Windows would not keep a name, are
/// one whole clause for each case (NFR-UX-002, ADR-0031 Amendment 32).
/// </summary>
/// <remarks>
/// Each was a literal of the domain project's, which a restore plan's
/// conflict and a run's refusal take after a colon; each is now a resource of
/// the domain project's own, with the component and the limit in holes. Which
/// paths are refused, and which names Windows keeps, are held by
/// <see cref="RestorePathsTests"/>; this class does not establish FR-RST-003.
/// </remarks>
[TestClass]
public sealed class RestorePathsSentencesTests
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-path-sentences", Guid.NewGuid().ToString("n"))).FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void EachComponentNoTargetRestores_IsOneClause()
    {
        Assert.AreEqual("the manifest path has an empty component", WhyNotPlain(string.Empty));
        Assert.AreEqual("the manifest path contains a '..' component", WhyNotPlain(".."));
        Assert.AreEqual("the manifest path contains a '.' component", WhyNotPlain("."));
        Assert.AreEqual("the manifest path contains a NUL", WhyNotPlain("a\0b"));
        Assert.AreEqual("the manifest path component contains a separator or drive marker", WhyNotPlain("a\\b"));

        Assert.IsFalse(RestorePaths.TryResolve(_root, string.Empty, out _, out var empty));
        Assert.AreEqual("the manifest names an empty path", empty);

        static string WhyNotPlain(string component)
        {
            Assert.IsFalse(RestorePaths.IsPlainComponent(component, out var why), component);
            return why;
        }
    }

    [TestMethod]
    public void EachNameWindowsWouldNotKeep_IsOneClause()
    {
        Assert.AreEqual(
            "the name is longer than the 255 UTF-16 units Windows allows in one component", WhyNotWindows(new string('a', 256)));
        Assert.AreEqual("the name holds a character Windows refuses in a name", WhyNotWindows("what?.txt"));
        Assert.AreEqual("the name ends in a space or a period, which Windows strips", WhyNotWindows("notes."));
        Assert.AreEqual("the name is reserved for a device on Windows", WhyNotWindows("CON.txt"));

        static string WhyNotWindows(string component)
        {
            Assert.IsFalse(RestorePaths.IsWindowsName(component, out var why), component);
            return why;
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a symbolic link is made without a privilege only where the platform is POSIX")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void APathThroughALinkThatLeavesTheRoot_IsRefusedInOneClause()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        var inside = Directory.CreateDirectory(Path.Combine(_root, "inside")).FullName;
        File.CreateSymbolicLink(Path.Combine(inside, "link"), outside);

        Assert.IsFalse(RestorePaths.TryResolve(inside, "link/file.txt", out _, out var reason));
        Assert.AreEqual("the path traverses a symlink that leaves the restore root", reason);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only on Windows is a name Windows would not keep refused where it is resolved")]
    [PlatformTrait(TestPlatforms.Windows)]
    public void OnWindows_ANameItWouldNotKeep_IsRefusedWithItsReason()
    {
        Assert.IsFalse(RestorePaths.TryResolve(_root, "docs/CON.txt", out _, out var reason));
        Assert.AreEqual(
            "the manifest path component cannot be made on Windows: the name is reserved for a device on Windows", reason);
    }
}
