using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper's whole surface, asked over its own boundary
/// (ADR-0072 Amendment 3; FR-SNP-017): take a volume snapshot of the volume
/// holding a path, which the helper probes itself; release one it took, by
/// name; and reap, by name, every volume snapshot of its own prefix as it
/// starts and each that outlives the longest it holds one. It holds at most
/// eight at once. Asked to describe itself, it says whether it takes a kind
/// of volume snapshot at all, probing nothing, taking nothing, and without
/// waiting for a take being made (ADR-0072 Amendment 8).
/// </summary>
[TestClass]
public sealed class SnapshotHelperSurfaceTests
{
    private const string Ext4 = "this root is on ext4 with no volume manager; captures will be live";

    [TestMethod]
    public async Task Take_APathOnAVolumeThatOffersOne_AnswersTheNameTheRootAndTheBaseTheReadPathIsRelativeTo()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        var answer = await helper.Client().AskAsync(new HelperMessage.Take(Path.Combine(volume, "docs")), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken);
        Assert.StartsWith("fallbackplan-", taken.Name, StringComparison.Ordinal);
        Assert.AreEqual(Path.Combine(helper.Directory, "snapshots", taken.Name), taken.Root);
        Assert.AreEqual(volume, taken.Base, "a Btrfs volume snapshot is read relative to its subvolume's root");
        Assert.AreEqual(taken.Name, Assert.ContainsSingle(helper.Mechanism.Taken));
    }

    [TestMethod]
    public async Task Take_ProbesThePathItself_AndAVolumeThatOffersNoneIsRefusedWithItsReason()
    {
        await using var helper = await RunningHelper.StartAsync();
        var plain = helper.Volumes.None(Path.Combine(helper.Directory, "plain"), Ext4);

        var answer = await helper.Client().AskAsync(new HelperMessage.Take(plain), CancellationToken.None);

        Assert.AreEqual(new HelperMessage.Refused(Ext4), answer);
        Assert.IsEmpty(helper.Mechanism.Taken, "no mechanism is asked for a volume that offers none");
    }

    [TestMethod]
    public async Task Take_WithNoMechanismBuiltForTheOffer_IsRefusedSayingSo()
    {
        // What the helper ships with in this step: no mechanism at all.
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Mechanisms = [] });
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        var answer = await helper.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        Assert.Contains("btrfs", refused.Reason, StringComparison.Ordinal);
        Assert.EndsWith("captures will be live", refused.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task Take_APathThatIsNotFull_IsRefusedUnprobed()
    {
        await using var helper = await RunningHelper.StartAsync();

        var answer = await helper.Client().AskAsync(new HelperMessage.Take(Path.Combine("relative", "path")), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer);
        Assert.AreEqual(0, helper.Volumes.Described, "a path the helper would read against its own working folder is never probed");
        Assert.IsEmpty(helper.Mechanism.Taken);
    }

    [TestMethod]
    public async Task Release_ANameItTook_ReleasesIt_AndASecondReleaseOfItIsRefused()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();
        var taken = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

        var first = await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
        var second = await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);

        Assert.AreEqual(new HelperMessage.Released(taken.Name), first);
        Assert.IsInstanceOfType<HelperMessage.Refused>(second);
        Assert.AreEqual(taken.Name, Assert.ContainsSingle(helper.Mechanism.Released));
        Assert.IsFalse(Directory.Exists(taken.Root));
    }

    [TestMethod]
    public async Task Release_ANameItDidNotTake_IsRefused_AndReleasesNothing()
    {
        const string Theirs = "an-administrators-own-snapshot";
        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.Leave(Theirs));

        var answer = await helper.Client().AskAsync(new HelperMessage.Release(Theirs), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        Assert.Contains(Theirs, refused.Reason, StringComparison.Ordinal);
        Assert.IsEmpty(helper.Mechanism.Released, "a caller releases only what the helper took");
    }

    [TestMethod]
    public async Task Take_AMechanismThatFails_IsRefusedWithWhatItSaid_AndHoldsNothing()
    {
        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.FailTakes = true);
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();

        for (var each = 0; each < 9; each++)
        {
            var answer = await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
            Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
            Assert.Contains("no room", refused.Reason, StringComparison.Ordinal);
        }

        helper.Mechanism.FailTakes = false;
        Assert.IsInstanceOfType<HelperMessage.Taken>(
            await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None),
            "a take that failed holds nothing against the limit");
    }

    [TestMethod]
    public async Task Release_AMechanismThatFails_IsRefused_AndTheVolumeSnapshotStaysHeldUntilItGoes()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();
        var taken = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

        helper.Mechanism.FailReleases = true;
        var refused = await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);
        helper.Mechanism.FailReleases = false;
        var released = await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(refused, out var why);
        Assert.Contains("busy", why.Reason, StringComparison.Ordinal);
        Assert.AreEqual(new HelperMessage.Released(taken.Name), released, "it was still the helper's to release");
    }

    [TestMethod]
    public async Task Stop_ReleasesEveryVolumeSnapshotItHolds_AndStopsListening()
    {
        var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client(TimeSpan.FromSeconds(5));
        var first = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        var second = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        var given = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        await client.AskAsync(new HelperMessage.Release(given.Name), CancellationToken.None);

        await helper.Server.DisposeAsync();

        CollectionAssert.AreEquivalent(new[] { given.Name, first.Name, second.Name }, helper.Mechanism.Released.ToArray());
        Assert.IsFalse(Directory.Exists(first.Root));
        Assert.IsFalse(Directory.Exists(second.Root));
        if (!OperatingSystem.IsWindows())
        {
            Assert.IsFalse(File.Exists(SnapshotHelperAddress.SocketIn(helper.Address)), "its socket goes with it");
        }

        await Assert.ThrowsExactlyAsync<SnapshotHelperUnavailableException>(
            async () => await client.AskAsync(new HelperMessage.Release(first.Name), CancellationToken.None));
        await helper.DisposeAsync();
    }

    [TestMethod]
    public async Task Start_ReapsEveryVolumeSnapshotOfItsOwnPrefix_AndNoOther()
    {
        string[] ours = ["fallbackplan-20261201T000000Z-0badf00d", "fallbackplan-garbled"];
        string[] others = ["fallbackplanned-elsewhere", "another-tool-20261201T000000Z-0badf00d", "x-fallbackplan-20261201T000000Z-1"];

        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.Leave([.. ours, .. others]));

        CollectionAssert.AreEquivalent(ours, helper.Mechanism.Released.ToArray());
    }

    [TestMethod]
    public async Task Held_AtMostEightAtOnce_TheNinthIsRefused_UntilOneIsReleased()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();

        List<HelperMessage.Taken> held = [];
        for (var each = 0; each < 8; each++)
        {
            held.Add((HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None));
        }

        var ninth = await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        Assert.IsInstanceOfType<HelperMessage.Refused>(ninth, out var refused);
        Assert.Contains("8", refused.Reason, StringComparison.Ordinal);
        Assert.HasCount(8, helper.Mechanism.Taken, "the ninth reaches no mechanism");

        await client.AskAsync(new HelperMessage.Release(held[3].Name), CancellationToken.None);
        var again = await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Taken>(again);
        Assert.HasCount(8, held.Select(taken => taken.Name).Distinct(StringComparer.Ordinal), "every name is its own");
    }

    [TestMethod]
    public async Task Expiry_OneOutlivingTheLongestHold_IsReleasedByName_AndAYoungerOneAndAnotherPrefixAreKept()
    {
        const string Theirs = "another-tool-20200101T000000Z-00000001";
        var time = new ManualTime(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        await using var helper = await RunningHelper.StartAsync(
            configure: options => options with { Time = time, SweepEvery = TimeSpan.FromMilliseconds(20) },
            before: mechanism => mechanism.Leave(Theirs));
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();

        var older = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        time.Advance(TimeSpan.FromHours(23));
        var younger = (HelperMessage.Taken)await client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None);
        await Task.Delay(200);
        Assert.IsEmpty(helper.Mechanism.Released, "nothing has outlived 24 hours yet");

        time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        await Eventually(() => helper.Mechanism.Released.Contains(older.Name));
        await Task.Delay(200);

        Assert.AreEqual(older.Name, Assert.ContainsSingle(helper.Mechanism.Released));
        Assert.DoesNotContain(younger.Name, helper.Mechanism.Released);
        Assert.DoesNotContain(Theirs, helper.Mechanism.Released, "another prefix is never reaped");
        Assert.IsInstanceOfType<HelperMessage.Refused>(
            await client.AskAsync(new HelperMessage.Release(older.Name), CancellationToken.None),
            "one reaped is no longer the helper's to release");
    }

    [TestMethod]
    public async Task Describe_AKindAMechanismTakes_AnswersThatItTakesIt_ProbingNothing_AndTakingNothing()
    {
        await using var helper = await RunningHelper.StartAsync();

        var answer = await helper.Client().AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None);

        Assert.AreEqual(new HelperMessage.Takes("btrfs"), answer);
        Assert.AreEqual(0, helper.Volumes.Described, "a description names no path, so nothing is probed");
        Assert.IsEmpty(helper.Mechanism.Taken);
    }

    [TestMethod]
    [DataRow("vss", "VSS")]
    [DataRow("apfs", "APFS")]
    [DataRow("zfs", "ZFS")]
    [DataRow("lvm", "LVM")]
    public async Task Describe_AKindNoMechanismTakes_IsRefusedNamingIt_InTheWordsOfAReasonToReadLive(string kind, string named)
    {
        await using var helper = await RunningHelper.StartAsync();

        var answer = await helper.Client().AskAsync(new HelperMessage.Describe(kind), CancellationToken.None);

        Assert.AreEqual(
            new HelperMessage.Refused($"this snapshot helper has no mechanism that takes {named} volume snapshots yet; captures will be live"),
            answer);
    }

    [TestMethod]
    public async Task Describe_WithNoMechanismAtAll_RefusesEveryKind()
    {
        // What a macOS helper is today, and a Windows one was until its host
        // gave it VSS's mechanism (2026-12, ADR-0072 Amendment 9).
        await using var helper = await RunningHelper.StartAsync(configure: options => options with { Mechanisms = [] });
        var client = helper.Client();

        foreach (var kind in VolumeSnapshotOffer.Kinds)
        {
            Assert.IsInstanceOfType<HelperMessage.Refused>(
                await client.AskAsync(new HelperMessage.Describe(kind), CancellationToken.None), kind);
        }
    }

    [TestMethod]
    public async Task Describe_IsAnswered_WhileATakeIsStillBeingMade()
    {
        await using var helper = await RunningHelper.StartAsync(before: mechanism => mechanism.Holding = new TaskCompletionSource());
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));
        var client = helper.Client();
        var take = client.AskAsync(new HelperMessage.Take(volume), CancellationToken.None).AsTask();

        var answer = await client.AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.AreEqual(new HelperMessage.Takes("btrfs"), answer);
        Assert.IsFalse(take.IsCompleted, "the take is still held");
        helper.Mechanism.Holding!.SetResult();
        Assert.IsInstanceOfType<HelperMessage.Taken>(await take);
    }

    internal static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(deadline, DateTime.UtcNow, "the condition never held");
            await Task.Delay(20);
        }
    }
}

/// <summary>A clock a test moves by hand; its timers still run in real time.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
}
