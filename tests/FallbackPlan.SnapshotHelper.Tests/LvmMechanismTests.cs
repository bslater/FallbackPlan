using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the LVM mechanism asks LVM's own <c>lvm</c> and <c>mount</c>, and
/// what it does with the answers (ADR-0072 Amendment 17; FR-SNP-017), against
/// tools that answer as a script says. It takes only an LVM offer, and only of
/// a logical volume whose mount point every account may reach live, since it
/// shows the snapshot where every account may pass (ADR-0072 Amendment 4's
/// rule). It takes one only of a thin logical volume, whose pool LVM says is
/// less than four fifths full of data and of metadata, the share at which
/// LVM's own monitoring first warns. A take snapshots the logical volume under
/// the keeper's name, read-only, active at once and tagged with the helper's
/// own tag, and mounts it read-only, running nothing, taking no device and
/// honouring no set-user bit, at that name beneath the helper's folder,
/// answering that folder as the root and the logical volume's mount point as
/// the base; XFS's is mounted without its uuid checked, since the snapshot
/// carries the original's, and without its log replayed, which a read-only
/// snapshot cannot do and need not, the freeze it was taken under having
/// written in place everything the log held. An offer naming no logical volume a snapshot can be
/// taken of, or a name LVM would not read as one logical volume's, is refused
/// before anything runs. A take LVM refuses fails in its words and leaves
/// nothing; one whose mount fails removes the snapshot and its folder. A
/// folder to show it in that is a link, another account's, or one another
/// account may write is refused, and the snapshot removed again. A release
/// unmounts what is mounted, at once where nothing reads it and as soon as
/// nothing does where something does, then removes the snapshot, and only one
/// that carries the tag: a logical volume of the same name a person made is
/// never removed. Another mechanism started later finds what the first held
/// by its tag, and a machine where LVM cannot list names none. What the tools
/// do is <see cref="LvmVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class LvmMechanismTests : IDisposable
{
    private const string OnPosix = "The LVM mechanism keeps its folders by POSIX modes";
    private const string Name = "fallbackplan-20261211T020000Z-0badf00d";
    private const string Group = "vg";
    private const string Volume = "home";
    private const string MountPoint = "/home";
    private const string Snapshot = Group + "/" + Name;
    private const string Origin = $"{LvmMechanism.Lvm} lvs --noheadings --separator | -o segtype,pool_lv {Group}/{Volume}";
    private const string Pool = $"{LvmMechanism.Lvm} lvs --noheadings --separator | -o data_percent,metadata_percent {Group}/pool";
    private const string Taking =
        $"{LvmMechanism.Lvm} lvcreate --snapshot --name {Name} --addtag {LvmMechanism.Tag} --setactivationskip n --permission r {Group}/{Volume}";
    private const string Removing = $"{LvmMechanism.Lvm} lvremove --yes {Snapshot}";
    private const string Listing = $"{LvmMechanism.Lvm} lvs --noheadings --separator | -o vg_name,lv_name,lv_tags";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fbp-lvm-" + Guid.NewGuid().ToString("n")[..12]);
    private readonly ScriptedTools _tools = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private string Shown => Path.Combine(_folder, "lvm", Name);

    private string Mounting => $"{LvmMechanism.Mount} -t ext4 -o ro,nosuid,nodev,noexec /dev/{Snapshot} {Shown}";

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public void ItTakes_AnLvmOffer_AndNoOther()
    {
        var mechanism = Mechanism();

        Assert.AreEqual("lvm", mechanism.Kind);
        Assert.IsTrue(mechanism.Takes(new VolumeSnapshotOffer.Lvm(Group, Volume)));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Btrfs("/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Zfs("tank/home", "/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Apfs("/dev/disk3s5")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.None("this root is on ext4 with no volume manager; captures will be live")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ALogicalVolumeWhoseMountPointNotEveryAccountMayReachLive_IsRefused_InTheReachRulesWords_AndNothingIsTaken()
    {
        List<string> judged = [];
        var mechanism = Mechanism(reach: mountPoint =>
        {
            judged.Add(mountPoint);
            return "not every account may pass '/home/someone' on the way to '/home/someone/data'";
        });

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.AreEqual("not every account may pass '/home/someone' on the way to '/home/someone/data'", refused.Message);
        // The logical volume's mount point, the folders above which no snapshot of it keeps.
        SequenceAssert.AreEqual([MountPoint], judged);
        Assert.IsEmpty(_tools.Asked, "no program is run");
        Assert.IsFalse(Directory.Exists(_folder), "nothing is shown");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATake_SnapshotsTheThinVolume_ReadOnly_TaggedAsTheHelpers_AndMountsIt_ReadOnly_AtTheKeepersName()
    {
        var mechanism = Mechanism();

        var taken = await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);

        Assert.AreEqual(new TakenVolumeSnapshot(Shown, MountPoint), taken, "the mount, and the logical volume's mount point a read path is relative to");
        SequenceAssert.AreEqual([Origin, Pool, Taking, Mounting], _tools.Asked);
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Shown),
            "the folder it mounts on is its own alone, so none enters it once nothing is mounted there");
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            File.GetUnixFileMode(Path.Combine(_folder, "lvm")),
            "every account passes to the mounts beneath");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AnXfsVolume_IsMounted_NeitherCheckingItsUuid_NorReplayingItsLog()
    {
        var mechanism = Mechanism();

        await mechanism.TakeAsync(Of(Group, Volume, "xfs"), Name, CancellationToken.None);

        Assert.AreEqual($"{LvmMechanism.Mount} -t xfs -o ro,nosuid,nodev,noexec,nouuid,norecovery /dev/{Snapshot} {Shown}", _tools.Asked[^1]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("  linear|\n", "linear", DisplayName = "linear")]
    [DataRow("  thin-pool|\n", "thin-pool", DisplayName = "a pool itself")]
    [DataRow("  thin|\n", "thin", DisplayName = "thin, in no pool LVM names")]
    [DataRow("  cache|fast\n", "cache", DisplayName = "cached, its pool a cache's")]
    public async Task AVolumeThatIsNotThinInAPool_IsRefused_InLvmsTerms_AndNothingIsTaken(string answer, string named)
    {
        _tools.Answer(Origin, new CommandOutcome(0, answer, string.Empty));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains($"{Group}/{Volume}", refused.Message, StringComparison.Ordinal);
        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual([Origin], _tools.Asked);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("  80.00|10.27\n", DisplayName = "data at four fifths")]
    [DataRow("  12.50|80.00\n", DisplayName = "metadata at four fifths")]
    [DataRow("  12.50|91.00\n", DisplayName = "metadata past it")]
    [DataRow("  85,50|1,00\n", DisplayName = "data past it, in a locale's decimal comma")]
    public async Task AThinPoolAtOrPastTheShareLvmFirstWarnsAt_IsRefused_NamingIt_AndNothingIsTaken(string answer)
    {
        _tools.Answer(Pool, new CommandOutcome(0, answer, string.Empty));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains($"{Group}/pool", refused.Message, StringComparison.Ordinal);
        Assert.Contains("% full of data", refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual([Origin, Pool], _tools.Asked);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AThinPoolJustShortOfIt_IsTaken()
    {
        _tools.Answer(Pool, new CommandOutcome(0, "  79.99|79,99\n", string.Empty));
        var mechanism = Mechanism();

        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);

        SequenceAssert.AreEqual([Origin, Pool, Taking, Mounting], _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow(true, "  Volume group \"vg\" not found", DisplayName = "the volume, refused")]
    [DataRow(false, "  Volume group \"vg\" not found", DisplayName = "the pool, refused")]
    [DataRow(false, null, DisplayName = "the pool, in words that are no shares")]
    public async Task WhereLvmCannotSayWhatTheVolumeOrItsPoolIs_TheTakeIsRefused_InItsWords_AndNothingIsTaken(bool origin, string? error)
    {
        _tools.Answer(
            origin ? Origin : Pool,
            error is null ? new CommandOutcome(0, "  unknown|\n", string.Empty) : new CommandOutcome(5, string.Empty, error));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains(error is null ? "unknown|" : "not found", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Taking, _tools.Asked);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeLvmRefuses_FailsInItsWords_AndLeavesNothing()
    {
        _tools.Answer(Taking, new CommandOutcome(5, string.Empty, "  Cannot create new thin volume, free space in thin pool vg/pool reached threshold."));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains("reached threshold", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Snapshot, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(LvmMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.DoesNotContain(Removing, _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeWhoseMountFails_RemovesTheSnapshot_AndItsFolder_InMountsWords()
    {
        _tools.Answer(Mounting, new CommandOutcome(32, string.Empty, "mount: wrong fs type, bad option, bad superblock"));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains("bad superblock", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Snapshot, refused.Message, StringComparison.Ordinal);
        Assert.AreEqual(Removing, _tools.Asked[^1]);
        Assert.IsFalse(Directory.Exists(Shown), "nor the folder it would have mounted on");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("vg/x", "home", DisplayName = "a group holding a slash")]
    [DataRow("vg", "home/..", DisplayName = "a volume holding a slash")]
    [DataRow("-vg", "home", DisplayName = "a group read as an option")]
    [DataRow("vg", "-home", DisplayName = "a volume read as an option")]
    [DataRow("vg", "home@x", DisplayName = "a character LVM names nothing by")]
    [DataRow("vg", "..", DisplayName = "the folder above")]
    [DataRow("", "home", DisplayName = "no group")]
    [DataRow("vg", "", DisplayName = "no volume")]
    public async Task AnOfferNamingNoLogicalVolumeASnapshotCanBeTakenOf_IsRefused_BeforeAnythingRuns(string group, string volume)
    {
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(group, volume), Name, CancellationToken.None));

        Assert.Contains($"'{group}/{volume}'", refused.Message, StringComparison.Ordinal);
        Assert.IsEmpty(_tools.Asked);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AVolumeTheProbeFoundMountedNowhere_IsRefused_BeforeAnythingRuns()
    {
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume) with { MountPoint = null }, Name, CancellationToken.None));

        Assert.Contains($"{Group}/{Volume}", refused.Message, StringComparison.Ordinal);
        Assert.IsEmpty(_tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_Unmounts_RemovesTheSnapshot_AndItsFolder()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([$"{LvmMechanism.Umount} {Shown}", Removing], _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseUnmountIsRefusedWhileSomethingReads_DetachesIt_ThenRemoves()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Answer($"{LvmMechanism.Umount} {Shown}", new CommandOutcome(32, string.Empty, $"umount: {Shown}: target is busy."));
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([$"{LvmMechanism.Umount} {Shown}", $"{LvmMechanism.Umount} -l {Shown}", Removing], _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseUnmountFailsAltogether_FailsInUmountsWords_AndRemovesNothing()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Answer($"{LvmMechanism.Umount} {Shown}", new CommandOutcome(32, string.Empty, "umount: must be superuser"));
        _tools.Answer($"{LvmMechanism.Umount} -l {Shown}", new CommandOutcome(32, string.Empty, "umount: must be superuser to detach"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("must be superuser to detach", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Removing, _tools.Asked);
        Assert.IsTrue(Directory.Exists(Shown), "still shown");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseRemoveFails_WhileLvmStillListsIt_FailsInItsWords()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Lists($"  {Group}|{Name}|{LvmMechanism.Tag}");
        _tools.Answer(Removing, new CommandOutcome(5, string.Empty, $"  Logical volume {Snapshot} contains a filesystem in use."));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("in use", refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual([Name], await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseRemoveFails_BecauseTheSnapshotIsGone_IsDone()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Answer(Removing, new CommandOutcome(5, string.Empty, $"  Failed to find logical volume \"{Snapshot}\""));

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        Assert.AreEqual(Listing, _tools.Asked[^1], "it asks whether the snapshot is still there");
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseRemoveFails_WhereLvmCannotSayWhetherItIsGone_FailsInItsWords()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Answer(Removing, new CommandOutcome(5, string.Empty, $"  Logical volume {Snapshot} contains a filesystem in use."));
        _tools.Answer(Listing, new CommandOutcome(5, string.Empty, "  Global lock failed: check global lockspace is started"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("in use", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow(true, DisplayName = "a link")]
    [DataRow(false, DisplayName = "one others may write")]
    public async Task AFolderToShowSnapshotsIn_ThatIsNotItsOwn_IsRefused_NothingIsMounted_AndWhatWasTakenIsRemoved(bool link)
    {
        Directory.CreateDirectory(_folder);
        var lvm = Path.Combine(_folder, "lvm");
        if (link)
        {
            var elsewhere = Path.Combine(_folder, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            Directory.CreateSymbolicLink(lvm, elsewhere);
        }
        else
        {
            Directory.CreateDirectory(lvm);
            File.SetUnixFileMode(lvm, (UnixFileMode)0x1FF);
        }

        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains(lvm, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(LvmMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.AreEqual(Removing, _tools.Asked[^1]);
    }

    [TestMethod]
    [TestCategory("VolumeSnapshot")]
    [PrivilegedPlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AFolderToShowSnapshotsIn_ThatIsAnotherAccounts_IsRefused_NothingIsMounted_AndWhatWasTakenIsRemoved()
    {
        Directory.CreateDirectory(_folder);
        var lvm = Path.Combine(_folder, "lvm");
        Directory.CreateDirectory(lvm);
        File.SetUnixFileMode(lvm, (UnixFileMode)0x1ED);
        BtrfsVolume.Run("chown", "65534", lvm);
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None));

        Assert.Contains(lvm, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(LvmMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.AreEqual(Removing, _tools.Asked[^1]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AnotherMechanism_FindsWhatTheFirstHeld_ByItsTag_AndReleasesIt()
    {
        await Mechanism().TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Lists(
            $"  {Group}|{Volume}|",
            $"  {Group}|pool|",
            $"  {Group}|{Name}|{LvmMechanism.Tag}",
            $"  data|fallbackplan-20261211T010000Z-00000001|nightly,{LvmMechanism.Tag}",
            $"  data|fallbackplan-20261211T030000Z-00000002|{LvmMechanism.Tag}-not",
            $"  other|fallbackplan-20261211T010000Z-00000001|{LvmMechanism.Tag}",
            $"  -data|fallbackplan-20261211T040000Z-00000004|{LvmMechanism.Tag}",
            $"  data|fallbackplan-a@b|{LvmMechanism.Tag}");
        _tools.Mounted.Clear();
        _tools.Asked.Clear();
        var next = Mechanism();

        // The tagged ones, each once, though one is also shown and one is
        // listed in two groups, the first kept, and only by names LVM reads
        // as one volume group's and one logical volume's.
        SequenceAssert.AreEqual([Name, "fallbackplan-20261211T010000Z-00000001"], await next.NamesAsync(CancellationToken.None));
        await next.ReleaseAsync("fallbackplan-20261211T010000Z-00000001", CancellationToken.None);

        Assert.AreEqual($"{LvmMechanism.Lvm} lvremove --yes data/fallbackplan-20261211T010000Z-00000001", _tools.Asked[^1]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_OfANameOnlyAnUntaggedVolumeCarries_RemovesNothing()
    {
        _tools.Lists($"  {Group}|{Name}|nightly");
        var mechanism = Mechanism();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        // A logical volume a person made is never the helper's to remove.
        SequenceAssert.AreEqual([Listing], _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AFolderShownButHeldNowhere_IsNamed_AndItsReleaseRemovesIt()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Of(Group, Volume), Name, CancellationToken.None);
        _tools.Lists();
        var next = Mechanism();

        // Shown by a helper that stopped.
        SequenceAssert.AreEqual([Name], await next.NamesAsync(CancellationToken.None));
        _tools.Asked.Clear();
        await next.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([$"{LvmMechanism.Umount} {Shown}", Listing], _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AFolderShownWithNothingMountedThere_IsRemoved_AndNothingIsUnmounted()
    {
        Directory.CreateDirectory(Shown);
        _tools.Answer($"{LvmMechanism.Umount} {Shown}", new CommandOutcome(32, string.Empty, $"umount: {Shown}: not mounted."));
        _tools.Answer($"{LvmMechanism.Umount} -l {Shown}", new CommandOutcome(32, string.Empty, $"umount: {Shown}: not mounted."));
        var mechanism = Mechanism();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([Listing], _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task WhereLvmCannotList_ItNamesNone()
    {
        _tools.Answer(Listing, new CommandOutcome(5, string.Empty, "  /dev/mapper/control: open failed: No such device"));

        Assert.IsEmpty(await Mechanism().NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task WhereLvmIsNotInstalled_ItNamesNone()
    {
        _tools.Missing.Add(LvmMechanism.Lvm);

        Assert.IsEmpty(await Mechanism().NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("")]
    [DataRow(".")]
    [DataRow("..")]
    [DataRow("../etc")]
    [DataRow("fallbackplan-20261211T020000Z-0badf00d/..")]
    [DataRow("fallbackplan-a@b")]
    [DataRow("fallbackplan a")]
    [DataRow("-r")]
    public async Task ANameThatIsNotOneLogicalVolumesName_IsRefused_BeforeAnythingIsAsked(string name)
    {
        var mechanism = Mechanism();

        await Assert.ThrowsExactlyAsync<ArgumentException>(
            async () => await mechanism.TakeAsync(Of(Group, Volume), name, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.ReleaseAsync(name, CancellationToken.None));
        Assert.IsEmpty(_tools.Asked);
    }

    private static VolumeDescription Of(string group, string volume, string fileSystem = "ext4") =>
        new(MountPoint, fileSystem, $"/dev/mapper/{group}-{volume}", new VolumeSnapshotOffer.Lvm(group, volume));

    private LvmMechanism Mechanism(Func<string, string?>? reach = null) =>
        new(_folder, _tools)
        {
            Reach = reach ?? (_ => null),
            Mounted = _tools.Mounted.Contains,
        };

    /// <summary>
    /// Tools that answer as the test says: a thin volume in pool
    /// <c>vg/pool</c>, an eighth full; LVM's listing of logical volumes as the
    /// test gives it; any command by its whole line; a program the test calls
    /// missing as the helper's runner reports one; and success for anything
    /// else, a mount it answers so mounting its folder and an unmount
    /// unmounting it. It keeps every line it was asked.
    /// </summary>
    private sealed class ScriptedTools : IHelperCommands
    {
        private readonly Dictionary<string, CommandOutcome> _answers = new(StringComparer.Ordinal)
        {
            [Origin] = new(0, "  thin|pool\n", string.Empty),
            [Pool] = new(0, "  12.50|10.27\n", string.Empty),
        };

        private string[] _listed = [];

        public List<string> Asked { get; } = [];

        public HashSet<string> Mounted { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

        public void Lists(params string[] lines) => _listed = lines;

        public void Answer(string line, CommandOutcome outcome) => _answers[line] = outcome;

        public ValueTask<CommandOutcome> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            if (Missing.Contains(program))
            {
                throw new IOException($"'{program}' could not be started: No such file or directory");
            }

            var line = string.Join(' ', [program, .. arguments]);
            Asked.Add(line);
            if (_answers.TryGetValue(line, out var answer))
            {
                return ValueTask.FromResult(answer);
            }

            if (program == LvmMechanism.Mount)
            {
                Mounted.Add(arguments[^1]);
            }
            else if (program == LvmMechanism.Umount)
            {
                Mounted.Remove(arguments[^1]);
            }

            return ValueTask.FromResult(line == Listing
                ? new CommandOutcome(0, string.Concat(_listed.Select(listed => listed + "\n")), string.Empty)
                : new CommandOutcome(0, string.Empty, string.Empty));
        }
    }
}
