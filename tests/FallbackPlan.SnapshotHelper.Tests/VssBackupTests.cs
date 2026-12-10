using System.Runtime.Versioning;
using FallbackPlan.Filesystem;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through a shadow copy, the agent's real client and provider
/// asking the real helper with its VSS mechanism (ADR-0072 Amendment 9;
/// FR-SNP-016, FR-SNP-017). Both walks read the folder beneath the shadow
/// copy's device, so the backup captures a file as it was when the shadow
/// copy was taken, though it changed before the walk, leaves out one made
/// since, records method 2, and releases what it took.
/// </summary>
/// <remarks>
/// It reads as the test's own elevated account. Whether the agent's own
/// account, a service's virtual account, reads through the device is step
/// 5b's question, and so is whether a second backup finds a file unchanged by
/// its identity (NFR-PERF-003), which this does not establish. Run as
/// <see cref="VssVolumeSnapshotTests"/> are, and alone for their reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class VssBackupTests
{
    [TestMethod]
    [VssCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheShadowCopyWasTaken_AndRecordsMethod2()
    {
        var folder = VssVolume.NewFolder();
        await using var helper = await VssHelper.StartAsync();
        using var rig = new BackupRig();
        string? root = null;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[3_000]);
            var changing = new ThenChanging(helper.Provider(), taken =>
            {
                root = taken.Roots[0].Root.ReadPath;
                File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[4_000]);
                File.WriteAllText(Path.Combine(folder, "made-since.txt"), "after the shadow copy");
            });

            var (published, id) = await rig.BackUpAsync(folder, changing);

            Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
            Assert.IsNotNull(root);
            Assert.StartsWith(@"\\?\FallbackPlan-ShadowCopy-", root, StringComparison.Ordinal, "read beneath the shadow copy's name");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.Vss, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the shadow copy was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(folder, "notes.txt")).Length, "though it is not so now");
            Assert.IsFalse(Directory.Exists(root), $"released as the backup ended: {root}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
