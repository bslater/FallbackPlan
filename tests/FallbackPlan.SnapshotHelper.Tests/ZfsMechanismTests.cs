using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the ZFS mechanism asks ZFS's own tools and <c>mount</c>, and what it
/// does with the answers (ADR-0072 Amendment 15; FR-SNP-017), against tools
/// that answer as a script says. It takes only a ZFS offer, and only of a
/// dataset whose mount point every account may reach live, since it shows the
/// snapshot where every account may pass (ADR-0072 Amendment 4's rule). A take
/// snapshots the dataset under the keeper's name, marked with the helper's
/// own property, and mounts the snapshot read-only, running nothing, taking no
/// device and honouring no set-user bit, at that name beneath the helper's
/// folder, answering that folder as the root and the dataset's mount point as
/// the base. An offer naming no dataset a snapshot can be taken of, or a name
/// ZFS's syntax could read as more than one snapshot, is refused before
/// anything runs. A take ZFS refuses fails in its words and leaves nothing;
/// one whose mount fails destroys the snapshot and removes its folder. A
/// folder to show it in that is a link, another account's, or one another
/// account may write is refused, and the snapshot destroyed again. A
/// release unmounts what is mounted, at once where nothing reads it and as
/// soon as nothing does where something does, then destroys the snapshot, and
/// only one that carries the mark: a snapshot of the same name a person took
/// is never destroyed. Another mechanism started later finds what the first
/// held by its mark, and a machine where ZFS cannot list names none. What the
/// tools do is <see cref="ZfsVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class ZfsMechanismTests : IDisposable
{
    private const string OnPosix = "The ZFS mechanism keeps its folders by POSIX modes";
    private const string Name = "fallbackplan-20261211T020000Z-0badf00d";
    private const string Dataset = "tank/home";
    private const string MountPoint = "/home";
    private const string Snapshot = Dataset + "@" + Name;
    private const string Listing = $"{ZfsMechanism.Zfs} list -H -t snapshot -o name,{ZfsMechanism.Mark}";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fbp-zfs-" + Guid.NewGuid().ToString("n")[..12]);
    private readonly ScriptedTools _tools = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static VolumeDescription Volume => Of(Dataset);

    private string Shown => Path.Combine(_folder, "zfs", Name);

    private string Mounting => $"{ZfsMechanism.Mount} -t zfs -o ro,nosuid,nodev,noexec {Snapshot} {Shown}";

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public void ItTakes_AZfsOffer_AndNoOther()
    {
        var mechanism = Mechanism();

        Assert.AreEqual("zfs", mechanism.Kind);
        Assert.IsTrue(mechanism.Takes(new VolumeSnapshotOffer.Zfs(Dataset, MountPoint)));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Btrfs("/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Lvm("vg", "home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Apfs("/dev/disk3s5")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.None("this root is on ext4 with no volume manager; captures will be live")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ADatasetWhoseMountPointNotEveryAccountMayReachLive_IsRefused_InTheReachRulesWords_AndNothingIsTaken()
    {
        List<string> judged = [];
        var mechanism = Mechanism(reach: mountPoint =>
        {
            judged.Add(mountPoint);
            return "not every account may pass '/home/someone' on the way to '/home/someone/pool'";
        });

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.AreEqual("not every account may pass '/home/someone' on the way to '/home/someone/pool'", refused.Message);
        // The dataset's mount point, the folders above which no snapshot of it keeps.
        SequenceAssert.AreEqual([MountPoint], judged);
        Assert.IsEmpty(_tools.Asked, "no program is run");
        Assert.IsFalse(Directory.Exists(_folder), "nothing is shown");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATake_SnapshotsTheDataset_MarkedAsTheHelpers_AndMountsIt_ReadOnly_AtTheKeepersName()
    {
        var mechanism = Mechanism();

        var taken = await mechanism.TakeAsync(Volume, Name, CancellationToken.None);

        Assert.AreEqual(new TakenVolumeSnapshot(Shown, MountPoint), taken, "the mount, and the dataset's mount point a read path is relative to");
        SequenceAssert.AreEqual(
            [
                $"{ZfsMechanism.Zfs} snapshot -o {ZfsMechanism.Mark}=taken {Snapshot}",
                Mounting,
            ],
            _tools.Asked);
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Shown),
            "the folder it mounts on is its own alone, so none enters it once nothing is mounted there");
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            File.GetUnixFileMode(Path.Combine(_folder, "zfs")),
            "every account passes to the mounts beneath");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeZfsRefuses_FailsInItsWords_AndLeavesNothing()
    {
        _tools.Answer(
            $"{ZfsMechanism.Zfs} snapshot -o {ZfsMechanism.Mark}=taken {Snapshot}",
            new CommandOutcome(1, string.Empty, "cannot create snapshot 'tank/home@x': out of space"));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains("out of space", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Snapshot, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(ZfsMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeWhoseMountFails_DestroysTheSnapshot_AndRemovesItsFolder_InMountsWords()
    {
        _tools.Answer(Mounting, new CommandOutcome(32, string.Empty, "mount: permission denied"));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains("mount: permission denied", refused.Message, StringComparison.Ordinal);
        Assert.Contains(Snapshot, refused.Message, StringComparison.Ordinal);
        Assert.AreEqual($"{ZfsMechanism.Zfs} destroy {Snapshot}", _tools.Asked[^1]);
        Assert.IsFalse(Directory.Exists(Shown), "nor the folder it would have mounted on");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("tank/home@daily", DisplayName = "a snapshot, mounted")]
    [DataRow("tank/home#bookmark", DisplayName = "a bookmark")]
    [DataRow("tank/home%other", DisplayName = "a range")]
    [DataRow("tank/home,other", DisplayName = "a list")]
    [DataRow("-o", DisplayName = "an option")]
    [DataRow("", DisplayName = "nothing")]
    public async Task AnOfferNamingNoDatasetASnapshotCanBeTakenOf_IsRefused_BeforeAnythingRuns(string dataset)
    {
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Of(dataset), Name, CancellationToken.None));

        Assert.Contains($"'{dataset}'", refused.Message, StringComparison.Ordinal);
        Assert.IsEmpty(_tools.Asked);
        Assert.IsFalse(Directory.Exists(_folder));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_Unmounts_DestroysTheSnapshot_AndRemovesItsFolder()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual(
            [
                $"{ZfsMechanism.Umount} {Shown}",
                $"{ZfsMechanism.Zfs} destroy {Snapshot}",
            ],
            _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseUnmountIsRefusedWhileSomethingReads_DetachesIt_ThenDestroys()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Answer($"{ZfsMechanism.Umount} {Shown}", new CommandOutcome(32, string.Empty, $"umount: {Shown}: target is busy."));
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual(
            [
                $"{ZfsMechanism.Umount} {Shown}",
                $"{ZfsMechanism.Umount} -l {Shown}",
                $"{ZfsMechanism.Zfs} destroy {Snapshot}",
            ],
            _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseUnmountFailsAltogether_FailsInUmountsWords_AndDestroysNothing()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Answer($"{ZfsMechanism.Umount} {Shown}", new CommandOutcome(32, string.Empty, "umount: must be superuser"));
        _tools.Answer($"{ZfsMechanism.Umount} -l {Shown}", new CommandOutcome(32, string.Empty, "umount: must be superuser to detach"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("must be superuser to detach", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain($"{ZfsMechanism.Zfs} destroy {Snapshot}", _tools.Asked);
        Assert.IsTrue(Directory.Exists(Shown), "still shown");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseDestroyFails_WhileZfsStillListsIt_FailsInItsWords()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Lists($"{Snapshot}\ttaken");
        _tools.Answer($"{ZfsMechanism.Zfs} destroy {Snapshot}", new CommandOutcome(1, string.Empty, $"cannot destroy snapshot {Snapshot}: dataset is busy"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("dataset is busy", refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual([Name], await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseDestroyFails_BecauseTheSnapshotIsGone_IsDone()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Answer($"{ZfsMechanism.Zfs} destroy {Snapshot}", new CommandOutcome(1, string.Empty, "could not find any snapshots to destroy; check snapshot names."));

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        Assert.AreEqual(Listing, _tools.Asked[^1], "it asks whether the snapshot is still there");
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseDestroyFails_WhereZfsCannotSayWhetherItIsGone_FailsInItsWords()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Answer($"{ZfsMechanism.Zfs} destroy {Snapshot}", new CommandOutcome(1, string.Empty, $"cannot destroy snapshot {Snapshot}: dataset is busy"));
        _tools.Answer(Listing, new CommandOutcome(1, string.Empty, "internal error: out of memory"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("dataset is busy", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow(true, DisplayName = "a link")]
    [DataRow(false, DisplayName = "one others may write")]
    public async Task AFolderToShowSnapshotsIn_ThatIsNotItsOwn_IsRefused_NothingIsMounted_AndWhatWasTakenIsDestroyed(bool link)
    {
        Directory.CreateDirectory(_folder);
        var zfs = Path.Combine(_folder, "zfs");
        if (link)
        {
            var elsewhere = Path.Combine(_folder, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            Directory.CreateSymbolicLink(zfs, elsewhere);
        }
        else
        {
            Directory.CreateDirectory(zfs);
            File.SetUnixFileMode(zfs, (UnixFileMode)0x1FF);
        }

        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains(zfs, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(ZfsMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.AreEqual($"{ZfsMechanism.Zfs} destroy {Snapshot}", _tools.Asked[^1]);
    }

    [TestMethod]
    [TestCategory("VolumeSnapshot")]
    [PrivilegedPlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AFolderToShowSnapshotsIn_ThatIsAnotherAccounts_IsRefused_NothingIsMounted_AndWhatWasTakenIsDestroyed()
    {
        Directory.CreateDirectory(_folder);
        var zfs = Path.Combine(_folder, "zfs");
        Directory.CreateDirectory(zfs);
        File.SetUnixFileMode(zfs, (UnixFileMode)0x1ED);
        BtrfsVolume.Run("chown", "65534", zfs);
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains(zfs, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(asked => asked.StartsWith(ZfsMechanism.Mount, StringComparison.Ordinal), _tools.Asked);
        Assert.AreEqual($"{ZfsMechanism.Zfs} destroy {Snapshot}", _tools.Asked[^1]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AnotherMechanism_FindsWhatTheFirstHeld_ByItsMark_AndReleasesIt()
    {
        await Mechanism().TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Lists(
            "tank/home@daily-2026-12-10\t-",
            $"{Snapshot}\ttaken",
            "tank/data@fallbackplan-20261211T010000Z-00000001\ttaken",
            "tank/data@fallbackplan-20261211T030000Z-00000002\t-",
            "tank/data@fallbackplan-a%fallbackplan-b\ttaken");
        _tools.Mounted.Clear();
        _tools.Asked.Clear();
        var next = Mechanism();

        // The marked ones, each once, though one is also shown, and only by a
        // name ZFS reads as one snapshot's.
        SequenceAssert.AreEqual([Name, "fallbackplan-20261211T010000Z-00000001"], await next.NamesAsync(CancellationToken.None));
        await next.ReleaseAsync("fallbackplan-20261211T010000Z-00000001", CancellationToken.None);

        Assert.AreEqual($"{ZfsMechanism.Zfs} destroy tank/data@fallbackplan-20261211T010000Z-00000001", _tools.Asked[^1]);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_OfANameOnlyAnUnmarkedSnapshotCarries_DestroysNothing()
    {
        _tools.Lists($"{Snapshot}\t-");
        var mechanism = Mechanism();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        // A snapshot a person took is never the helper's to destroy.
        SequenceAssert.AreEqual([Listing], _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AFolderShownButHeldNowhere_IsNamed_AndItsReleaseRemovesIt()
    {
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Lists();
        var next = Mechanism();

        // Shown by a helper that stopped.
        SequenceAssert.AreEqual([Name], await next.NamesAsync(CancellationToken.None));
        _tools.Asked.Clear();
        await next.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([$"{ZfsMechanism.Umount} {Shown}", Listing], _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task WhereZfsCannotList_ItNamesNone()
    {
        _tools.Answer(Listing, new CommandOutcome(1, string.Empty, "The ZFS modules cannot be auto-loaded."));

        Assert.IsEmpty(await Mechanism().NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task WhereZfsIsNotInstalled_ItNamesNone()
    {
        _tools.Missing.Add(ZfsMechanism.Zfs);

        Assert.IsEmpty(await Mechanism().NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("")]
    [DataRow("..")]
    [DataRow("../etc")]
    [DataRow("fallbackplan-20261211T020000Z-0badf00d/..")]
    [DataRow("fallbackplan-a%fallbackplan-b")]
    [DataRow("fallbackplan-a,fallbackplan-b")]
    [DataRow("fallbackplan-a@b")]
    [DataRow("-r")]
    public async Task ANameThatIsNotOneSnapshotsName_IsRefused_BeforeAnythingIsAsked(string name)
    {
        var mechanism = Mechanism();

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.TakeAsync(Volume, name, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.ReleaseAsync(name, CancellationToken.None));
        Assert.IsEmpty(_tools.Asked);
    }

    private static VolumeDescription Of(string dataset) => new(MountPoint, "zfs", dataset, new VolumeSnapshotOffer.Zfs(dataset, MountPoint));

    private ZfsMechanism Mechanism(Func<string, string?>? reach = null) =>
        new(_folder, _tools)
        {
            Reach = reach ?? (_ => null),
            Mounted = _tools.Mounted.Contains,
        };

    /// <summary>
    /// Tools that answer as the test says: ZFS's listing of snapshots as the
    /// test gives it; any command by its whole line; a program the test calls
    /// missing as the helper's runner reports one; and success for anything
    /// else, a mount it answers so mounting its folder and an unmount
    /// unmounting it. It keeps every line it was asked.
    /// </summary>
    private sealed class ScriptedTools : IHelperCommands
    {
        private readonly Dictionary<string, CommandOutcome> _answers = new(StringComparer.Ordinal);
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

            if (program == ZfsMechanism.Mount)
            {
                Mounted.Add(arguments[^1]);
            }
            else if (program == ZfsMechanism.Umount)
            {
                Mounted.Remove(arguments[^1]);
            }

            return ValueTask.FromResult(line == Listing
                ? new CommandOutcome(0, string.Concat(_listed.Select(listed => listed + "\n")), string.Empty)
                : new CommandOutcome(0, string.Empty, string.Empty));
        }
    }
}
