using FallbackPlan.Agent;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The notice a retention pass raises when a destination has gone without a
/// snapshot it is owed for longer than the deferral bound (FR-GC-009): what
/// it costs to leave the destination as it is. The bound is a day at the
/// least and the service keeps no clock a test can move, so the words are
/// held here and the gate that decides to raise them is held by
/// <c>Retention.Tests/ReplicationGateTests</c>.
/// </summary>
[TestClass]
public sealed class RetentionDeferredNoticeTests
{
    [TestMethod]
    public void TheNotice_NamesTheSetAndTheDestination_AndWhatKeepsGrowing()
    {
        var text = ServiceCommandHandler.RetentionDeferredNotice("docs", "usb");

        Assert.Contains("Set 'docs' holds expired history", text, StringComparison.Ordinal);
        Assert.Contains("destination 'usb' has not received it", text, StringComparison.Ordinal);

        // No set keeps a staging archive (ADR-0233): what the held history
        // costs is room at the set's other destinations, which keep it.
        Assert.Contains("the set's other destinations keep history its retention would let go", text, StringComparison.Ordinal);
        Assert.DoesNotContain("staging", text, StringComparison.OrdinalIgnoreCase);
    }
}
