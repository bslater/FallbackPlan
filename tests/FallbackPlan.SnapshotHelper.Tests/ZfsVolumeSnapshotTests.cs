using System.Runtime.Versioning;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's ZFS mechanism on a real pool (ADR-0072 Amendment 15;
/// FR-SNP-017). It snapshots the dataset holding the path it is asked for,
/// marked with the helper's own property, and shows the snapshot read-only,
/// running nothing, taking no device and honouring no set-user bit, beneath
/// its own folder, holding the files as they were; nothing appears in the
/// dataset's tree. It destroys the snapshot on release and as it stops, and
/// as it starts it destroys every one of its prefix and its mark a helper
/// before it left, shown or not, and no other: neither another prefix nor a
/// snapshot of its prefix a person took. The host the helper runs as takes
/// one with it.
/// </summary>
/// <remarks>
/// Only root takes a ZFS snapshot and mounts it, so these run in CI's root
/// step on the pool it makes on a file, and are skipped elsewhere. They run
/// alone: every helper reaps, as it starts, whatever snapshot of its prefix
/// and mark the machine holds, and one pool is shared by all of them.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class ZfsVolumeSnapshotTests
{
    [TestMethod]
    [ZfsCondition]
    public async Task Take_SnapshotsTheDataset_Marked_AndShowsItReadOnly_UntilReleased()
    {
        var dataset = ZfsVolume.NewDataset();
        await using var helper = await ZfsHelper.StartAsync();
        try
        {
            Directory.CreateDirectory(Path.Combine(dataset, "docs"));
            File.WriteAllText(Path.Combine(dataset, "docs", "notes.txt"), "as it was");

            var taken = await helper.TakeAsync(Path.Combine(dataset, "docs"));
            File.WriteAllText(Path.Combine(dataset, "docs", "notes.txt"), "as it is now");

            Assert.AreEqual(dataset, taken.Base, "a read path is relative to the dataset's mount point");
            Assert.AreEqual(helper.Shown(taken.Name), taken.Root);
            Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "docs", "notes.txt")));
            Assert.AreNotEqual(ZfsVolume.Device(dataset), ZfsVolume.Device(taken.Root), "a snapshot is shown as a device of its own");
            Assert.AreEqual("taken", ZfsVolume.MarkOf($"{ZfsVolume.DatasetOf(dataset)}@{taken.Name}"), "marked as the helper's");
            Assert.IsFalse(Directory.Exists(Path.Combine(taken.Root, ".zfs")), "a snapshot mounted by name holds no control folder of its own");

            var shown = ZfsVolume.MountedAt(taken.Root);
            Assert.IsNotNull(shown, "shown by a mount of its own");
            foreach (var option in new[] { "ro", "nosuid", "nodev", "noexec" })
            {
                Assert.Contains(option, shown.Split(','), $"shown {option}");
            }

            Assert.ThrowsExactly<IOException>(
                () => File.WriteAllText(Path.Combine(taken.Root, "docs", "written-since.txt"), "no"),
                "a snapshot is read-only");
            // Nothing appears in the dataset's tree.
            SequenceAssert.AreEqual(["docs"], Directory.EnumerateFileSystemEntries(dataset).Select(Path.GetFileName));

            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));

            Assert.IsNull(ZfsVolume.MountedAt(taken.Root), "no longer shown");
            Assert.IsFalse(Directory.Exists(taken.Root));
            Assert.IsEmpty(ZfsVolume.Snapshots(dataset), "and destroyed");
            Assert.AreEqual("as it is now", File.ReadAllText(Path.Combine(dataset, "docs", "notes.txt")));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task Release_DestroysTheSnapshotItNames_AndNoOther()
    {
        const string Theirs = "daily-20261210";
        var dataset = ZfsVolume.NewDataset();
        await using var helper = await ZfsHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(dataset, "notes.txt"), "held twice");
            ZfsVolume.Run(ZfsMechanism.Zfs, "snapshot", $"{ZfsVolume.DatasetOf(dataset)}@{Theirs}");
            var first = await helper.TakeAsync(dataset);
            var second = await helper.TakeAsync(dataset);

            await helper.Client().AskAsync(new HelperMessage.Release(first.Name), CancellationToken.None);

            Assert.IsFalse(Directory.Exists(first.Root));
            Assert.AreEqual("held twice", File.ReadAllText(Path.Combine(second.Root, "notes.txt")), "the other is still shown");
            SequenceAssert.AreEqual([Theirs, second.Name], ZfsVolume.Snapshots(dataset));

            await helper.Client().AskAsync(new HelperMessage.Release(second.Name), CancellationToken.None);

            // A snapshot a person took is kept.
            SequenceAssert.AreEqual([Theirs], ZfsVolume.Snapshots(dataset));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task Start_DestroysWhatAHelperBeforeItLeft_ShownOrNot_AndKeepsAnotherPrefix_AndAPersonsOwn()
    {
        const string Theirs = "another-tool-20261201T000000Z-0badf00d";
        const string Unmarked = "fallbackplan-20261201T000000Z-0000000a";
        const string LeftShown = "fallbackplan-20261201T000000Z-0000000b";
        const string LeftKept = "fallbackplan-20261201T000000Z-0000000c";
        var dataset = ZfsVolume.NewDataset();
        var name = ZfsVolume.DatasetOf(dataset);
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        ZfsHelper? next = null;
        try
        {
            // What a helper that crashed leaves: one of its own taken and
            // shown by its mechanism, one taken and no longer shown, and
            // neither released by anybody.
            Directory.CreateDirectory(address);
            var left = await new ZfsMechanism(address, new ProcessCommands()).TakeAsync(ZfsVolume.Describe(dataset), LeftShown, CancellationToken.None);
            ZfsVolume.Run(ZfsMechanism.Zfs, "snapshot", "-o", $"{ZfsMechanism.Mark}=taken", $"{name}@{LeftKept}");
            ZfsVolume.Run(ZfsMechanism.Zfs, "snapshot", $"{name}@{Theirs}");
            ZfsVolume.Run(ZfsMechanism.Zfs, "snapshot", $"{name}@{Unmarked}");

            next = await ZfsHelper.StartAsync(address);

            Assert.IsNull(ZfsVolume.MountedAt(left.Root), "what the first showed is no longer shown");
            Assert.IsFalse(Directory.Exists(left.Root));
            // Its own destroyed; another prefix, and its prefix without its mark, kept.
            SequenceAssert.AreEqual([Theirs, Unmarked], ZfsVolume.Snapshots(dataset));
        }
        finally
        {
            if (next is not null)
            {
                await next.DisposeAndRemoveAsync();
            }

            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task Stopping_ReleasesWhatItHolds_NothingShownAndNothingKept()
    {
        var dataset = ZfsVolume.NewDataset();
        var helper = await ZfsHelper.StartAsync();
        try
        {
            var first = await helper.TakeAsync(dataset);
            var second = await helper.TakeAsync(dataset);

            await helper.DisposeAsync();

            foreach (var taken in new[] { first, second })
            {
                Assert.IsNull(ZfsVolume.MountedAt(taken.Root), $"{taken.Name} is no longer shown");
                Assert.IsFalse(Directory.Exists(taken.Root));
            }

            Assert.IsEmpty(ZfsVolume.Snapshots(dataset), "and none is kept");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            ZfsVolume.Destroy(dataset);
        }
    }

    [TestMethod]
    [ZfsCondition]
    public async Task TheHelperAsItsHostRunsIt_TakesAZfsSnapshot()
    {
        var dataset = ZfsVolume.NewDataset();
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], TextWriter.Null, TextWriter.Null, stop.Token);
        try
        {
            var client = new FallbackPlan.Agent.SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromSeconds(30) };
            await SnapshotHelperSurfaceTests.Eventually(() => File.Exists(SnapshotHelperAddress.SocketIn(address)));

            var answer = await client.AskAsync(new HelperMessage.Take(dataset), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
            Assert.AreEqual(Path.Combine(address, "zfs", taken.Name), taken.Root);
            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        }
        finally
        {
            await stop.CancelAsync();
            Assert.AreEqual(0, await running);
            Directory.Delete(address, recursive: true);
            ZfsVolume.Destroy(dataset);
        }
    }
}
