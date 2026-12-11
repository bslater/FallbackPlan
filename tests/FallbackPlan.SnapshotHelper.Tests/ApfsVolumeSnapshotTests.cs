using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's APFS mechanism, taking and releasing real local snapshots
/// (ADR-0072 Amendment 14; FR-SNP-017). It asks <c>tmutil</c> for a local
/// snapshot of the data volume holding a folder, and mounts it read-only
/// beneath the helper's folder, answering the mount as the root and the
/// volume's mount point as the base, so a file written before the take reads
/// through it as it was though it has changed since, at the path a firmlink
/// reaches the volume by. It records the take by the keeper's name until it
/// is released; a release unmounts it and deletes the local snapshot, and
/// neither <c>mount</c>, <c>tmutil</c> nor the records list it again. A
/// mechanism started over records another left, as a helper started after
/// one that died is, names what it left and deletes it.
/// </summary>
/// <remarks>
/// Only root takes a local snapshot and mounts it. CI's root step runs these
/// on its macOS runner, and they are skipped elsewhere, saying why. They run
/// alone, since <c>tmutil</c> names a local snapshot by the second.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("macos")]
public sealed class ApfsVolumeSnapshotTests : IDisposable
{
    private const string Name = "fallbackplan-20261211T020000Z-0badf00d";

    private readonly string _folder = OperatingSystem.IsMacOS() ? ApfsVolume.NewFolder() : string.Empty;
    private readonly string _helper = RunningHelper.ShortDirectory();

    public void Dispose()
    {
        foreach (var folder in new[] { _folder, _helper }.Where(Directory.Exists))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException left)
            {
                Console.WriteLine($"left {folder}: {left.Message}");
            }
        }
    }

    [TestMethod]
    [ApfsCondition]
    public async Task Take_ReadsAFileAsItWasWhenTaken_ThroughTheMountItAnswers_AndAReleaseLeavesNeitherMountNorLocalSnapshot()
    {
        var file = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(file, "as it was");
        var volume = ApfsVolume.Describe(_folder);
        var before = await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!);
        var mechanism = new ApfsMechanism(_helper, new ProcessCommands());
        TakenVolumeSnapshot? taken = null;
        try
        {
            try
            {
                taken = await mechanism.TakeAsync(volume, Name, CancellationToken.None);
            }
            catch (IOException refused)
            {
                Console.WriteLine($"refused: {refused.Message}");
                Console.WriteLine(await ApfsVolume.DiagnoseAsync(volume.MountPoint!));
                throw;
            }

            File.WriteAllText(file, "as it is now");

            var made = (await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!)).Except(before).ToList();
            var mounted = await ApfsVolume.MountedAtAsync(taken.Root);
            Console.WriteLine($"made {string.Join(", ", made)}; mounted: {mounted}");
            Assert.AreEqual(volume.MountPoint, taken.Base, "a read path is relative to the volume's mount point");
            Assert.AreEqual(Path.Combine(_helper, "snapshots", Name), taken.Root, "mounted at the keeper's name beneath the helper's folder");
            SequenceAssert.AreEqual([Name], await mechanism.NamesAsync(CancellationToken.None));
            Assert.ContainsSingle(made, "one local snapshot of the volume, made by the take");
            Assert.IsNotNull(mounted, $"nothing is mounted at {taken.Root}");
            Assert.Contains("read-only", mounted, StringComparison.Ordinal);
            Assert.Contains("nobrowse", mounted, StringComparison.Ordinal);
            Assert.AreEqual("as it was", ApfsVolume.ReadThrough(file, taken.Root, taken.Base));
            Assert.AreEqual("as it is now", File.ReadAllText(file), "the volume itself is as it was left");

            var root = taken.Root;
            await mechanism.ReleaseAsync(Name, CancellationToken.None);
            taken = null;

            Assert.IsNull(await ApfsVolume.MountedAtAsync(root), "unmounted");
            Assert.IsFalse(Directory.Exists(root), "nor the folder it was mounted on");
            Assert.DoesNotContain(made[0], await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!), "the local snapshot is deleted");
            Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None), "nor recorded");
        }
        finally
        {
            if (taken is not null)
            {
                await mechanism.ReleaseAsync(Name, CancellationToken.None);
            }
        }
    }

    [TestMethod]
    [ApfsCondition]
    public async Task AMechanismStartedOverWhatAnotherLeft_NamesIt_AndItsReleaseUnmountsAndDeletesTheLocalSnapshot()
    {
        var volume = ApfsVolume.Describe(_folder);
        var before = await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!);
        var taken = await new ApfsMechanism(_helper, new ProcessCommands()).TakeAsync(volume, Name, CancellationToken.None);
        var made = Assert.ContainsSingle((await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!)).Except(before));

        // The first is gone without releasing, as a helper that died is.
        var next = new ApfsMechanism(_helper, new ProcessCommands());
        try
        {
            SequenceAssert.AreEqual([Name], await next.NamesAsync(CancellationToken.None));
        }
        finally
        {
            await next.ReleaseAsync(Name, CancellationToken.None);
        }

        Assert.IsNull(await ApfsVolume.MountedAtAsync(taken.Root), "unmounted");
        Assert.DoesNotContain(made, await ApfsVolume.LocalSnapshotsAsync(volume.MountPoint!), "the local snapshot is deleted");
        Assert.IsEmpty(await next.NamesAsync(CancellationToken.None));
    }
}
