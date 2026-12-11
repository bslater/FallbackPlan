using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's LVM mechanism on a real thin pool (ADR-0072 Amendment 17;
/// FR-SNP-016, FR-SNP-017). It snapshots the thin logical volume holding the
/// path it is asked for, read-only and tagged with the helper's own tag, and
/// shows the snapshot read-only, running nothing, taking no device and
/// honouring no set-user bit, beneath its own folder, holding the files as
/// they were; nothing appears in the volume's tree. An XFS volume's snapshot
/// is shown too, as it was when taken, though it carries the volume's uuid and
/// a log it cannot replay. A volume that is not
/// thin is read live, in the probe's words. It removes the snapshot on release
/// and as it stops, and as it starts it removes every one of its prefix and
/// its tag a helper before it left, shown or not, and no other: neither
/// another prefix nor a snapshot of its prefix a person made. The host the
/// helper runs as takes one with it.
/// </summary>
/// <remarks>
/// Only root takes an LVM snapshot and mounts it, so these run in CI's root
/// step on the thin pool it makes on a loop device, and are skipped
/// elsewhere. They run alone: every helper reaps, as it starts, whatever
/// logical volume of its prefix and tag the machine holds, and one pool is
/// shared by all of them.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class LvmVolumeSnapshotTests
{
    [TestMethod]
    [LvmCondition]
    public async Task Take_SnapshotsTheThinVolume_ReadOnly_Tagged_AndShowsItReadOnly_UntilReleased()
    {
        var volume = LvmVolume.NewVolume();
        await using var helper = await LvmHelper.StartAsync();
        try
        {
            Directory.CreateDirectory(Path.Combine(volume, "docs"));
            File.WriteAllText(Path.Combine(volume, "docs", "notes.txt"), "as it was");

            var taken = await helper.TakeAsync(Path.Combine(volume, "docs"));
            File.WriteAllText(Path.Combine(volume, "docs", "notes.txt"), "as it is now");

            Assert.AreEqual(volume, taken.Base, "a read path is relative to the logical volume's mount point");
            Assert.AreEqual(helper.Shown(taken.Name), taken.Root);
            Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "docs", "notes.txt")));
            Assert.AreNotEqual(LvmVolume.Device(volume), LvmVolume.Device(taken.Root), "a snapshot is shown as a device of its own");
            Assert.Contains(LvmMechanism.Tag, LvmVolume.TagsOf(taken.Name), "tagged as the helper's");
            Assert.AreEqual('r', LvmVolume.AttributesOf(taken.Name)[1], "a logical volume nothing may write");

            var shown = LvmVolume.MountedAt(taken.Root);
            Assert.IsNotNull(shown, "shown by a mount of its own");
            foreach (var option in new[] { "ro", "nosuid", "nodev", "noexec" })
            {
                Assert.Contains(option, shown.Split(','), $"shown {option}");
            }

            Assert.ThrowsExactly<IOException>(
                () => File.WriteAllText(Path.Combine(taken.Root, "docs", "written-since.txt"), "no"),
                "a snapshot is read-only");
            // Nothing appears in the volume's tree but what mkfs made.
            SequenceAssert.AreEqual(["docs", "lost+found"], Directory.EnumerateFileSystemEntries(volume).Select(Path.GetFileName).Order(StringComparer.Ordinal));

            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));

            Assert.IsNull(LvmVolume.MountedAt(taken.Root), "no longer shown");
            Assert.IsFalse(Directory.Exists(taken.Root));
            Assert.IsEmpty(LvmVolume.Snapshots(volume), "and removed");
            Assert.AreEqual("as it is now", File.ReadAllText(Path.Combine(volume, "docs", "notes.txt")));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            LvmVolume.Destroy(volume);
        }
    }

    [TestMethod]
    [LvmCondition]
    public async Task AnXfsVolume_IsShown_AsItWasWhenTaken_ThoughItCarriesTheVolumesUuid_AndALogItCannotReplay()
    {
        var volume = LvmVolume.NewVolume("xfs");
        await using var helper = await LvmHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(volume, "notes.txt"), "on xfs");

            var taken = await helper.TakeAsync(volume);
            File.WriteAllText(Path.Combine(volume, "notes.txt"), "after the take");

            Assert.AreEqual("on xfs", File.ReadAllText(Path.Combine(taken.Root, "notes.txt")));
            Assert.Contains("ro", LvmVolume.MountedAt(taken.Root)!.Split(','));
            await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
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
    public async Task AVolumeThatIsNotThin_IsRefused_InTheProbesWords_AndNothingIsTaken()
    {
        var volume = LvmVolume.NewThickVolume();
        await using var helper = await LvmHelper.StartAsync();
        try
        {
            var answer = await helper.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused, answer.ToString());
            Assert.AreEqual(
                $"this root is on ext4 on LVM logical volume {LvmVolume.Group}/{Path.GetFileName(volume)}, which is not thin-provisioned; captures will be live",
                refused.Reason);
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
    public async Task Release_RemovesTheSnapshotItNames_AndNoOther()
    {
        const string Theirs = "daily-20261210";
        var volume = LvmVolume.NewVolume();
        var name = Path.GetFileName(volume);
        await using var helper = await LvmHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(volume, "notes.txt"), "held twice");
            LvmVolume.Run(LvmMechanism.Lvm, "lvcreate", "--snapshot", "--name", Theirs, $"{LvmVolume.Group}/{name}");
            var first = await helper.TakeAsync(volume);
            var second = await helper.TakeAsync(volume);

            await helper.Client().AskAsync(new HelperMessage.Release(first.Name), CancellationToken.None);

            Assert.IsFalse(Directory.Exists(first.Root));
            Assert.AreEqual("held twice", File.ReadAllText(Path.Combine(second.Root, "notes.txt")), "the other is still shown");
            SequenceAssert.AreEqual([Theirs, second.Name], LvmVolume.Snapshots(volume));

            await helper.Client().AskAsync(new HelperMessage.Release(second.Name), CancellationToken.None);

            // A snapshot a person made is kept.
            SequenceAssert.AreEqual([Theirs], LvmVolume.Snapshots(volume));
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            LvmVolume.Destroy(volume);
        }
    }

    [TestMethod]
    [LvmCondition]
    public async Task Start_RemovesWhatAHelperBeforeItLeft_ShownOrNot_AndKeepsAnotherPrefix_AndAPersonsOwn()
    {
        const string Theirs = "another-tool-20261201T000000Z-0badf00d";
        const string Untagged = "fallbackplan-20261201T000000Z-0000000a";
        const string LeftShown = "fallbackplan-20261201T000000Z-0000000b";
        const string LeftKept = "fallbackplan-20261201T000000Z-0000000c";
        var volume = LvmVolume.NewVolume();
        var origin = $"{LvmVolume.Group}/{Path.GetFileName(volume)}";
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        LvmHelper? next = null;
        try
        {
            // What a helper that crashed leaves: one of its own taken and
            // shown by its mechanism, one taken and no longer shown, and
            // neither released by anybody.
            Directory.CreateDirectory(address);
            var left = await new LvmMechanism(address, new ProcessCommands()).TakeAsync(LvmVolume.Describe(volume), LeftShown, CancellationToken.None);
            LvmVolume.Run(LvmMechanism.Lvm, "lvcreate", "--snapshot", "--name", LeftKept, "--addtag", LvmMechanism.Tag, origin);
            LvmVolume.Run(LvmMechanism.Lvm, "lvcreate", "--snapshot", "--name", Theirs, "--addtag", LvmMechanism.Tag, origin);
            LvmVolume.Run(LvmMechanism.Lvm, "lvcreate", "--snapshot", "--name", Untagged, origin);

            next = await LvmHelper.StartAsync(address);

            Assert.IsNull(LvmVolume.MountedAt(left.Root), "what the first showed is no longer shown");
            Assert.IsFalse(Directory.Exists(left.Root));
            // Its own removed; another prefix, and its prefix without its tag, kept.
            SequenceAssert.AreEqual([Theirs, Untagged], LvmVolume.Snapshots(volume));
        }
        finally
        {
            if (next is not null)
            {
                await next.DisposeAndRemoveAsync();
            }

            LvmVolume.Destroy(volume);
        }
    }

    [TestMethod]
    [LvmCondition]
    public async Task Stopping_ReleasesWhatItHolds_NothingShownAndNothingKept()
    {
        var volume = LvmVolume.NewVolume();
        var helper = await LvmHelper.StartAsync();
        try
        {
            var first = await helper.TakeAsync(volume);
            var second = await helper.TakeAsync(volume);

            await helper.DisposeAsync();

            foreach (var taken in new[] { first, second })
            {
                Assert.IsNull(LvmVolume.MountedAt(taken.Root), $"{taken.Name} is no longer shown");
                Assert.IsFalse(Directory.Exists(taken.Root));
            }

            Assert.IsEmpty(LvmVolume.Snapshots(volume), "and none is kept");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            LvmVolume.Destroy(volume);
        }
    }

    [TestMethod]
    [LvmCondition]
    public async Task TheHelperAsItsHostRunsIt_TakesAnLvmSnapshot()
    {
        var volume = LvmVolume.NewVolume();
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], TextWriter.Null, TextWriter.Null, stop.Token);
        try
        {
            var client = new FallbackPlan.Agent.SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromSeconds(30) };
            await SnapshotHelperSurfaceTests.Eventually(() => File.Exists(SnapshotHelperAddress.SocketIn(address)));

            var answer = await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
            Assert.AreEqual(Path.Combine(address, "lvm", taken.Name), taken.Root);
            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        }
        finally
        {
            await stop.CancelAsync();
            Assert.AreEqual(0, await running);
            Directory.Delete(address, recursive: true);
            LvmVolume.Destroy(volume);
        }
    }
}
