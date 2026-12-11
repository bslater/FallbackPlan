using System.Collections.Concurrent;
using FallbackPlan.Filesystem;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The agent's side of the snapshot helper (ADR-0072 Amendment 3; FR-SNP-016):
/// a provider that asks the helper once for each volume among a backup's
/// roots, reads each root beneath the volume snapshot of its volume, and
/// reads a root live, saying why, where its volume offers none, where no
/// helper is installed, where the helper refuses, and where it does not
/// answer in time. Its set releases every volume snapshot it was given. A
/// volume snapshot this account cannot read is released at once and its
/// volume's roots read live, saying why, so a backup that would have
/// completed live still does (ADR-0072 Amendment 9).
/// </summary>
[TestClass]
public sealed class SnapshotHelperCaptureTests
{
    private const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";

    [TestMethod]
    public async Task RootsOnOneVolume_ShareOneVolumeSnapshot_EachReadBeneathIt()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        ScanRoot[] roots = [new(Path.Combine(volume, "docs"), "docs"), new(Path.Combine(volume, "photos", "2026"), "photos")];

        await using var set = await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client())
            .TakeAsync(roots, CancellationToken.None);

        var root = Path.Combine(helper.Directory, "snapshots", Assert.ContainsSingle(helper.Mechanism.Taken));
        Assert.AreEqual(Path.Combine(root, "docs"), set.Roots[0].Root.ReadPath);
        Assert.AreEqual(Path.Combine(root, "photos", "2026"), set.Roots[1].Root.ReadPath);
        Assert.IsTrue(set.Roots.All(capture => capture.Method == ConsistencyMethod.FilesystemSnapshot && capture.LiveBecause is null));
        Assert.AreEqual(roots[0].Path, set.Roots[0].Root.Path, "the root is still named where it is declared");
        Assert.AreEqual(ConsistencyMethod.FilesystemSnapshot, set.ConsistencyMethod);
    }

    [TestMethod]
    public async Task RootsOnTwoVolumes_TakeOneEach_AndTheSetReleasesEveryName()
    {
        await using var helper = await RunningHelper.StartAsync();
        var a = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "a"));
        var b = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "b"));
        ScanRoot[] roots = [new(Path.Combine(a, "x"), "x"), new(Path.Combine(b, "y"), "y"), new(a, "a")];

        var set = await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client()).TakeAsync(roots, CancellationToken.None);

        Assert.HasCount(2, helper.Mechanism.Taken, "one volume snapshot per volume, not per root");
        var (first, second) = (helper.Mechanism.Taken[0], helper.Mechanism.Taken[1]);
        Assert.AreEqual(Path.Combine(helper.Directory, "snapshots", first, "x"), set.Roots[0].Root.ReadPath);
        Assert.AreEqual(Path.Combine(helper.Directory, "snapshots", second, "y"), set.Roots[1].Root.ReadPath);
        Assert.AreEqual(Path.Combine(helper.Directory, "snapshots", first), set.Roots[2].Root.ReadPath, "a root at its mount point is read at the root of its volume snapshot");

        await set.DisposeAsync();

        CollectionAssert.AreEquivalent(new[] { first, second }, helper.Mechanism.Released.ToArray());
    }

    [TestMethod]
    public async Task AReleaseRefused_FailsTheSetsRelease_NamingIt_AfterReleasingTheRest()
    {
        await using var helper = await RunningHelper.StartAsync();
        var a = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "a"));
        var b = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "b"));
        var client = helper.Client();
        var set = await new SnapshotHelperCapture(helper.Volumes.Describe, client).TakeAsync([new(a, "a"), new(b, "b")], CancellationToken.None);
        var first = helper.Mechanism.Taken[0];
        await client.AskAsync(new HelperMessage.Release(first), CancellationToken.None);

        var failed = await Assert.ThrowsExactlyAsync<AggregateException>(async () => await set.DisposeAsync());

        Assert.Contains(first, Assert.ContainsSingle(failed.InnerExceptions).Message, StringComparison.Ordinal);
        CollectionAssert.AreEquivalent(helper.Mechanism.Taken.ToArray(), helper.Mechanism.Released.ToArray(), "the other was released all the same");
    }

    [TestMethod]
    public async Task ARootOnAVolumeOfferingNone_IsReadLiveSayingWhy_AndTheHelperIsNotAskedForIt()
    {
        await using var helper = await RunningHelper.StartAsync();
        var plain = helper.Volumes.None(Path.Combine(helper.Directory, "plain"), Ext4);
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        ScanRoot[] roots = [new(plain, "plain"), new(volume, "vol")];

        await using var set = await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client()).TakeAsync(roots, CancellationToken.None);

        Assert.AreEqual(new RootCapture(roots[0], ConsistencyMethod.Live, Ext4), set.Roots[0]);
        Assert.AreEqual(ConsistencyMethod.FilesystemSnapshot, set.Roots[1].Method);
        Assert.ContainsSingle(helper.Mechanism.Taken);
        Assert.AreEqual(ConsistencyMethod.Live, set.ConsistencyMethod, "the snapshot records the weakest");
    }

    [TestMethod]
    public async Task NoHelperAtItsAddress_EveryRootIsReadLive_SayingNoneIsInstalled()
    {
        var volumes = new TestVolumes();
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(directory);
        try
        {
            var volume = volumes.Btrfs(Path.Combine(directory, "vol"));
            var plain = volumes.None(Path.Combine(directory, "plain"), Ext4);
            ScanRoot[] roots = [new(volume, "vol"), new(plain, "plain")];
            var nobody = new SnapshotHelperClient(RunningHelper.AddressFor(directory));

            await using var set = await new SnapshotHelperCapture(volumes.Describe, nobody).TakeAsync(roots, CancellationToken.None);

            Assert.AreEqual(
                new RootCapture(roots[0], ConsistencyMethod.Live, "no snapshot helper is installed; captures will be live"),
                set.Roots[0]);
            Assert.AreEqual(new RootCapture(roots[1], ConsistencyMethod.Live, Ext4), set.Roots[1]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task TheHelperRefusing_ReadsThatVolumesRootsLive_WithItsReason()
    {
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Mechanisms = [] });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        ScanRoot[] roots = [new(Path.Combine(volume, "x"), "x"), new(Path.Combine(volume, "y"), "y")];

        await using var set = await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client()).TakeAsync(roots, CancellationToken.None);

        Assert.IsTrue(set.Roots.All(capture => capture.Method == ConsistencyMethod.Live && capture.Root.ReadPath == capture.Root.Path));
        Assert.Contains("btrfs", set.Roots[0].LiveBecause!, StringComparison.Ordinal);
        Assert.AreEqual(set.Roots[0].LiveBecause, set.Roots[1].LiveBecause, "one refusal, for the one volume both are on");
    }

    [TestMethod]
    public async Task TheHelperNotAnsweringInTime_ReadsLive_AndWhatItTookTooLateIsReleased()
    {
        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.Holding = new TaskCompletionSource());
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        ScanRoot[] roots = [new(volume, "vol")];

        await using var set = await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client(TimeSpan.FromSeconds(2)))
            .TakeAsync(roots, CancellationToken.None);

        Assert.AreEqual(ConsistencyMethod.Live, set.Roots[0].Method);
        Assert.Contains("did not answer", set.Roots[0].LiveBecause!, StringComparison.Ordinal);

        helper.Mechanism.Holding!.SetResult();
        await SnapshotHelperSurfaceTests.Eventually(() => helper.Mechanism.Released.Count == 1);
        Assert.AreEqual(Assert.ContainsSingle(helper.Mechanism.Taken), helper.Mechanism.Released[0]);
    }

    [TestMethod]
    public async Task ARootTheVolumeSnapshotDoesNotHold_IsReadLiveSayingSo_AndTheSnapshotIsStillReleased()
    {
        // The agent's probe and the helper's disagree about the second root:
        // the helper answers for the volume it found, and a root beside it is
        // not read through it.
        await using var helper = await RunningHelper.StartAsync();
        var a = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "a"));
        var beside = Path.Combine(helper.Directory, "b", "y");
        var agentsView = (string path) => new VolumeDescription(a, "btrfs", "/dev/test", new VolumeSnapshotOffer.Btrfs(a));
        ScanRoot[] roots = [new(Path.Combine(a, "x"), "x"), new(beside, "y")];

        var set = await new SnapshotHelperCapture(agentsView, helper.Client()).TakeAsync(roots, CancellationToken.None);

        Assert.AreEqual(ConsistencyMethod.FilesystemSnapshot, set.Roots[0].Method);
        Assert.AreEqual(ConsistencyMethod.Live, set.Roots[1].Method);
        Assert.Contains("does not hold this root", set.Roots[1].LiveBecause!, StringComparison.Ordinal);

        await set.DisposeAsync();
        Assert.AreEqual(Assert.ContainsSingle(helper.Mechanism.Taken), Assert.ContainsSingle(helper.Mechanism.Released));
    }

    [TestMethod]
    public async Task ARootDeclaredThroughALink_IsReadWhereTheLinkLeads_AndNamedWhereItIsDeclared()
    {
        // Both probes resolve the link, as the real one does on Linux; the
        // provider joins what lies beyond the mount point of where it leads.
        string? link = null;
        string? target = null;
        string Resolve(string path) => path == link ? target! : path;
        await using var helper = await RunningHelper.StartAsync(
            configure: options => options with { Describe = path => options.Describe(Resolve(path)) });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        (link, target) = (Path.Combine(helper.Directory, "link"), Path.Combine(volume, "data"));
        ScanRoot[] roots = [new(link, "data")];

        await using var set = await new SnapshotHelperCapture(path => helper.Volumes.Describe(Resolve(path)), helper.Client()) { Resolve = Resolve }
            .TakeAsync(roots, CancellationToken.None);

        var root = Path.Combine(helper.Directory, "snapshots", Assert.ContainsSingle(helper.Mechanism.Taken));
        Assert.AreEqual(Path.Combine(root, "data"), set.Roots[0].Root.ReadPath);
        Assert.AreEqual(link, set.Roots[0].Root.Path);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a root's links are resolved on Linux, as the probe resolves them, and on macOS, where a volume snapshot holds what a link reaches")]
    public void TheResolvedPath_IsTheOneTheProbeFinds_ThroughEveryLink()
    {
        var directory = RunningHelper.ShortDirectory();
        var target = Path.Combine(Real(directory), "real", "data");
        Directory.CreateDirectory(Path.Combine(directory, "real", "data"));
        Directory.CreateSymbolicLink(Path.Combine(directory, "link"), Path.Combine(directory, "real"));
        try
        {
            Assert.AreEqual(target, SnapshotHelperCapture.Resolved(Path.Combine(directory, "link", "data")));
            Assert.AreEqual(
                Path.Combine(target, "not-yet"),
                SnapshotHelperCapture.Resolved(Path.Combine(directory, "link", "data", "not-yet")),
                "a path that does not exist yet is resolved through its nearest existing ancestor");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "links are made and followed alike on every POSIX host")]
    public void MacOsResolution_FollowsEveryLink_AbsoluteOrRelative_AndThroughALinkToALink_AsRealpathDoes()
    {
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "real", "sub", "data"));
        Directory.CreateSymbolicLink(Path.Combine(directory, "absolute"), Path.Combine(directory, "real"));
        Directory.CreateSymbolicLink(Path.Combine(directory, "real", "up"), Path.Combine("..", "real", ".", "sub"));
        Directory.CreateSymbolicLink(Path.Combine(directory, "chain"), Path.Combine(".", "absolute"));
        try
        {
            Assert.AreEqual(
                Path.Combine(Real(directory), "real", "sub", "data"),
                MacVolumes.Resolved(Path.Combine(directory, "chain", "up", "data")),
                "a relative link to an absolute one, then one whose target climbs from where it is");
            Assert.AreEqual(Real(directory), MacVolumes.Resolved(directory), "a path with no link of its own but its ancestors'");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "links are made and followed alike on every POSIX host")]
    public void MacOsResolution_OfLinksThatNeverEnd_IsThePathAsGiven()
    {
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(directory);
        File.CreateSymbolicLink(Path.Combine(directory, "one"), "other");
        File.CreateSymbolicLink(Path.Combine(directory, "other"), "one");
        try
        {
            var looping = Path.Combine(directory, "one");
            Assert.AreEqual(looping, MacVolumes.Resolved(looping));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A test directory beneath <c>/tmp</c>, where its links lead: <c>/tmp</c> is a link to <c>/private/tmp</c> on macOS.</summary>
    private static string Real(string directory) => OperatingSystem.IsMacOS() ? "/private" + directory : directory;

    [TestMethod]
    public async Task ATakenRootThisAccountCannotRead_IsReleasedAtOnce_AndThatVolumesRootsAreReadLive_SayingWhy()
    {
        using var scratch = new ScratchFolder();
        var volumes = new TestVolumes();
        var bad = volumes.Btrfs(Path.Combine(scratch.Path, "bad"));
        var good = volumes.Btrfs(Path.Combine(scratch.Path, "good"));
        var missing = Path.Combine(scratch.Path, "never-made");
        var shown = Directory.CreateDirectory(Path.Combine(scratch.Path, "shown")).FullName;
        var helper = new TakingHelper(path => path.StartsWith(bad, StringComparison.Ordinal) ? missing : shown);
        ScanRoot[] roots = [new(Path.Combine(bad, "x"), "x"), new(Path.Combine(bad, "y"), "y"), new(good, "good")];

        var set = await new SnapshotHelperCapture(volumes.Describe, helper).TakeAsync(roots, CancellationToken.None);

        foreach (var capture in set.Roots.Take(2))
        {
            Assert.AreEqual(ConsistencyMethod.Live, capture.Method, capture.Root.Label);
            Assert.AreEqual(capture.Root.Path, capture.Root.ReadPath, "read where it is declared");
            Assert.StartsWith("this account cannot read the volume snapshot the helper took (", capture.LiveBecause!, StringComparison.Ordinal);
            Assert.Contains(missing, capture.LiveBecause!, StringComparison.Ordinal, "in the platform's words, which name the root");
            Assert.EndsWith("); captures will be live", capture.LiveBecause!, StringComparison.Ordinal);
        }

        Assert.AreEqual(new RootCapture(roots[2] with { ReadPath = shown }, ConsistencyMethod.FilesystemSnapshot), set.Roots[2], "another volume's is read through its own");
        // Released at once, before the set is.
        SequenceAssert.AreEqual([helper.Taken[0]], helper.Released);

        await set.DisposeAsync();

        // The other released by the set, and the first not again.
        SequenceAssert.AreEqual([helper.Taken[0], helper.Taken[1]], helper.Released);
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(TestPlatforms.Posix, "a folder whose mode admits nobody stops only an unprivileged account")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ATakenRootWhoseModeAdmitsNobody_IsReleasedAtOnce_AndReadLive()
    {
        using var scratch = new ScratchFolder();
        var volumes = new TestVolumes();
        var volume = volumes.Btrfs(Path.Combine(scratch.Path, "vol"));
        var closed = Directory.CreateDirectory(Path.Combine(scratch.Path, "closed")).FullName;
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            var helper = new TakingHelper(_ => closed);

            await using var set = await new SnapshotHelperCapture(volumes.Describe, helper).TakeAsync([new(volume, "vol")], CancellationToken.None);

            var capture = Assert.ContainsSingle(set.Roots);
            Assert.AreEqual(ConsistencyMethod.Live, capture.Method);
            Assert.StartsWith("this account cannot read the volume snapshot the helper took (", capture.LiveBecause!, StringComparison.Ordinal);
            SequenceAssert.AreEqual(helper.Taken, helper.Released);
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [TestMethod]
    public async Task ABackupWhoseVolumeSnapshotThisAccountCannotRead_CompletesLive_SayingWhy()
    {
        using var scratch = new ScratchFolder();
        var folder = Directory.CreateDirectory(Path.Combine(scratch.Path, "docs")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[3_000]);
        var describe = (string path) => new VolumeDescription(folder, "btrfs", "/dev/test", new VolumeSnapshotOffer.Btrfs(folder));
        var helper = new TakingHelper(_ => Path.Combine(scratch.Path, "never-made"));
        using var rig = new BackupRig();

        var (published, id) = await rig.BackUpAsync(folder, new SnapshotHelperCapture(describe, helper));

        Assert.StartsWith(
            "this account cannot read the volume snapshot the helper took (", Assert.ContainsSingle(published.ReadLiveBecause), StringComparison.Ordinal);
        Assert.AreEqual((byte)ConsistencyMethod.Live, Assert.ContainsSingle(rig.Catalogue.EnumerateSnapshots()).ConsistencyMethod);
        Assert.AreEqual(3_000UL, rig.Catalogue.LookupPath(id, "notes.txt")?.LogicalLength, "captured live");
        SequenceAssert.AreEqual(helper.Taken, helper.Released);
    }

    [TestMethod]
    public async Task ACancelledTake_IsCancelled_AndWhateverWasTakenIsReleased()
    {
        using var cancel = new CancellationTokenSource();
        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.AfterTake = _ => cancel.Cancel());
        var a = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "a"));
        var b = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "b"));
        ScanRoot[] roots = [new(a, "a"), new(b, "b")];

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await new SnapshotHelperCapture(helper.Volumes.Describe, helper.Client()).TakeAsync(roots, cancel.Token));

        await SnapshotHelperSurfaceTests.Eventually(() => helper.Mechanism.Released.Count == helper.Mechanism.Taken.Count);
        Assert.ContainsSingle(helper.Mechanism.Taken, "the second volume is never asked for");
    }

    /// <summary>
    /// A helper that takes every volume it is asked for and answers the root
    /// a test chooses for the path asked about, recording what it took and
    /// what it is asked to release.
    /// </summary>
    /// <param name="rootFor">The root answered for the path a take names.</param>
    private sealed class TakingHelper(Func<string, string> rootFor) : ISnapshotHelper
    {
        private readonly ConcurrentQueue<string> _taken = new();
        private readonly ConcurrentQueue<string> _released = new();

        public IReadOnlyList<string> Taken => [.. _taken];

        public IReadOnlyList<string> Released => [.. _released];

        public ValueTask<HelperMessage> AskAsync(HelperMessage request, CancellationToken cancellationToken)
        {
            switch (request)
            {
                case HelperMessage.Take take:
                    var name = $"fallbackplan-20261210T000000Z-{_taken.Count:x8}";
                    _taken.Enqueue(name);
                    return ValueTask.FromResult<HelperMessage>(new HelperMessage.Taken(name, rootFor(take.Path), take.Path));
                case HelperMessage.Release release:
                    _released.Enqueue(release.Name);
                    return ValueTask.FromResult<HelperMessage>(new HelperMessage.Released(release.Name));
                default:
                    return ValueTask.FromResult<HelperMessage>(new HelperMessage.Refused("not asked of this helper"));
            }
        }
    }

    /// <summary>A short folder of the test's own, removed after it.</summary>
    private sealed class ScratchFolder : IDisposable
    {
        public ScratchFolder() => Directory.CreateDirectory(Path);

        public string Path { get; } = RunningHelper.ShortDirectory();

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
