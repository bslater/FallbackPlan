using System.Runtime.Versioning;
using FallbackPlan.Filesystem;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through a ZFS snapshot, the agent's real client and provider
/// asking the real helper with its ZFS mechanism (ADR-0072 Amendment 15;
/// FR-SNP-016, FR-SNP-017). The walk reads beneath the mount the helper
/// answered, so the backup captures a file as it was when the snapshot was
/// taken, though it changed before the walk, leaves out one made since,
/// records method 3, and releases what it took. A walk through a ZFS snapshot
/// names each entry as the live walk does, so a second backup through a fresh
/// one, mounted as another device, reads no file left alone and finds one
/// renamed by its identity (NFR-PERF-003). A dataset mounted beneath the
/// root is recorded as a live backup records it, the same on the next run,
/// and nothing of the folder its mount covers (ADR-0072 Amendment 16).
/// </summary>
/// <remarks>
/// It reads as the test's own account, root in CI's root step. Run as
/// <see cref="ZfsVolumeSnapshotTests"/> are, and alone for their reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class ZfsBackupTests
{
    [TestMethod]
    [ZfsCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheSnapshotWasTaken_AndRecordsMethod3()
    {
        var dataset = ZfsVolume.NewDataset();
        var folder = Path.Combine(dataset, "docs");
        Directory.CreateDirectory(folder);
        await using var helper = await ZfsHelper.StartAsync();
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
            Assert.StartsWith(Path.Combine(helper.Address, "zfs") + "/", root, StringComparison.Ordinal, "read beneath the helper's mount");
            Assert.EndsWith("/docs", root, StringComparison.Ordinal, "at the root's path beneath the dataset's mount point");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the snapshot was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(folder, "notes.txt")).Length, "though it is not so now");
            Assert.IsNull(ZfsVolume.MountedAt(Path.GetDirectoryName(root)!), $"released as the backup ended: {root}");
            Assert.IsEmpty(ZfsVolume.Snapshots(dataset));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task ASecondBackupThroughAFreshSnapshot_ReadsNoFileItDidNotChange_AndFindsAFileRenamed()
    {
        var dataset = ZfsVolume.NewDataset();
        await using var helper = await ZfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            Directory.CreateDirectory(Path.Combine(dataset, "docs"));
            File.WriteAllBytes(Path.Combine(dataset, "a.bin"), Filler(40_000, 1));
            File.WriteAllBytes(Path.Combine(dataset, "b.bin"), Filler(50_000, 2));
            File.WriteAllBytes(Path.Combine(dataset, "docs", "c.bin"), Filler(60_000, 3));
            List<string> roots = [];
            void Observe(VolumeSnapshotSet set) => roots.Add(set.Roots[0].Root.ReadPath);

            // The first snapshot is held until the second is taken, so the two
            // are mounted at once, each as a device of its own.
            await using (var holding = new HoldingOn(helper.Provider()))
            {
                var (first, firstId) = await rig.BackUpAsync(dataset, new ThenChanging(holding, Observe));
                Assert.AreEqual(150_000, first.BytesArchived);

                File.Move(Path.Combine(dataset, "b.bin"), Path.Combine(dataset, "renamed.bin"));
                var (second, secondId) = await rig.BackUpAsync(dataset, new ThenChanging(helper.Provider(), Observe), prior: firstId);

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
            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task ADatasetMountedBeneathTheRoot_IsRecordedAsALiveBackupRecordsIt_RunAfterRun()
    {
        var dataset = ZfsVolume.NewDataset();
        var name = $"t-{Guid.NewGuid().ToString("N")[..12]}";

        // A file in the folder before a dataset is mounted over it: the
        // snapshot of the outer dataset holds it, and no live walk sees it.
        Directory.CreateDirectory(Path.Combine(dataset, name));
        File.WriteAllText(Path.Combine(dataset, name, "covered.txt"), "beneath the mount");
        ZfsVolume.Run(ZfsMechanism.Zfs, "create", $"{ZfsVolume.DatasetOf(dataset)}/{name}");
        var inner = Path.Combine(dataset, name);
        await using var helper = await ZfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            File.WriteAllText(Path.Combine(dataset, "notes.txt"), "a file");
            File.WriteAllText(Path.Combine(inner, "inside.txt"), "beyond the boundary");

            var (_, live) = await rig.BackUpAsync(dataset, LiveCapture.Instance);
            var (first, firstId) = await rig.BackUpAsync(dataset, helper.Provider());
            var (second, secondId) = await rig.BackUpAsync(dataset, helper.Provider());

            var asLive = rig.Catalogue.LookupPath(live, name);
            Assert.IsNotNull(asLive);
            Assert.AreEqual(asLive.ObjectId, rig.Catalogue.LookupPath(firstId, name)?.ObjectId, "recorded as the live backup records it");
            Assert.AreEqual(asLive.ObjectId, rig.Catalogue.LookupPath(secondId, name)?.ObjectId, "and the same the next time");
            Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId, "so no tree above it is written again");
            foreach (var id in new[] { live, firstId, secondId })
            {
                Assert.IsNull(rig.Catalogue.LookupPath(id, $"{name}/inside.txt"), "nothing beyond the boundary, either way");
                Assert.IsNull(rig.Catalogue.LookupPath(id, $"{name}/covered.txt"), "nor what the mount covers");
            }
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            ZfsVolume.Destroy(dataset);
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
