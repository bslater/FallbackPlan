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
/// answer in time. Its set releases every volume snapshot it was given.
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
    [PlatformCondition(TestPlatforms.Linux, "the probe resolves a root's links on Linux, where step 2 built it")]
    public void TheResolvedPath_IsTheOneTheProbeFinds_ThroughEveryLink()
    {
        var directory = RunningHelper.ShortDirectory();
        var target = Path.Combine(directory, "real", "data");
        Directory.CreateDirectory(target);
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
}
