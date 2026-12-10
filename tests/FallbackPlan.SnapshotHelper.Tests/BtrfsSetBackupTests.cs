using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.Diagnostics;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A set's setting to capture through a volume snapshot, end to end
/// (FR-SNP-018, ADR-0072 Amendment 6; FR-SNP-016): a set declared with it,
/// its root a Btrfs subvolume, backed up by the service's own runner with a
/// helper listening, is read through a volume snapshot and records 3. A file
/// changed after the volume snapshot was taken and before the walk is
/// captured as it was when it was taken, and one made in that moment is not
/// captured at all. The same set without the setting reads the change live
/// and records 1, the helper listening all the same. With the setting and no
/// helper listening, the backup reads live, records 1, completes, and says
/// why in its job's detail and in the log (event 2037).
/// </summary>
/// <remarks>
/// Root's, on CI's Btrfs file system, and alone, as
/// <see cref="BtrfsVolumeSnapshotTests"/> are and for its reason. The helper
/// runs in this process, as <see cref="BtrfsBackupTests"/> starts it, at an
/// address of its own the service is told to ask.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class BtrfsSetBackupTests
{
    private const int RootReadLive = 2037;

    [TestMethod]
    [BtrfsCondition]
    public async Task ASetThatAsks_IsBackedUpThroughAVolumeSnapshot_CapturingAFileAsItWasWhenItWasTaken_AndRecords3()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var helper = await BtrfsHelper.StartAsync();
        try
        {
            File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[3_000]);
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: true, helper.Address, ChangingBeforeTheWalk(subvolume));

            var outcome = await rig.BackUpAsync();

            var snapshot = await rig.OnlySnapshotAsync();
            Assert.AreEqual((byte)ConsistencyMethod.FilesystemSnapshot, snapshot.ConsistencyMethod);
            Assert.AreEqual(3_000UL, await rig.LengthAsync(snapshot.SnapshotId, "notes.txt"), "as it was when the volume snapshot was taken");
            Assert.IsNull(await rig.LengthAsync(snapshot.SnapshotId, "made-since.txt"));
            Assert.AreEqual(4_000, new FileInfo(Path.Combine(subvolume, "notes.txt")).Length, "though it is not so now");
            Assert.AreEqual("1 file(s), 0 unchanged", outcome.Detail, "read through a volume snapshot, it says nothing more");
            Assert.DoesNotContain(record => record.EventId == RootReadLive, rig.Records());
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
    public async Task TheSameSet_NotAsking_IsReadLive_WithTheHelperListening_AndRecords1()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var helper = await BtrfsHelper.StartAsync();
        try
        {
            File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[3_000]);
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: false, helper.Address, ChangingBeforeTheWalk(subvolume));

            var outcome = await rig.BackUpAsync();

            var snapshot = await rig.OnlySnapshotAsync();
            Assert.AreEqual((byte)ConsistencyMethod.Live, snapshot.ConsistencyMethod);
            Assert.AreEqual(4_000UL, await rig.LengthAsync(snapshot.SnapshotId, "notes.txt"), "read live, as it is when the walk reads it");
            Assert.IsNotNull(await rig.LengthAsync(snapshot.SnapshotId, "made-since.txt"));
            Assert.AreEqual("2 file(s), 0 unchanged", outcome.Detail);
            Assert.DoesNotContain(record => record.EventId == RootReadLive, rig.Records(), "a set that did not ask is not told why");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task ASetThatAsks_WithNoHelperListening_IsReadLive_Records1_AndSaysWhy()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var nowhere = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        try
        {
            File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[3_000]);
            await using var rig = await ServiceRig.StartAsync(subvolume, asks: true, nowhere);

            var outcome = await rig.BackUpAsync();

            var why = SnapshotHelperUnavailableException.NoHelper().Message;
            Assert.AreEqual((byte)ConsistencyMethod.Live, (await rig.OnlySnapshotAsync()).ConsistencyMethod);
            Assert.AreEqual($"1 file(s), 0 unchanged; read live: {why}", outcome.Detail, "it ran, and says why it read live");
            var logged = Assert.ContainsSingle(record => record.EventId == RootReadLive, rig.Records());
            Assert.AreEqual(why, Value(logged, "Reason"));
            Assert.AreEqual(subvolume, Value(logged, "Path"));
        }
        finally
        {
            BtrfsVolume.Delete(subvolume);
        }
    }

    /// <summary>
    /// Wraps a backup's source so that, once its volume snapshots are taken
    /// and before either walk reads a root, the subvolume's file changes and
    /// a file is made beside it.
    /// </summary>
    private static Func<IFileSystemSource, IFileSystemSource> ChangingBeforeTheWalk(string subvolume) =>
        source => new BeforeTheWalk(source, () =>
        {
            File.WriteAllBytes(Path.Combine(subvolume, "notes.txt"), new byte[4_000]);
            File.WriteAllText(Path.Combine(subvolume, "made-since.txt"), "after the volume snapshot");
        });

    private static string? Value(LogRecord record, string key) =>
        record.Values.Single(value => value.Key == key).Value?.ToString();
}
