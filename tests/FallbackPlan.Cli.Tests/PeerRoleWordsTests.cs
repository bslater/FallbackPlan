using FallbackPlan.Protocol;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The role a peer will record this console as is named with what it means,
/// a role in both directions too, and a role this build has never heard of by
/// its number (NFR-UX-002, ADR-0031 Amendment 106).
/// </summary>
/// <remarks>
/// A pairing's approval prints the role before a person agrees to it, so a
/// role said wrongly is agreed to wrongly. A newer peer may record a role this
/// build does not know; naming it "both" would claim what nobody said.
/// </remarks>
[TestClass]
public sealed class PeerRoleWordsTests
{
    [TestMethod]
    [DataRow(PeerRole.StoresHere, "stores-here (this console may store objects there)")]
    [DataRow(PeerRole.StoresForUs, "stores-for-us (this console is a client or a source they store for)")]
    [DataRow(PeerRole.Both, "both (this console may store objects there, and is a client or a source they store for)")]
    public void EachRole_IsNamedWithWhatItMeans(PeerRole role, string said) =>
        Assert.AreEqual(said, CliApplication.DescribeRole(role));

    [TestMethod]
    public void ARoleThisBuildHasNeverHeardOf_IsSaidAsItsNumber() =>
        Assert.AreEqual("9", CliApplication.DescribeRole((PeerRole)9));
}
