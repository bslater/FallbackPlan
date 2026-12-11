using FallbackPlan.Agent;
using FallbackPlan.Retention;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The notice a destination under a retention policy raises when it received
/// a whole copy instead of its keep-set (FR-GC-010): each reason says where
/// the fault lies, and none names a staging archive, which no set has
/// (ADR-0233 Amendment 19). The notice is raised end to end by
/// <c>Retention.Tests/DestinationConvergenceTests</c> for a snapshot that
/// will not decode; the other reasons each need a store or a catalogue
/// fault, so their words are held here.
/// </summary>
[TestClass]
public sealed class ConvergenceNoticeTests
{
    [TestMethod]
    public void EveryReason_NamesTheDestinationAndTheSet_AndNoStagingArchive()
    {
        foreach (var reason in Enum.GetValues<ConvergenceRefusal>())
        {
            var text = FanOut.ConvergenceNotice("docs", "usb", 12, reason);

            Assert.Contains("destination 'usb' of set 'docs' received a whole copy", text, StringComparison.Ordinal);
            Assert.DoesNotContain("staging", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [TestMethod]
    public void ASnapshotThatWillNotDecode_IsInTheSetsArchive_UntilItIsRepaired()
    {
        var text = FanOut.ConvergenceNotice("docs", "usb", 12, ConvergenceRefusal.UndecodableSnapshots);

        Assert.Contains("the set's archive holds snapshots it cannot decode", text, StringComparison.Ordinal);
        Assert.Contains("until the set's archive is repaired — run `check`", text, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AClosureThatWillNotWalk_IsInTheSetsArchive_UntilItIsRepaired()
    {
        var text = FanOut.ConvergenceNotice("docs", "usb", 12, ConvergenceRefusal.UnwalkableClosure);

        Assert.Contains("the keep-set's closure would not walk cleanly in the set's archive", text, StringComparison.Ordinal);
        Assert.Contains("until the set's archive is repaired — run `check`", text, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ANewerFormat_IsLeftToABuildThatWritesIt()
    {
        var text = FanOut.ConvergenceNotice("docs", "usb", 99, ConvergenceRefusal.NewerFormat);

        Assert.Contains("the set is at format 99", text, StringComparison.Ordinal);
        Assert.Contains("until a build that writes format 99 converges it", text, StringComparison.Ordinal);
        Assert.DoesNotContain("repaired", text, StringComparison.Ordinal);
    }
}
