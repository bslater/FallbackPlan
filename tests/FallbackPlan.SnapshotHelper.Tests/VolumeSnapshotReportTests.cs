using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What a draft's roots would be read through, reported before the set is
/// saved (ADR-0072 Amendment 8; FR-SNP-018): for each root, as declared, the
/// volume it is on, what that volume offers, and what the setting would
/// give it. A root whose volume offers none is read live for the probe's
/// reason, whether or not the draft asks. Where the draft asks, the helper
/// is asked once for each kind the roots' volumes offer, whether it takes
/// that kind, and a root is read through a volume snapshot only where it
/// does; where it does not, where none is installed, or where it does not
/// answer within the report's bound, the root is read live, saying why.
/// Where the draft does not ask, the helper is asked nothing.
/// </summary>
[TestClass]
public sealed class VolumeSnapshotReportTests
{
    private const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ARootOnAVolumeOfferingNone_IsReadLiveForTheProbesReason_WhetherOrNotTheDraftAsks(bool asks)
    {
        var volumes = new TestVolumes();
        var helper = new CountingHelper();
        using var scratch = new Scratch();
        var plain = volumes.None(Path.Combine(scratch.Path, "plain"), Ext4);
        var root = Path.Combine(plain, "docs");

        var report = await VolumeSnapshotReport.DescribeAsync([root], volumes.Describe, asks ? helper : null, CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(root, plain, "ext4", Offers: null, ThroughVolumeSnapshot: asks ? false : null, LiveBecause: Ext4),
            Assert.ContainsSingle(report));
        Assert.AreEqual(0, helper.Asked, "a volume that offers none needs no helper's answer");
    }

    [TestMethod]
    public async Task ADraftThatDoesNotAsk_ReportsWhatEachVolumeOffers_AndAsksNoHelper()
    {
        var volumes = new TestVolumes();
        using var scratch = new Scratch();
        var volume = volumes.Btrfs(Path.Combine(scratch.Path, "vol"));
        var root = Path.Combine(volume, "docs");

        var report = await VolumeSnapshotReport.DescribeAsync([root], volumes.Describe, helper: null, CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(root, volume, "btrfs", "btrfs", ThroughVolumeSnapshot: null, LiveBecause: null),
            Assert.ContainsSingle(report));
    }

    [TestMethod]
    public async Task ADraftThatAsks_OfAHelperThatTakesTheKind_IsReadThroughAVolumeSnapshot_AndNothingIsTaken()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var plain = helper.Volumes.None(Path.Combine(helper.Directory, "plain"), Ext4);
        string[] roots = [Path.Combine(volume, "docs"), plain];

        var report = await VolumeSnapshotReport.DescribeAsync(roots, helper.Volumes.Describe, helper.Client(), CancellationToken.None);

        Assert.HasCount(2, report);
        Assert.AreEqual(new RootVolumeDescriptor(roots[0], volume, "btrfs", "btrfs", true, null), report[0]);
        Assert.AreEqual(new RootVolumeDescriptor(plain, plain, "ext4", null, false, Ext4), report[1]);
        Assert.IsEmpty(helper.Mechanism.Taken, "a report takes no volume snapshot");
    }

    [TestMethod]
    public async Task ADraftThatAsks_OfAHelperThatDoesNotTakeTheKind_IsReadLive_InTheHelpersWords()
    {
        // What every macOS helper is today, and every Windows one was until
        // its host gave it VSS's mechanism (2026-12, ADR-0072 Amendment 9):
        // its volume offers a volume snapshot, and no mechanism of the helper
        // takes it.
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Mechanisms = [] });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        var report = await VolumeSnapshotReport.DescribeAsync([volume], helper.Volumes.Describe, helper.Client(), CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(
                volume, volume, "btrfs", "btrfs", false,
                "this snapshot helper has no mechanism that takes Btrfs volume snapshots yet; captures will be live"),
            Assert.ContainsSingle(report));
    }

    [TestMethod]
    public async Task ADraftThatAsks_OfAKindTheHelperDoesNotTake_IsReadLive_ThoughItTakesAnother()
    {
        // A ZFS dataset, asked of a helper whose one mechanism is Btrfs's.
        await using var helper = await RunningHelper.StartAsync();
        var dataset = Path.Combine(helper.Directory, "tank");
        var zfs = (string path) => new VolumeDescription(dataset, "zfs", "tank/home", new VolumeSnapshotOffer.Zfs("tank/home", dataset));

        var report = await VolumeSnapshotReport.DescribeAsync([dataset], zfs, helper.Client(), CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(
                dataset, dataset, "zfs", "zfs", false,
                "this snapshot helper has no mechanism that takes ZFS volume snapshots yet; captures will be live"),
            Assert.ContainsSingle(report));
    }

    [TestMethod]
    public async Task ADraftThatAsks_WithNoHelperAtItsAddress_IsReadLive_SayingNoneIsInstalled()
    {
        var volumes = new TestVolumes();
        using var scratch = new Scratch();
        var volume = volumes.Btrfs(Path.Combine(scratch.Path, "vol"));

        var report = await VolumeSnapshotReport.DescribeAsync(
            [volume], volumes.Describe, VolumeSnapshotReport.Helper(RunningHelper.AddressFor(scratch.Path)), CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(volume, volume, "btrfs", "btrfs", false, "no snapshot helper is installed; captures will be live"),
            Assert.ContainsSingle(report));
    }

    [TestMethod]
    public async Task RootsOfOneKind_AskTheHelperOnce()
    {
        var volumes = new TestVolumes();
        var helper = new CountingHelper();
        using var scratch = new Scratch();
        var a = volumes.Btrfs(Path.Combine(scratch.Path, "a"));
        var b = volumes.Btrfs(Path.Combine(scratch.Path, "b"));

        var report = await VolumeSnapshotReport.DescribeAsync(
            [Path.Combine(a, "x"), b, Path.Combine(a, "y")], volumes.Describe, helper, CancellationToken.None);

        Assert.AreEqual(1, helper.Asked, "one question for the one kind the three roots' volumes offer");
        Assert.IsTrue(report.All(root => root.ThroughVolumeSnapshot == true));
    }

    [TestMethod]
    public async Task AHelperThatAnswersOfAnotherKind_IsNotBelieved()
    {
        var volumes = new TestVolumes();
        using var scratch = new Scratch();
        var volume = volumes.Btrfs(Path.Combine(scratch.Path, "vol"));

        var report = await VolumeSnapshotReport.DescribeAsync(
            [volume], volumes.Describe, new CountingHelper { Answer = new HelperMessage.Takes("zfs") }, CancellationToken.None);

        var root = Assert.ContainsSingle(report);
        Assert.IsFalse(root.ThroughVolumeSnapshot);
        Assert.Contains("answered something other than what was asked", root.LiveBecause!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ARootThatIsNotAFullPath_IsOnAVolumeThatCouldNotBeIdentified_AndNothingIsProbed()
    {
        var volumes = new TestVolumes();

        var report = await VolumeSnapshotReport.DescribeAsync(["docs"], volumes.Describe, helper: null, CancellationToken.None);

        Assert.AreEqual(
            new RootVolumeDescriptor(
                "docs", null, "unknown", null, null, VolumeDescription.NotIdentified.Offer is VolumeSnapshotOffer.None none ? none.Reason : null),
            Assert.ContainsSingle(report));
        Assert.AreEqual(0, volumes.Described);
    }

    [TestMethod]
    [PlatformCondition(
        TestPlatforms.Posix, "a helper with no free connection leaves a caller waiting on a socket; on Windows no pipe is offered, which reads as no helper")]
    public async Task AHelperThatDoesNotAnswer_IsReportedLive_WithinTheReportsBound()
    {
        // Every one of the helper's connections is held by a caller that
        // asks nothing, so the report's question waits to be accepted.
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { RequestWithin = TimeSpan.FromMinutes(1) });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var silent = new List<Stream>();
        try
        {
            for (var held = 0; held < 4; held++)
            {
                silent.Add(await RunningHelper.ConnectRawAsync(helper.Address));
            }

            // Taken off the queue first: macOS refuses a connection to a full
            // queue at once, where Linux leaves it waiting, so four still
            // queued would make the question a refusal, not a wait.
            await SnapshotHelperSurfaceTests.Eventually(() => helper.Server.FreeConnections == 0);

            var asked = System.Diagnostics.Stopwatch.StartNew();
            var report = await VolumeSnapshotReport.DescribeAsync(
                [volume], helper.Volumes.Describe, VolumeSnapshotReport.Helper(helper.Address), CancellationToken.None);

            Assert.AreEqual(
                new RootVolumeDescriptor(
                    volume, volume, "btrfs", "btrfs", false, "the snapshot helper did not answer within 5 seconds; captures will be live"),
                Assert.ContainsSingle(report));
            Assert.IsLessThan(TimeSpan.FromSeconds(20), asked.Elapsed, "bounded well short of the minute a take waits");
        }
        finally
        {
            foreach (var stream in silent)
            {
                await stream.DisposeAsync();
            }
        }
    }

    /// <summary>A helper that answers every description with one answer, counting how often it is asked.</summary>
    private sealed class CountingHelper : ISnapshotHelper
    {
        private int _asked;

        public HelperMessage Answer { get; init; } = new HelperMessage.Takes("btrfs");

        public int Asked => _asked;

        public ValueTask<HelperMessage> AskAsync(HelperMessage request, CancellationToken cancellationToken)
        {
            Assert.IsInstanceOfType<HelperMessage.Describe>(request, "a report only ever asks for a description");
            Interlocked.Increment(ref _asked);
            return ValueTask.FromResult(Answer);
        }
    }

    /// <summary>A short directory of the test's own, removed after it.</summary>
    private sealed class Scratch : IDisposable
    {
        public string Path { get; } = RunningHelper.ShortDirectory();

        public Scratch() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
