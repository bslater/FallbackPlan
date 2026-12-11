using System.Runtime.Versioning;
using FallbackPlan.Filesystem;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through an LVM thin snapshot, the agent's real client and
/// provider asking the real helper with its LVM mechanism (ADR-0072
/// Amendment 17; FR-SNP-016, FR-SNP-017). The walk reads beneath the mount the
/// helper answered, so the backup captures a file as it was when the snapshot
/// was taken, though it changed before the walk, leaves out one made since,
/// records method 3, and releases what it took. A walk through an LVM snapshot
/// names each entry as the live walk does, so a second backup through a fresh
/// one, mounted as another device, reads no file left alone and finds one
/// renamed by its identity (NFR-PERF-003).
/// </summary>
/// <remarks>
/// It reads as the test's own account, root in CI's root step. Run as
/// <see cref="LvmVolumeSnapshotTests"/> are, and alone for their reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class LvmBackupTests
{
    [TestMethod]
    [LvmCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheSnapshotWasTaken_AndRecordsMethod3()
    {
        var volume = LvmVolume.NewVolume();
        var folder = Path.Combine(volume, "docs");
        Directory.CreateDirectory(folder);
        await using var helper = await LvmHelper.StartAsync();
        using var rig = new BackupRig();
        string? root = null;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[3_000]);
            var changing = new ThenChanging(helper.Provider(), taken =>
            {
                root = taken.Roots[0].Root.ReadPath;
                File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[4_000]);
                File.WriteAllText(Path.Combine(folder, "made-since.txt"), "after the snapshot");
            });

            var (published, id) = await rig.BackUpAsync(folder, changing);

            Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
            Assert.IsNotNull(root);
            Assert.StartsWith(Path.Combine(helper.Address, "lvm") + "/", root, StringComparison.Ordinal, "read beneath the helper's mount");
            Assert.EndsWith("/docs", root, StringComparison.Ordinal, "at the root's path beneath the logical volume's mount point");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the snapshot was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(folder, "notes.txt")).Length, "though it is not so now");
            Assert.IsNull(LvmVolume.MountedAt(Path.GetDirectoryName(root)!), $"released as the backup ended: {root}");
            Assert.IsEmpty(LvmVolume.Snapshots(volume));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            LvmVolume.Destroy(volume);
        }
    }

    [TestMethod]
    [LvmCondition]
    public async Task ASecondBackupThroughAFreshSnapshot_ReadsNoFileItDidNotChange_AndFindsAFileRenamed()
    {
        var volume = LvmVolume.NewVolume();
        await using var helper = await LvmHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            Directory.CreateDirectory(Path.Combine(volume, "docs"));
            File.WriteAllBytes(Path.Combine(volume, "a.bin"), Filler(40_000, 1));
            File.WriteAllBytes(Path.Combine(volume, "b.bin"), Filler(50_000, 2));
            File.WriteAllBytes(Path.Combine(volume, "docs", "c.bin"), Filler(60_000, 3));
            List<string> roots = [];
            void Observe(VolumeSnapshotSet set) => roots.Add(set.Roots[0].Root.ReadPath);

            // The first snapshot is held until the second is taken, so the two
            // are mounted at once, each as a device of its own.
            await using (var holding = new HoldingOn(helper.Provider()))
            {
                var (first, firstId) = await rig.BackUpAsync(volume, new ThenChanging(holding, Observe));
                Assert.AreEqual(150_000, first.BytesArchived);

                File.Move(Path.Combine(volume, "b.bin"), Path.Combine(volume, "renamed.bin"));
                var (second, secondId) = await rig.BackUpAsync(volume, new ThenChanging(helper.Provider(), Observe), prior: firstId);

                Assert.AreEqual(
                    (byte)ConsistencyMethod.FilesystemSnapshot,
                    rig.Catalogue.EnumerateSnapshots().Single(snapshot => snapshot.SnapshotId.Span.SequenceEqual(secondId)).ConsistencyMethod);
                Assert.AreEqual(3, second.FileCount);
                Assert.AreEqual(2, second.FilesReused, "the two left alone are taken as they were");
                Assert.AreEqual(0, second.BytesArchived, "and the one renamed is found by its identity: no file is read");
                Assert.AreEqual(50_000UL, rig.Catalogue.LookupPath(secondId, "renamed.bin")?.LogicalLength);
            }

            Assert.HasCount(2, roots);
            Assert.AreNotEqual(roots[0], roots[1], "two snapshots, each read beneath its own mount");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            LvmVolume.Destroy(volume);
        }
    }

    private static byte[] Filler(int length, byte seed)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)(seed + (i * 31));
        }

        return bytes;
    }
}
