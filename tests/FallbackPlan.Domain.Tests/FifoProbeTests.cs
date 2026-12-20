using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Whether a FIFO stands at a path is read without opening it and without
/// following a link at its last name, so a resumed restore can tell a FIFO
/// it made earlier (FR-RST-008; ADR-0026 §4 and its 2026-12 amendments): a FIFO is
/// one, and a file, a folder, a link to a FIFO and a name where nothing
/// stands are not. Windows makes no FIFO, and there nothing is one.
/// </summary>
[TestClass]
public sealed class FifoProbeTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-fifo-probe-tests", Guid.NewGuid().ToString("n"))).FullName;

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a FIFO is a POSIX entry kind")]
    public void AFifo_IsOne_AndAFileAFolderALinkAndNothingAreNot()
    {
        var fifo = Path.Combine(_root, "pipe");
        Assert.IsNull(SpecialFiles.TryMakeFifo(fifo));
        var file = Path.Combine(_root, "file");
        File.WriteAllText(file, "content");
        var link = Path.Combine(_root, "link");
        File.CreateSymbolicLink(link, fifo);

        Assert.IsTrue(SpecialFiles.IsFifoAt(fifo));
        Assert.IsFalse(SpecialFiles.IsFifoAt(file));
        Assert.IsFalse(SpecialFiles.IsFifoAt(_root));
        Assert.IsFalse(SpecialFiles.IsFifoAt(link), "a link at the last name is not followed");
        Assert.IsFalse(SpecialFiles.IsFifoAt(Path.Combine(_root, "absent")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "Windows makes no FIFO")]
    public void OnWindows_NothingIsAFifo()
    {
        var file = Path.Combine(_root, "file");
        File.WriteAllText(file, "content");

        Assert.IsFalse(SpecialFiles.IsFifoAt(file));
        Assert.IsFalse(SpecialFiles.IsFifoAt(_root));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is not a failure of the probe.
        }
    }
}
