using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's VSS mechanism, taking and releasing real shadow copies
/// (ADR-0072 Amendment 9; FR-SNP-017). It takes a shadow copy of the volume
/// holding a folder, which VSS describes as a copy of that volume with no
/// writers and neither persistent nor kept from release, and answers a name
/// of the shadow copy's own, linked to its device, as the root and the
/// volume's mount point as the base, so the root lists and a file written
/// before the take reads through it as it was though it has changed since. It
/// names the shadow copy by the keeper's name and holds it until released; a
/// release deletes it, and neither its name nor <c>vssadmin</c> shows it
/// again. The same holds through the helper's surface, asked by the agent's
/// client, and as its host runs it; stopping the helper releases what it
/// holds; and a helper process that dies holding one leaves neither its name
/// nor the shadow copy behind, with nothing for the next to reap.
/// </summary>
/// <remarks>
/// Only an elevated process takes a shadow copy. CI's Windows runner runs
/// every test elevated, in the suite's own step, and these are skipped
/// elsewhere, saying why. They run alone: VSS makes one shadow copy set at a
/// time on a machine, and refuses a second begun while one is being made.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class VssVolumeSnapshotTests : IDisposable
{
    private const string Name = "fallbackplan-20261210T000000Z-0badf00d";

    /// <summary>
    /// How long a shadow copy may outlive the helper process that died
    /// holding it: past the longest COM takes to run down what a client that
    /// is gone held, three missed two-minute pings, however soon VSS learns
    /// of the death. The test says how long it took.
    /// </summary>
    private static readonly TimeSpan GoneWithin = TimeSpan.FromMinutes(8);

    private readonly string _folder = VssVolume.NewFolder();

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    [VssCondition]
    public async Task Take_ReadsAFileAsItWasWhenTaken_ThroughTheRootItAnswers_AndAReleaseLeavesNoShadowCopy()
    {
        var file = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(file, "as it was");
        var volume = VssVolume.Describe(_folder);
        var mechanism = new VssMechanism();
        try
        {
            var taken = await mechanism.TakeAsync(volume, Name, CancellationToken.None);
            File.WriteAllText(file, "as it is now");

            Assert.AreEqual(volume.MountPoint, taken.Base, "a read path is relative to the volume's mount point");
            Assert.AreEqual(Name, Assert.ContainsSingle(await mechanism.NamesAsync(CancellationToken.None)), "held by the keeper's name");
            var shadowCopy = mechanism.ShadowCopyOf(Name);
            Assert.IsNotNull(shadowCopy, "the keeper's name maps to the shadow copy it holds");
            Assert.AreEqual(ShadowCopyName.RootOf(shadowCopy.SnapshotId), taken.Root, "a name of the shadow copy's own, as a root");
            var device = ShadowCopyName.TargetOf(shadowCopy.DeviceObject!);
            Assert.AreEqual(device, VssVolume.DeviceOf(taken.Root), "the name links to the shadow copy's device");
            Assert.IsTrue(Directory.Exists(taken.Root), $"the shadow copy's root is not there while it is held: {taken.Root}");
            Assert.IsNotEmpty(Directory.EnumerateFileSystemEntries(taken.Root), $"the shadow copy's root lists nothing: {taken.Root}");
            Assert.AreEqual("as it was", VssVolume.ReadThrough(file, taken.Root, taken.Base));
            Assert.AreEqual("as it is now", File.ReadAllText(file), "the volume itself is as it was left");
            Assert.AreEqual(
                ((VolumeSnapshotOffer.Vss)volume.Offer).VolumeGuidPath, shadowCopy.OriginalVolumeName, ignoreCase: true, "a copy of the volume offered");
            Assert.AreEqual(Vss.NoWriters, shadowCopy.Attributes & Vss.NoWriters, $"taken with no writers: attributes 0x{shadowCopy.Attributes:X}");
            Assert.AreEqual(
                0, shadowCopy.Attributes & (Vss.Persistent | Vss.NoAutoRelease), $"going with its requester: attributes 0x{shadowCopy.Attributes:X}");
            Assert.IsTrue(VssVolume.Listed(device), $"vssadmin does not list {device} while it is held: {VssVolume.Shadows()}");

            await mechanism.ReleaseAsync(Name, CancellationToken.None);

            Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} is still there once released");
            Assert.IsFalse(Directory.Exists(taken.Root), $"the shadow copy's root is still there once released: {taken.Root}");
            Assert.IsFalse(VssVolume.Listed(device), $"vssadmin still lists {device} once released: {VssVolume.Shadows()}");
            Assert.IsEmpty(await mechanism.NamesAsync(CancellationToken.None));
            Assert.IsNull(mechanism.ShadowCopyOf(Name));
        }
        finally
        {
            await mechanism.ReleaseAsync(Name, CancellationToken.None);
        }
    }

    [TestMethod]
    [VssCondition]
    public async Task ThroughTheHelpersSurface_AClientTakesAShadowCopy_ReadsThroughIt_AndReleasesIt()
    {
        var file = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(file, "as it was");
        await using var helper = await VssHelper.StartAsync();

        var taken = await helper.TakeAsync(_folder);
        File.WriteAllText(file, "as it is now");

        Assert.StartsWith(SnapshotKeeper.NamePrefix, taken.Name, StringComparison.Ordinal);
        Assert.AreEqual(VssVolume.Describe(_folder).MountPoint, taken.Base);
        var device = VssVolume.DeviceOf(taken.Root);
        Assert.IsNotNull(device, $"the root {taken.Root} names nothing while it is held");
        Assert.IsTrue(Directory.Exists(taken.Root), $"the shadow copy's root is not there while it is held: {taken.Root}");
        Assert.AreEqual("as it was", VssVolume.ReadThrough(file, taken.Root, taken.Base));
        Assert.AreEqual(
            new HelperMessage.Released(taken.Name),
            await helper.Client().AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
        Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} is still there once released");
        Assert.IsFalse(Directory.Exists(taken.Root), $"the shadow copy's root is still there once released: {taken.Root}");
        Assert.IsFalse(VssVolume.Listed(device), $"vssadmin still lists {device} once released: {VssVolume.Shadows()}");
    }

    [TestMethod]
    [VssCondition]
    public async Task StoppingTheHelper_ReleasesEveryShadowCopyItHolds()
    {
        var helper = await VssHelper.StartAsync();
        HelperMessage.Taken[] taken;
        string?[] devices;
        try
        {
            taken = [await helper.TakeAsync(_folder), await helper.TakeAsync(_folder)];
            devices = [.. taken.Select(each => VssVolume.DeviceOf(each.Root))];
            Assert.AreNotEqual(taken[0].Root, taken[1].Root, "two shadow copies, each a name of its own");
            Assert.IsNotNull(devices[0], $"{taken[0].Root} names nothing while it is held");
            Assert.IsNotNull(devices[1], $"{taken[1].Root} names nothing while it is held");
            Assert.AreNotEqual(devices[0], devices[1], "two shadow copies, each a device of its own");
        }
        finally
        {
            await helper.DisposeAsync();
        }

        foreach (var (each, device) in taken.Zip(devices))
        {
            Assert.IsNull(VssVolume.DeviceOf(each.Root), $"{each.Name}'s name is still there once the helper stopped: {each.Root}");
            Assert.IsFalse(VssVolume.Listed(device!), $"vssadmin still lists {device} once the helper stopped: {VssVolume.Shadows()}");
        }
    }

    [TestMethod]
    [VssCondition]
    public async Task TheHelperAsItsHostRunsIt_TakesAShadowCopy_AndReleasesIt()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var running = SnapshotHelperHost.RunAsync(["--admit", Self.Account, "--address", address], output, TextWriter.Null, stop.Token);
        try
        {
            var client = new SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromMinutes(3) };

            var answer = await SnapshotHelperHostTests.AskOnceListeningAsync(client, new HelperMessage.Take(_folder), running);

            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, $"{answer}{Environment.NewLine}{output}");
            Assert.IsTrue(Directory.Exists(taken.Root), $"the shadow copy's root is not there while it is held: {taken.Root}");
            Assert.IsNotEmpty(Directory.EnumerateFileSystemEntries(taken.Root), $"the shadow copy's root lists nothing: {taken.Root}");
            Assert.AreEqual(
                new HelperMessage.Released(taken.Name),
                await client.AskAsync(new HelperMessage.Release(taken.Name), CancellationToken.None));
            Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} is still there once released");
            Assert.IsFalse(Directory.Exists(taken.Root), $"the shadow copy's root is still there once released: {taken.Root}");
        }
        finally
        {
            await stop.CancelAsync();
            Assert.AreEqual(0, await running, output.ToString());
        }
    }

    [TestMethod]
    [VssCondition]
    public async Task AHelperProcessThatDiesHoldingAShadowCopy_LeavesNoneBehind_AndNothingToReap()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var helper = SnapshotHelperProcessTests.Start("--admit", Self.Account, "--address", address);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = SnapshotHelperProcessTests.ReadAllSayingWhenStartedAsync(helper.StandardOutput, started);
        var error = helper.StandardError.ReadToEndAsync();
        try
        {
            await Task.WhenAny(started.Task, helper.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(30)));
            Assert.IsTrue(started.Task.IsCompleted, $"the helper never started: {(helper.HasExited ? await error : "it is still starting")}");
            var client = new SnapshotHelperClient(address) { AnswerWithin = TimeSpan.FromMinutes(3) };
            var answer = await client.AskAsync(new HelperMessage.Take(_folder), CancellationToken.None);
            Assert.IsInstanceOfType<HelperMessage.Taken>(answer, out var taken, answer.ToString());
            Assert.IsTrue(Directory.Exists(taken.Root), $"the shadow copy's root is not there while it is held: {taken.Root}");
            var device = VssVolume.DeviceOf(taken.Root);
            Assert.IsNotNull(device, $"the root {taken.Root} names nothing while it is held");
            Assert.IsTrue(VssVolume.Listed(device), $"vssadmin does not list {device} while it is held: {VssVolume.Shadows()}");

            // Ended as a crash ends it: nothing it holds is released.
            helper.Kill(entireProcessTree: true);
            Assert.IsTrue(helper.WaitForExit(TimeSpan.FromSeconds(30)), "the helper did not end when killed");

            // The name goes with the handle that held it, so with the process.
            Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} outlived the helper that made it");
            var since = Stopwatch.StartNew();
            while (VssVolume.Listed(device) && since.Elapsed < GoneWithin)
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
            }

            Assert.IsFalse(
                VssVolume.Listed(device),
                $"the shadow copy at {device} outlived the helper that took it by {since.Elapsed}: {VssVolume.Shadows()}");
            TestContext.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"The shadow copy went {since.Elapsed.TotalSeconds:F1} s after its helper was killed."));
        }
        finally
        {
            if (!helper.HasExited)
            {
                helper.Kill(entireProcessTree: true);
            }

            _ = await output;
            _ = await error;
        }
    }
}
