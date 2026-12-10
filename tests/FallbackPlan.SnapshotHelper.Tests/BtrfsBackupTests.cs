using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Repository;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A backup read through a Btrfs volume snapshot, the agent's real client and
/// provider asking the real helper (ADR-0072 Amendment 4; FR-SNP-016,
/// NFR-PERF-003). It captures a file as it was when the volume snapshot was
/// taken, though it changed before the walk, and records method 3. A walk
/// through a volume snapshot names every entry as the live walk names it: the
/// declared subvolume's device and the inode number the volume snapshot kept,
/// and a nested subvolume, which the volume snapshot holds as an empty
/// placeholder, as the live folder with its boundary. So a second backup
/// through a fresh volume snapshot reads no file it did not change and finds a
/// file renamed, and a nested subvolume is recorded as a live backup records
/// it, the same run after run.
/// </summary>
/// <remarks>
/// Root's, on CI's Btrfs file system, and alone, as
/// <see cref="BtrfsVolumeSnapshotTests"/> are and for its reason.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class BtrfsBackupTests
{
    [TestMethod]
    [BtrfsCondition]
    public async Task ABackupThroughTheHelper_CapturesAFileAsItWasWhenTheVolumeSnapshotWasTaken_AndRecordsMethod3()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        await using var helper = await BtrfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[3_000]);
            var changing = new ThenChanging(helper.Provider(), _ =>
            {
                File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[4_000]);
                File.WriteAllText(Path.Combine(subvolume, "made-since.txt"), "after the volume snapshot");
            });

            var (_, id) = await rig.BackUpAsync(subvolume, changing);

            var snapshot = Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots());
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "as it was when the volume snapshot was taken");
            Assert.IsNull(rig.Catalogue.LookupPath(id, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(subvolume, "notes.txt")).Length, "though it is not so now");
            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames, "released as the backup ended");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task ASecondBackupThroughAFreshVolumeSnapshot_ReadsNoFileItDidNotChange_AndFindsAFileRenamed()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        await using var helper = await BtrfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            Directory.CreateDirectory(Path.Combine(subvolume, "docs"));
            File.WriteAllBytes(Path.Combine(subvolume, "a.bin"), Filler(40_000, 1));
            File.WriteAllBytes(Path.Combine(subvolume, "b.bin"), Filler(50_000, 2));
            File.WriteAllBytes(Path.Combine(subvolume, "docs", "c.bin"), Filler(60_000, 3));
            List<ulong> devices = [];
            void Observe(VolumeSnapshotSet set) => devices.Add(BtrfsVolume.Device(set.Roots[0].Root.ReadPath));

            // The first volume snapshot is held until the second is taken, so
            // the kernel cannot give the second the number the first frees.
            await using (var holding = new HoldingOn(helper.Provider()))
            {
                var (first, firstId) = await rig.BackUpAsync(subvolume, new ThenChanging(holding, Observe));
                Assert.AreEqual(150_000, first.BytesArchived);

                File.Move(Path.Combine(subvolume, "b.bin"), Path.Combine(subvolume, "renamed.bin"));
                var (second, secondId) = await rig.BackUpAsync(subvolume, new ThenChanging(helper.Provider(), Observe), prior: firstId);
                Check(second, secondId);
            }

            Assert.HasCount(2, devices);
            Assert.AreNotEqual(devices[0], devices[1], "two volume snapshots, two devices");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }

        void Check(PublishedTreeSnapshot second, byte[] secondId)
        {
            Assert.AreEqual(
                (byte)ConsistencyMethod.FilesystemSnapshot,
                rig.Catalogue.EnumerateSnapshots().Single(snapshot => snapshot.SnapshotId.Span.SequenceEqual(secondId)).ConsistencyMethod);
            Assert.AreEqual(3, second.FileCount);
            Assert.AreEqual(2, second.FilesReused, "the two left alone are taken as they were");
            Assert.AreEqual(0, second.BytesArchived, "and the one renamed is found by its identity: no file is read");
            Assert.AreEqual(50_000UL, rig.Catalogue.LookupPath(secondId, "renamed.bin")?.LogicalLength);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task AWalkThroughAVolumeSnapshot_NamesEveryEntryAsTheLiveWalkDoes_ANestedSubvolumeIncluded()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var nested = BtrfsVolume.NewSubvolume(subvolume);
        await using var helper = await BtrfsHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(subvolume, "notes.txt"), "a file");
            File.WriteAllText(Path.Combine(nested, "inside.txt"), "beyond the boundary");
            Directory.CreateDirectory(Path.Combine(subvolume, "docs"));
            File.WriteAllText(Path.Combine(subvolume, "docs", "plan.txt"), "another");
            var taken = await helper.TakeAsync(subvolume);
            var source = new LocalFileSystemSource();

            var through = await EntriesAsync(source, taken.Root, new ScanOptions { DeclaredRoot = subvolume });
            var live = await EntriesAsync(source, subvolume, new ScanOptions());

            SequenceAssert.AreEqual(live.Keys, through.Keys);
            Assert.DoesNotContain($"{Path.GetFileName(nested)}/inside.txt", through.Keys, "neither walk crosses into the nested subvolume");
            var snapshotDevice = BtrfsVolume.Device(taken.Root);
            foreach (var (path, entry) in through)
            {
                var expected = live[path];
                Assert.AreEqual(expected.Identity?.Device, entry.Identity?.Device, $"'{path}' names the live device");
                Assert.AreEqual(expected.Identity?.FileId, entry.Identity?.FileId, $"'{path}' keeps its inode number");
                Assert.AreEqual(expected.Metadata.ModifiedAt, entry.Metadata.ModifiedAt, $"'{path}' keeps its modification time");
                Assert.AreEqual(string.Join('|', expected.Diagnostics), string.Join('|', entry.Diagnostics), $"'{path}' says what the live walk says of it");
            }

            var placeholder = through[Path.GetFileName(nested)];
            Assert.AreEqual(BtrfsVolume.Device(nested), placeholder.Identity?.Device, "the nested subvolume as it is live, not its placeholder");
            Assert.AreEqual(live[Path.GetFileName(nested)].Metadata.AccessedAt, placeholder.Metadata.AccessedAt);
            Assert.AreEqual(live[Path.GetFileName(nested)].Metadata.CreatedAt, placeholder.Metadata.CreatedAt);
            Assert.AreEqual(snapshotDevice, through["notes.txt"].ReadDevice, "the device read is kept beside the identity");

            // Gone from the declared tree since, it is recorded at the
            // boundary as the volume snapshot holds it, on its own device.
            BtrfsVolume.Delete(nested);
            var gone = (await EntriesAsync(source, taken.Root, new ScanOptions { DeclaredRoot = subvolume }))[Path.GetFileName(nested)];
            Assert.AreEqual(BtrfsVolume.Device(Path.Combine(taken.Root, Path.GetFileName(nested))), gone.Identity?.Device);
            Assert.AreEqual(2UL, gone.Identity?.FileId);
            Assert.IsNull(gone.ReadDevice);
            Assert.AreEqual("mount-boundary: btrfs", gone.Diagnostics[^1]);

            await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume, nested);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task ANestedSubvolume_IsRecordedAsALiveBackupRecordsIt_RunAfterRun()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var nested = BtrfsVolume.NewSubvolume(subvolume);
        var name = Path.GetFileName(nested);
        await using var helper = await BtrfsHelper.StartAsync();
        using var rig = new BackupRig();
        try
        {
            File.WriteAllText(Path.Combine(subvolume, "notes.txt"), "a file");
            File.WriteAllText(Path.Combine(nested, "inside.txt"), "beyond the boundary");

            var (_, live) = await rig.BackUpAsync(subvolume, LiveCapture.Instance);
            var (first, firstId) = await rig.BackUpAsync(subvolume, helper.Provider());

            // A second volume snapshot looks its placeholder up afresh, at
            // another time.
            await Task.Delay(TimeSpan.FromSeconds(1.1));
            var (second, secondId) = await rig.BackUpAsync(subvolume, helper.Provider());

            var asLive = rig.Catalogue.LookupPath(live, name);
            Assert.IsNotNull(asLive);
            Assert.AreEqual(asLive.ObjectId, rig.Catalogue.LookupPath(firstId, name)?.ObjectId, "recorded as the live backup records it");
            Assert.AreEqual(asLive.ObjectId, rig.Catalogue.LookupPath(secondId, name)?.ObjectId, "and the same the next time");
            Assert.AreEqual(first.RootTreeObjectId, second.RootTreeObjectId, "so no tree above it is written again");
            foreach (var id in new[] { live, firstId, secondId })
            {
                Assert.IsNull(rig.Catalogue.LookupPath(id, $"{name}/inside.txt"), "nothing beyond the boundary, either way");
            }
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume, nested);
        }
    }

    /// <summary>Every entry a walk emits, the root's included, by its path relative to the root, in the walk's order.</summary>
    private static async Task<Dictionary<string, ScanEntry>> EntriesAsync(LocalFileSystemSource source, string root, ScanOptions options)
    {
        Dictionary<string, ScanEntry> entries = new(StringComparer.Ordinal);
        await foreach (var scanEvent in source.ScanAsync(root, options, CancellationToken.None))
        {
            switch (scanEvent)
            {
                case ScanEvent.EnterDirectory enter:
                    entries[enter.Entry.RelativePath] = enter.Entry;
                    break;
                case ScanEvent.Leaf leaf:
                    entries[leaf.Entry.RelativePath] = leaf.Entry with { ContentHandle = null };
                    break;
                case ScanEvent.Failure failure:
                    Assert.Fail($"{failure.Detail.RelativePath}: {failure.Detail.Detail}");
                    break;
                default:
                    break;
            }
        }

        return entries;
    }

    private static byte[] Filler(int length, byte seed)
    {
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)((seed * 131) + (index * 31) + (index >> 9));
        }

        return bytes;
    }
}
