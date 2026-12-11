using System.Runtime.Versioning;
using FallbackPlan.Filesystem;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through an APFS local snapshot, the agent's real client and
/// provider asking the real helper with its APFS mechanism (ADR-0072
/// Amendment 14; FR-SNP-016, FR-SNP-017). Both walks read the folder beneath
/// the mount the helper answered, at the path a firmlink reaches the data
/// volume by, so the backup captures a file as it was when the local snapshot
/// was taken, though it changed before the walk, leaves out one made since,
/// records method 3, and releases what it took. A walk through a local
/// snapshot names each entry as the live walk does, so a second backup
/// through a fresh one, mounted as another device, reads no file left alone
/// and finds one renamed by its identity (NFR-PERF-003). A root declared
/// beneath <c>/tmp</c>, a link on the system volume, is read where the link
/// leads on the data volume's local snapshot.
/// </summary>
/// <remarks>
/// It reads as the test's own account, root in CI's root step. Run as
/// <see cref="ApfsVolumeSnapshotTests"/> are, and alone for their reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("macos")]
public sealed class ApfsBackupTests
{
    [TestMethod]
    [ApfsCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheLocalSnapshotWasTaken_AndRecordsMethod3()
    {
        var folder = ApfsVolume.NewFolder();
        await using var helper = await ApfsHelper.StartAsync();
        using var rig = new BackupRig();
        string? root = null;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[3_000]);
            var changing = new ThenChanging(helper.Provider(), taken =>
            {
                root = taken.Roots[0].Root.ReadPath;
                File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[4_000]);
                File.WriteAllText(Path.Combine(folder, "made-since.txt"), "after the local snapshot");
            });

            var (published, id) = await rig.BackUpAsync(folder, changing);

            Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
            Assert.IsNotNull(root);
            Assert.StartsWith(Path.Combine(helper.Address, "snapshots") + "/", root, StringComparison.Ordinal, "read beneath the helper's mount");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the local snapshot was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(folder, "notes.txt")).Length, "though it is not so now");
            Assert.IsNull(await ApfsVolume.MountedAtAsync(Path.GetDirectoryName(root)!), $"released as the backup ended: {root}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [ApfsCondition]
    public async Task ASecondBackupThroughAFreshLocalSnapshot_ReadsNoFileItDidNotChange_AndFindsAFileRenamed()
    {
        var folder = ApfsVolume.NewFolder();
        await using var helper = await ApfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "docs"));
            File.WriteAllBytes(Path.Combine(folder, "a.bin"), Filler(40_000, 1));
            File.WriteAllBytes(Path.Combine(folder, "b.bin"), Filler(50_000, 2));
            File.WriteAllBytes(Path.Combine(folder, "docs", "c.bin"), Filler(60_000, 3));
            List<string> roots = [];
            void Observe(VolumeSnapshotSet set) => roots.Add(set.Roots[0].Root.ReadPath);

            // The first local snapshot is held until the second is taken, so
            // the two are mounted at once, each as a device of its own.
            await using (var holding = new HoldingOn(helper.Provider()))
            {
                var (first, firstId) = await rig.BackUpAsync(folder, new ThenChanging(holding, Observe));
                Assert.AreEqual(150_000, first.BytesArchived);

                File.Move(Path.Combine(folder, "b.bin"), Path.Combine(folder, "renamed.bin"));
                var (second, secondId) = await rig.BackUpAsync(folder, new ThenChanging(helper.Provider(), Observe), prior: firstId);

                Assert.AreEqual(
                    (byte)ConsistencyMethod.FilesystemSnapshot,
                    rig.Catalogue.EnumerateSnapshots().Single(snapshot => snapshot.SnapshotId.Span.SequenceEqual(secondId)).ConsistencyMethod);
                Assert.AreEqual(3, second.FileCount);
                Assert.AreEqual(2, second.FilesReused, "the two left alone are taken as they were");
                Assert.AreEqual(0, second.BytesArchived, "and the one renamed is found by its identity: no file is read");
                Assert.AreEqual(50_000UL, rig.Catalogue.LookupPath(secondId, "renamed.bin")?.LogicalLength);
            }

            Assert.HasCount(2, roots);
            Assert.AreNotEqual(roots[0], roots[1], "two local snapshots, each read beneath its own mount");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [ApfsCondition]
    public async Task ARootDeclaredBeneathALink_IsReadWhereTheLinkLeads_OnTheLocalSnapshot()
    {
        var folder = ApfsVolume.NewFolder();
        var declared = Path.Combine("/tmp", Path.GetFileName(folder));
        await using var helper = await ApfsHelper.StartAsync();
        using var rig = new BackupRig();
        string? root = null;
        try
        {
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "as it was");
            var changing = new ThenChanging(helper.Provider(), taken =>
            {
                root = taken.Roots[0].Root.ReadPath;
                File.WriteAllText(Path.Combine(folder, "notes.txt"), "as it is now, and longer");
            });

            var (published, id) = await rig.BackUpAsync(declared, changing);

            Assert.IsEmpty(published.ReadLiveBecause, string.Join("; ", published.ReadLiveBecause));
            Assert.IsNotNull(root);
            Assert.EndsWith("/private" + declared, root, StringComparison.Ordinal, "where /tmp leads on the data volume");
            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual((ulong)"as it was".Length, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the local snapshot was taken");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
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
