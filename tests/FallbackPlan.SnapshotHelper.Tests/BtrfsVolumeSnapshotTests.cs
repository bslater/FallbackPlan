using System.Runtime.Versioning;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's first mechanism, Btrfs, on a real Btrfs file system (ADR-0072
/// Amendment 4; FR-SNP-017). It takes a read-only volume snapshot of the
/// subvolume holding the path it is asked for, keeps it in a folder of the
/// file system's top level, outside the subvolume it copies, and shows it read-only
/// beneath its own folder; it deletes it on release and as it stops, and as it
/// starts it deletes every one of its prefix a helper before it left, and no
/// other (ADR-0072 Amendment 5). It
/// refuses the top level, a subvolume whose root not every account can reach
/// live, an offer whose path no longer names the subvolume's root, and a
/// folder to show one in that is a link or another account's. The host the
/// helper runs as takes one with it.
/// </summary>
/// <remarks>
/// Only root takes a Btrfs volume snapshot, so these run in CI's root step on
/// the Btrfs file system it makes on a loop device, and are skipped elsewhere.
/// They run alone: every helper reaps, as it starts, whatever volume snapshot
/// of its prefix the file system's top level holds, and one file system is
/// shared by all of them.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("linux")]
public sealed class BtrfsVolumeSnapshotTests
{
    [TestMethod]
    [BtrfsCondition]
    public async Task Take_KeepsAReadOnlyVolumeSnapshotOfTheSubvolume_AtTheTopLevel_AndShowsItReadOnly_UntilReleased()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        await using var helper = await BtrfsHelper.StartAsync();
        try
        {
            Directory.CreateDirectory(Path.Combine(subvolume, "docs"));
            File.WriteAllText(Path.Combine(subvolume, "docs", "notes.txt"), "as it was");
            var before = Directory.EnumerateFileSystemEntries(BtrfsVolume.Folder!).Order(StringComparer.Ordinal).ToList();

            var taken = await helper.TakeAsync(Path.Combine(subvolume, "docs"));
            File.WriteAllText(Path.Combine(subvolume, "docs", "notes.txt"), "as it is now");

            Assert.AreEqual(subvolume, taken.Base, "a read path is relative to the subvolume's root");
            Assert.AreEqual(helper.Shown(taken.Name), taken.Root);
            Assert.AreEqual("as it was", File.ReadAllText(Path.Combine(taken.Root, "docs", "notes.txt")));
            Assert.AreNotEqual(BtrfsVolume.Device(subvolume), BtrfsVolume.Device(taken.Root), "a volume snapshot is a device of its own");

            var shown = BtrfsVolume.MountedAt(taken.Root);
            Assert.IsNotNull(shown, "shown by a mount of its own");
            foreach (var option in new[] { "ro", "nosuid", "nodev", "noexec" })
            {
                Assert.Contains(option, shown.Split(','), $"shown {option}");
            }

            // Nothing appears in any tree a backup of the subvolume or the
            // folder holding it walks.
            SequenceAssert.AreEqual(["docs"], Directory.EnumerateFileSystemEntries(subvolume).Select(Path.GetFileName));
            SequenceAssert.AreEqual(before, Directory.EnumerateFileSystemEntries(BtrfsVolume.Folder!).Order(StringComparer.Ordinal));

            using (var top = new BtrfsTopLevel(subvolume))
            {
                Assert.AreEqual(taken.Name, Assert.ContainsSingle(top.KeptNames));
                var kept = Path.Combine(top.Kept, taken.Name);
                Assert.ThrowsExactly<IOException>(
                    () => File.WriteAllText(Path.Combine(kept, "docs", "written-since.txt"), "no"),
                    "the volume snapshot itself is read-only, wherever it is reached from");
                Assert.AreEqual(0x1C0, (int)File.GetUnixFileMode(top.Kept), "the folder at the top level is root's alone");
            }

            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));

            Assert.IsNull(BtrfsVolume.MountedAt(taken.Root), "no longer shown");
            Assert.IsFalse(Directory.Exists(taken.Root));
            using (var top = new BtrfsTopLevel(subvolume))
            {
                Assert.IsEmpty(top.KeptNames, "deleted");
            }

            Assert.AreEqual("as it is now", File.ReadAllText(Path.Combine(subvolume, "docs", "notes.txt")), "the subvolume is as it was left");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task Release_DeletesTheVolumeSnapshotItNames_AndNoOther()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        await using var helper = await BtrfsHelper.StartAsync();
        try
        {
            File.WriteAllText(Path.Combine(subvolume, "notes.txt"), "held twice");
            var first = await helper.TakeAsync(subvolume);
            var second = await helper.TakeAsync(subvolume);

            await helper.Client().AskAsync(new HelperMessage.Release(first.Name), CancellationToken.None);

            Assert.IsFalse(Directory.Exists(first.Root));
            Assert.AreEqual("held twice", File.ReadAllText(Path.Combine(second.Root, "notes.txt")), "the other is still shown");
            using (var top = new BtrfsTopLevel(subvolume))
            {
                Assert.AreEqual(second.Name, Assert.ContainsSingle(top.KeptNames));
            }

            await helper.Client().AskAsync(new HelperMessage.Release(second.Name), CancellationToken.None);
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task Start_DeletesWhatAHelperBeforeItLeft_ShownOrNot_AndKeepsAnotherPrefix()
    {
        const string Theirs = "another-tool-20261201T000000Z-0badf00d";
        const string Left = "fallbackplan-20261201T000000Z-0badf00d";
        var subvolume = BtrfsVolume.NewSubvolume();
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        BtrfsHelper? next = null;
        try
        {
            // What a helper that crashed leaves: one of its own, taken and
            // shown by its mechanism, and released by nobody.
            Directory.CreateDirectory(address);
            var left = await new BtrfsMechanism(address).TakeAsync(BtrfsVolume.Describe(subvolume), Left, CancellationToken.None);
            using (var top = new BtrfsTopLevel(subvolume))
            {
                BtrfsVolume.Run("btrfs", "subvolume", "snapshot", "-r", subvolume, Path.Combine(top.Kept, Theirs));
            }

            next = await BtrfsHelper.StartAsync(address);

            Assert.IsNull(BtrfsVolume.MountedAt(left.Root), "what the first showed is no longer shown");
            Assert.IsFalse(Directory.Exists(left.Root));
            using (var top = new BtrfsTopLevel(subvolume))
            {
                Assert.AreEqual(Theirs, Assert.ContainsSingle(top.KeptNames), "its own deleted, another prefix kept");
                BtrfsVolume.Delete(Path.Combine(top.Kept, Theirs));
            }
        }
        finally
        {
            if (next is not null)
            {
                await next.DisposeAndRemoveAsync();
            }

            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task Stopping_ReleasesWhatItHolds_NothingShownAndNothingKept()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var helper = await BtrfsHelper.StartAsync();
        try
        {
            var first = await helper.TakeAsync(subvolume);
            var second = await helper.TakeAsync(subvolume);

            await helper.DisposeAsync();

            foreach (var taken in new[] { first, second })
            {
                Assert.IsNull(BtrfsVolume.MountedAt(taken.Root), $"{taken.Name} is no longer shown");
                Assert.IsFalse(Directory.Exists(taken.Root));
            }

            Assert.IsFalse(File.Exists(SnapshotHelperAddress.SocketIn(helper.Address)), "its socket goes with it");
            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames, "and none is kept");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task ASubvolumeNotEveryAccountCanReachLive_IsRefused_NamingTheFolderThatStopsThem_AndNothingIsTaken()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var closed = Path.Combine(subvolume, "closed");
        Directory.CreateDirectory(closed);
        File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var inner = BtrfsVolume.NewSubvolume(closed);
        await using var helper = await BtrfsHelper.StartAsync();
        try
        {
            var answer = await helper.Client().AskAsync(new HelperMessage.Take(inner), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
            Assert.Contains($"'{closed}'", refused.Reason, StringComparison.Ordinal);
            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames);
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume, inner);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task AnOfferWhosePathIsNoLongerTheSubvolumesRoot_IsRefused_AndNothingIsTaken()
    {
        // What the probe found can change before the helper opens it: a folder
        // put where the subvolume was, or a link to another.
        var subvolume = BtrfsVolume.NewSubvolume();
        var nested = BtrfsVolume.NewSubvolume(subvolume);
        var folder = Path.Combine(subvolume, "folder");
        var link = Path.Combine(subvolume, "link");
        Directory.CreateDirectory(folder);
        File.CreateSymbolicLink(link, subvolume);
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        Directory.CreateDirectory(address);
        var mechanism = new BtrfsMechanism(address);
        try
        {
            (string Offered, string Says)[] moved =
            [
                (folder, "no longer the root of the subvolume"),
                (link, "opening"),
                (Path.Combine(link, Path.GetFileName(nested)), "no longer the root of the subvolume"),
            ];
            foreach (var (offered, says) in moved)
            {
                var volume = BtrfsVolume.Describe(subvolume) with { Offer = new FallbackPlan.Filesystem.VolumeSnapshotOffer.Btrfs(offered) };

                var refused = await Assert.ThrowsExactlyAsync<IOException>(
                    async () => await mechanism.TakeAsync(volume, "fallbackplan-20261210T000000Z-0badf00d", CancellationToken.None),
                    offered);
                Assert.Contains(says, refused.Message, StringComparison.Ordinal, offered);
            }

            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames);
        }
        finally
        {
            Directory.Delete(address, recursive: true);
            BtrfsVolume.Delete(subvolume, nested);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task AFolderItShowsVolumeSnapshotsIn_ThatIsALinkOrAnotherAccountsToChange_IsRefused_AndNothingIsMountedThrough()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var elsewhere = Path.Combine("/tmp", $"fbp-elsewhere-{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(elsewhere);
        await using var helper = await BtrfsHelper.StartAsync();
        var shown = Path.Combine(helper.Address, "snapshots");
        try
        {
            File.CreateSymbolicLink(shown, elsewhere);
            var throughALink = await helper.Client().AskAsync(new HelperMessage.Take(subvolume), CancellationToken.None);

            File.Delete(shown);
            Directory.CreateDirectory(shown);
            BtrfsVolume.Run("chown", "65534", shown);
            var anothers = await helper.Client().AskAsync(new HelperMessage.Take(subvolume), CancellationToken.None);

            foreach (var answer in new[] { throughALink, anothers })
            {
                Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
                Assert.Contains($"'{shown}'", refused.Reason, StringComparison.Ordinal);
            }

            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(elsewhere), "nothing was mounted through the link");
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(shown));
            using var top = new BtrfsTopLevel(subvolume);
            Assert.IsEmpty(top.KeptNames, "what was taken was deleted again");
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            Directory.Delete(elsewhere, recursive: true);
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task TheTopLevel_IsRefused_SinceItHoldsTheVolumeSnapshotsThemselves()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        await using var helper = await BtrfsHelper.StartAsync();
        try
        {
            using var top = new BtrfsTopLevel(subvolume);
            var answer = await helper.Client().AskAsync(new HelperMessage.Take(top.Path), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
            Assert.Contains("top level", refused.Reason, StringComparison.Ordinal);
            Assert.IsEmpty(top.KeptNames);
        }
        finally
        {
            await helper.DisposeAndRemoveAsync();
            BtrfsVolume.Delete(subvolume);
        }
    }

    [TestMethod]
    [BtrfsCondition]
    public async Task TheHelperAsItsHostRunsIt_TakesABtrfsVolumeSnapshot()
    {
        var subvolume = BtrfsVolume.NewSubvolume();
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], TextWriter.Null, TextWriter.Null, stop.Token);
        try
        {
            var client = new FallbackPlan.Agent.SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromSeconds(30) };
            await SnapshotHelperSurfaceTests.Eventually(() => File.Exists(SnapshotHelperAddress.SocketIn(address)));

            var answer = await client.AskAsync(new HelperMessage.Take(subvolume), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken);
            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        }
        finally
        {
            await stop.CancelAsync();
            Assert.AreEqual(0, await running);
            Directory.Delete(address, recursive: true);
            BtrfsVolume.Delete(subvolume);
        }
    }
}
