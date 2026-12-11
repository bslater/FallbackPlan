using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What the APFS mechanism asks macOS's own tools, and what it does with the
/// answers (ADR-0072 Amendment 14; FR-SNP-017), against tools that answer as
/// a script says. It takes only an APFS offer, and only of a volume whose
/// mount point every account may reach live, since it shows the snapshot where
/// every account may pass (ADR-0072 Amendment 4's rule). A take asks <c>tmutil</c> for a
/// local snapshot, finds the one of that date among the volume's, records the
/// keeper's name beside the date, and mounts it read-only, nothing run from it
/// and no device or set-user bit honoured, at the keeper's name beneath the
/// helper's folder, answering that folder as the root and the volume's mount
/// point as the base. A take <c>tmutil</c> refuses fails in its words and
/// leaves nothing; one whose date the volume does not list deletes what it
/// made and names the volume; one whose mount fails deletes the snapshot and
/// its record; one answered a date another name holds asks once more, a
/// second later, and fails naming the date, deleting nothing, where the
/// second answer is held too. A release unmounts what is mounted, deletes the snapshot by
/// its date where the volume still lists it, and only then forgets its
/// record; one whose unmount fails keeps the record. The records outlive the
/// mechanism, so another started over the same folder names what the first
/// held. What the tools do is <see cref="ApfsVolumeSnapshotTests"/>'.
/// </summary>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class ApfsMechanismTests : IDisposable
{
    private const string OnPosix = "The APFS mechanism keeps its folders by POSIX modes";
    private const string Name = "fallbackplan-20261211T020000Z-0badf00d";
    private const string Device = "/dev/disk3s5";
    private const string Data = "/System/Volumes/Data";
    private const string Date = "2026-12-11-020000";
    private const string Snapshot = "com.apple.TimeMachine." + Date + ".local";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fbp-apfs-" + Guid.NewGuid().ToString("n")[..12]);
    private readonly ScriptedTools _tools = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static VolumeDescription Volume => new(Data, "apfs", Device, new VolumeSnapshotOffer.Apfs(Device));

    private string Shown => Path.Combine(_folder, "snapshots", Name);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AVolumeWhoseMountPointNotEveryAccountMayReachLive_IsRefused_InTheReachRulesWords_AndNothingIsTaken()
    {
        List<string> judged = [];
        var mechanism = Mechanism(reach: mountPoint =>
        {
            judged.Add(mountPoint);
            return "not every account may pass '/Users/someone' on the way to '/Users/someone/disk'";
        });

        var refused = await Assert.ThrowsExactlyAsync<IOException>(
            async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.AreEqual("not every account may pass '/Users/someone' on the way to '/Users/someone/disk'", refused.Message);
        // The volume's mount point, the folders above which no snapshot of it keeps.
        SequenceAssert.AreEqual([Data], judged);
        Assert.IsEmpty(_tools.Asked, "no program is run");
        Assert.IsFalse(Directory.Exists(_folder), "nothing is recorded or shown");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public void ItTakes_AnApfsOffer_AndNoOther()
    {
        var mechanism = Mechanism();

        Assert.AreEqual("apfs", mechanism.Kind);
        Assert.IsTrue(mechanism.Takes(new VolumeSnapshotOffer.Apfs(Device)));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Btrfs("/home")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.Vss(@"\\?\Volume{0b1e5d1a-7c3e-4f6a-9d2b-1e0f3a5c7b9d}\")));
        Assert.IsFalse(mechanism.Takes(new VolumeSnapshotOffer.None("this root is on hfs; captures will be live")));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATake_AsksForALocalSnapshot_FindsItsDateOnTheVolume_AndMountsIt_ReadOnly_AtTheKeepersName()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, "com.apple.TimeMachine.2026-12-10-090000.local", Snapshot);
        var mechanism = Mechanism();

        var taken = await mechanism.TakeAsync(Volume, Name, CancellationToken.None);

        Assert.AreEqual(new TakenVolumeSnapshot(Shown, Data), taken, "the mount, and the volume's mount point a read path is relative to");
        SequenceAssert.AreEqual(
            [
                $"{ApfsMechanism.Tmutil} localsnapshot",
                $"{ApfsMechanism.Tmutil} listlocalsnapshots {Data}",
                $"{ApfsMechanism.MountApfs} -o rdonly,nobrowse,nosuid,nodev -s {Snapshot} {Device} {Shown}",
            ],
            _tools.Asked);
        Assert.IsTrue(Directory.Exists(Shown), "the folder it mounts on");
        SequenceAssert.AreEqual([Name], await mechanism.NamesAsync(CancellationToken.None));
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.Combine(_folder, "apfs")),
            "its records are root's alone");
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            File.GetUnixFileMode(Path.Combine(_folder, "snapshots")),
            "every account passes to the mounts beneath");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeTmutilRefuses_FailsInItsWords_AndLeavesNothing()
    {
        _tools.Answer($"{ApfsMechanism.Tmutil} localsnapshot", new CommandOutcome(1, string.Empty, "Failed to create local snapshot: not permitted"));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains("Failed to create local snapshot: not permitted", refused.Message, StringComparison.Ordinal);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
        Assert.IsFalse(Directory.Exists(Shown));
        Assert.DoesNotContain(asked => asked.StartsWith(ApfsMechanism.MountApfs, StringComparison.Ordinal), _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeWhoseOutputNamesNoDate_FailsInTmutilsWords()
    {
        _tools.Answer($"{ApfsMechanism.Tmutil} localsnapshot", new CommandOutcome(0, "NOTE: something else entirely", string.Empty));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains("NOTE: something else entirely", refused.Message, StringComparison.Ordinal);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeWhoseDateTheVolumeDoesNotList_DeletesWhatItMade_AndNamesTheVolume()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, "com.apple.TimeMachine.2026-12-10-090000.local");
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains(Data, refused.Message, StringComparison.Ordinal);
        Assert.Contains($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
        Assert.DoesNotContain(asked => asked.StartsWith(ApfsMechanism.MountApfs, StringComparison.Ordinal), _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeWhoseMountFails_DeletesTheSnapshot_AndItsRecord_InMountApfssWords()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        _tools.Answer(
            $"{ApfsMechanism.MountApfs} -o rdonly,nobrowse,nosuid,nodev -s {Snapshot} {Device} {Shown}",
            new CommandOutcome(75, string.Empty, "mount_apfs: volume could not be mounted: Operation not permitted"));
        var mechanism = Mechanism();

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains("Operation not permitted", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
        Assert.IsFalse(Directory.Exists(Shown), "nor the folder it would have mounted on");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeAnsweredTheDateAnotherNameHolds_AsksOnceMore_ASecondLater()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        var waited = new List<TimeSpan>();
        var mechanism = Mechanism(waited);
        await mechanism.TakeAsync(Volume, "fallbackplan-20261211T020000Z-00000001", CancellationToken.None);
        _tools.LocalSnapshot(Date, "2026-12-11-020001");
        _tools.Lists(Data, Snapshot, "com.apple.TimeMachine.2026-12-11-020001.local");

        var taken = await mechanism.TakeAsync(Volume, Name, CancellationToken.None);

        Assert.AreEqual(Shown, taken.Root);
        SequenceAssert.AreEqual([TimeSpan.FromSeconds(1)], waited);
        Assert.Contains(
            $"{ApfsMechanism.MountApfs} -o rdonly,nobrowse,nosuid,nodev -s com.apple.TimeMachine.2026-12-11-020001.local {Device} {Shown}",
            _tools.Asked);
        Assert.DoesNotContain($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked, "the other name's is not deleted");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ATakeAnsweredTheDateAnotherNameHolds_Twice_FailsNamingTheDate_AndDeletesNothing()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, "fallbackplan-20261211T020000Z-00000001", CancellationToken.None);
        _tools.LocalSnapshot(Date, Date);

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(Volume, Name, CancellationToken.None));

        Assert.Contains(Date, refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual(["fallbackplan-20261211T020000Z-00000001"], await mechanism.NamesAsync(CancellationToken.None));
        Assert.DoesNotContain($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked);
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_Unmounts_DeletesTheSnapshotByItsDate_ThenForgetsTheRecord()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual(
            [
                $"{ApfsMechanism.Umount} {Shown}",
                $"{ApfsMechanism.Tmutil} listlocalsnapshots {Data}",
                $"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}",
            ],
            _tools.Asked);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
        Assert.IsFalse(Directory.Exists(Shown));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_OfASnapshotTheVolumeNoLongerLists_DeletesNothing_AndForgetsTheRecord()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Lists(Data);
        _tools.Mounted.Clear();
        _tools.Asked.Clear();

        await mechanism.ReleaseAsync(Name, CancellationToken.None);

        SequenceAssert.AreEqual([$"{ApfsMechanism.Tmutil} listlocalsnapshots {Data}"], _tools.Asked);
        Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task ARelease_WhoseUnmountFails_KeepsTheRecord_InUmountsWords()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        var mechanism = Mechanism();
        await mechanism.TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Answer($"{ApfsMechanism.Umount} {Shown}", new CommandOutcome(1, string.Empty, $"umount: unmount({Shown}): Resource busy"));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.ReleaseAsync(Name, CancellationToken.None));

        Assert.Contains("Resource busy", refused.Message, StringComparison.Ordinal);
        SequenceAssert.AreEqual([Name], await mechanism.NamesAsync(CancellationToken.None));
        Assert.DoesNotContain($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    public async Task AnotherMechanismOverTheSameFolder_NamesWhatTheFirstHeld_AndReleasesIt()
    {
        _tools.LocalSnapshot(Date);
        _tools.Lists(Data, Snapshot);
        await Mechanism().TakeAsync(Volume, Name, CancellationToken.None);
        _tools.Asked.Clear();
        var next = Mechanism();

        SequenceAssert.AreEqual([Name], await next.NamesAsync(CancellationToken.None));
        await next.ReleaseAsync(Name, CancellationToken.None);

        Assert.Contains($"{ApfsMechanism.Tmutil} deletelocalsnapshots {Date}", _tools.Asked);
        Assert.IsEmpty(await next.NamesAsync(CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, OnPosix)]
    [DataRow("")]
    [DataRow("..")]
    [DataRow("../etc")]
    [DataRow("fallbackplan-20261211T020000Z-0badf00d/..")]
    public async Task ANameThatIsNotOnePathComponent_IsRefused_BeforeAnythingIsAsked(string name)
    {
        var mechanism = Mechanism();

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.TakeAsync(Volume, name, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await mechanism.ReleaseAsync(name, CancellationToken.None));
        Assert.IsEmpty(_tools.Asked);
    }

    private ApfsMechanism Mechanism(List<TimeSpan>? waited = null, Func<string, string?>? reach = null) =>
        new(_folder, _tools)
        {
            Reach = reach ?? (_ => null),
            Mounted = _tools.Mounted.Contains,
            Wait = (delay, _) =>
            {
                waited?.Add(delay);
                return Task.CompletedTask;
            },
        };

    /// <summary>
    /// Tools that answer as the test says: a local snapshot of the dates it
    /// gives, in turn; each volume's listing; any other command by its whole
    /// line; and success for anything else, a mount it answers so mounting
    /// its folder and an unmount unmounting it. It keeps every line it was
    /// asked.
    /// </summary>
    private sealed class ScriptedTools : IHelperCommands
    {
        private readonly Queue<string> _dates = new();
        private readonly Dictionary<string, string[]> _listings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CommandOutcome> _answers = new(StringComparer.Ordinal);

        public List<string> Asked { get; } = [];

        public HashSet<string> Mounted { get; } = new(StringComparer.Ordinal);

        public void LocalSnapshot(params string[] dates)
        {
            _dates.Clear();
            foreach (var date in dates)
            {
                _dates.Enqueue(date);
            }
        }

        public void Lists(string mountPoint, params string[] snapshots) => _listings[mountPoint] = snapshots;

        public void Answer(string line, CommandOutcome outcome) => _answers[line] = outcome;

        public ValueTask<CommandOutcome> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            var line = string.Join(' ', [program, .. arguments]);
            Asked.Add(line);
            if (_answers.TryGetValue(line, out var answer))
            {
                return ValueTask.FromResult(answer);
            }

            if (program == ApfsMechanism.MountApfs)
            {
                Mounted.Add(arguments[^1]);
            }
            else if (program == ApfsMechanism.Umount)
            {
                Mounted.Remove(arguments[^1]);
            }

            if (program == ApfsMechanism.Tmutil && arguments is ["localsnapshot"] && _dates.TryDequeue(out var date))
            {
                return ValueTask.FromResult(new CommandOutcome(
                    0,
                    $"NOTE: local snapshots are considered purgeable and may be removed at any time by deleted(8).\nCreated local snapshot with date: {date}\n",
                    string.Empty));
            }

            if (program == ApfsMechanism.Tmutil && arguments is ["listlocalsnapshots", var mountPoint])
            {
                var listed = _listings.GetValueOrDefault(mountPoint, []);
                return ValueTask.FromResult(new CommandOutcome(
                    0, $"Snapshots for disk {mountPoint}:\n{string.Join('\n', listed)}\n", string.Empty));
            }

            return ValueTask.FromResult(new CommandOutcome(0, string.Empty, string.Empty));
        }
    }
}
