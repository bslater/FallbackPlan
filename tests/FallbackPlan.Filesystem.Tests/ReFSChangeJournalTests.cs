using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// Every question <see cref="WindowsChangeJournalTests"/> asks of an NTFS
/// volume's change journal, asked of a ReFS volume's (ADR-0187 Amendment 1,
/// FR-SNP-011). ReFS writes its records at version 3, whose identities are
/// 128 bits, so its folders are opened and its files' names listed by those.
/// </summary>
/// <remarks>
/// CI makes a ReFS volume from a virtual disk, keeps a journal on it and
/// names a folder there in <c>FALLBACKPLAN_REFS_FOLDER</c>. Where none is
/// named these are inconclusive, as the journal tests are on a volume that
/// keeps no journal.
/// </remarks>
[TestClass]
public sealed class ReFSChangeJournalTests : WindowsChangeJournalTests
{
    /// <summary>The variable naming a folder on a ReFS volume that keeps a journal.</summary>
    public const string Variable = "FALLBACKPLAN_REFS_FOLDER";

    public ReFSChangeJournalTests()
        : base(
            Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder ? folder : null,
            $"no folder on a ReFS volume is named in {Variable}")
    {
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "ReFS is a Windows file system")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void TheFolderNamed_IsOnAReFSVolume()
    {
        // Otherwise every test here asks an NTFS journal twice.
        Assert.AreEqual("ReFS", new DriveInfo(Root).DriveFormat);
    }
}
