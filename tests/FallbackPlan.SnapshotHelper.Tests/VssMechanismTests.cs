using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the VSS mechanism decides before it asks VSS anything (ADR-0072
/// Amendment 9; FR-SNP-017): it takes a VSS offer and no other, under the
/// kind <c>vss</c>; it names only the shadow copies it holds, since one it
/// does not hold went with the process that took it, so a helper starting
/// reaps nothing; and a release of a name it does not hold has nothing left
/// to release. Unprivileged, on Windows. What VSS does is
/// <see cref="VssVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[SupportedOSPlatform("windows")]
public sealed class VssMechanismTests
{
    private const string OnWindows = "VSS is Windows's, and its mechanism is Windows's";

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, OnWindows)]
    public void ItTakes_AVssOffer_AndNoOther_AsTheKindVss()
    {
        var mechanism = new VssMechanism();

        Assert.AreEqual("vss", mechanism.Kind);
        Assert.IsTrue(mechanism.Takes(new VolumeSnapshotOffer.Vss(@"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Btrfs(@"C:\")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Apfs("disk1s1")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.None("a network drive offers no volume snapshot; captures will be live")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, OnWindows)]
    public async Task HoldingNothing_ItNamesNothing_SoAHelperStartingReapsNothing()
    {
        var mechanism = new VssMechanism();

        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, OnWindows)]
    public async Task AReleaseOfANameItDoesNotHold_HasNothingToRelease()
    {
        var mechanism = new VssMechanism();

        await mechanism.ReleaseAsync("fallbackplan-20261210T000000Z-0badf00d", CancellationToken.None);

        Assert.IsNull(mechanism.ShadowCopyOf("fallbackplan-20261210T000000Z-0badf00d"));
    }
}
