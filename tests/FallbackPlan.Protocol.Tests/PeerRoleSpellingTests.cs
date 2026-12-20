using FallbackPlan.Protocol;

namespace FallbackPlan.Protocol.Tests;

/// <summary>
/// A role is named as the verbs spell it, a spelling they read back as the
/// same role, and a role this build has never heard of by its number
/// (NFR-UX-002, ADR-0031 Amendment 109).
/// </summary>
/// <remarks>
/// A listing of the pairings is read beside the verbs that make them: the
/// role it names is what a person types to make another like it. A number
/// parses as no role, so a role a newer peer recorded is never taken for one
/// this build knows.
/// </remarks>
[TestClass]
public sealed class PeerRoleSpellingTests
{
    [TestMethod]
    [DataRow(PeerRole.StoresHere, "stores-here")]
    [DataRow(PeerRole.StoresForUs, "stores-for-us")]
    [DataRow(PeerRole.Both, "both")]
    public void EachRole_IsNamedAsTheVerbsSpellIt(PeerRole role, string spelled) =>
        Assert.AreEqual(spelled, PeerRoles.Name(role));

    [TestMethod]
    public void EveryRole_IsReadBackFromItsName()
    {
        foreach (var role in Enum.GetValues<PeerRole>())
        {
            Assert.IsTrue(PeerRoles.TryParse(PeerRoles.Name(role), out var parsed), role.ToString());
            Assert.AreEqual(role, parsed);
        }
    }

    [TestMethod]
    public void ARoleThisBuildHasNeverHeardOf_IsNamedByItsNumber_WhichIsReadAsNoRole()
    {
        Assert.AreEqual("9", PeerRoles.Name((PeerRole)9));
        Assert.IsFalse(PeerRoles.TryParse("9", out _));
    }
}
