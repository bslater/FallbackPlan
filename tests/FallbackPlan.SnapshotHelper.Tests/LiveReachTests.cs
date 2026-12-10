using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The rule that keeps a volume snapshot from showing anyone more than the
/// live tree does (ADR-0072 Amendment 4; FR-SNP-017, NFR-SEC-009): the helper
/// shows one where every account may reach it, so it takes one only of a
/// volume whose root every account may reach live. Each folder above the root
/// must let its owner, its group and everyone else search it, and carry no
/// access list, which could refuse an account its mode admits.
/// </summary>
[TestClass]
public sealed class LiveReachTests
{
    private const uint Directory = 0x4000;

    [TestMethod]
    [DataRow(0x1EDu, false, true, DisplayName = "0755 passes everyone")]
    [DataRow(0x1C9u, false, true, DisplayName = "0711 passes everyone, though only its owner lists it")]
    [DataRow(0x3FFu, false, true, DisplayName = "1777, as the temporary directory is, passes everyone")]
    [DataRow(0x1E8u, false, false, DisplayName = "0750 stops everyone outside its group")]
    [DataRow(0x1C0u, false, false, DisplayName = "0700 stops everyone but its owner")]
    [DataRow(0x1ADu, false, false, DisplayName = "0655 stops its own owner")]
    [DataRow(0x1C5u, false, false, DisplayName = "0705 stops its group")]
    [DataRow(0x1EDu, true, false, DisplayName = "0755 with an access list may stop an account it names")]
    public void AFolder_PassesEveryone_OnlyWhereItsModeLetsEachClassSearchIt_AndItCarriesNoAccessList(
        uint permissions, bool accessList, bool passes)
    {
        Assert.AreEqual(passes, LiveReach.PassesEveryone(Directory | permissions, accessList));
    }

    [TestMethod]
    public void SomethingOtherThanAFolder_PassesNobody()
    {
        Assert.IsFalse(LiveReach.PassesEveryone(0xA000 | 0x1FFu, accessList: false), "a link is no folder to pass");
    }

    [TestMethod]
    public void EveryFolderAboveTheRoot_IsJudged_FromTheTopDown_AndTheFirstThatStopsOneIsNamed()
    {
        List<string> asked = [];
        var folders = new Dictionary<string, (uint, bool)>(StringComparer.Ordinal)
        {
            ["/"] = (Directory | 0x1ED, false),
            ["/home"] = (Directory | 0x1ED, false),
            ["/home/someone"] = (Directory | 0x1C0, false),
            ["/home/someone/vm"] = (Directory | 0x1C0, false),
        };

        var why = LiveReach.WhyNot("/home/someone/vm/disks", folder =>
        {
            asked.Add(folder);
            return folders[folder];
        });

        Assert.IsNotNull(why);
        Assert.Contains("'/home/someone'", why, StringComparison.Ordinal);
        Assert.Contains("'/home/someone/vm/disks'", why, StringComparison.Ordinal);
        SequenceAssert.AreEqual(["/", "/home", "/home/someone"], asked);
    }

    [TestMethod]
    public void ARootEveryFolderAboveWhichPassesEveryone_IsReached_WhateverItsOwnMode()
    {
        // The root's own mode is copied into its volume snapshot, and stops
        // there whom it stops here.
        List<string> asked = [];

        var why = LiveReach.WhyNot("/srv/data", folder =>
        {
            asked.Add(folder);
            return (Directory | 0x1ED, false);
        });

        Assert.IsNull(why);
        SequenceAssert.AreEqual(["/", "/srv"], asked);
    }

    [TestMethod]
    public void TheTopOfTheTree_HasNothingAboveIt_AndIsReached()
    {
        Assert.IsNull(LiveReach.WhyNot("/", _ => throw new AssertFailedException("nothing is above the top")));
    }

    [TestMethod]
    public void AFolderThatCannotBeStated_StopsTheTake()
    {
        var why = LiveReach.WhyNot("/mnt/data/vm", folder => folder == "/mnt" ? null : (Directory | 0x1ED, false));

        Assert.IsNotNull(why);
        Assert.Contains("'/mnt'", why, StringComparison.Ordinal);
    }
}
