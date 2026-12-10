using System.Diagnostics;
using System.Runtime.Versioning;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The helper's VSS mechanism, taking and releasing real shadow copies
/// (ADR-0072 Amendments 9 and 10; FR-SNP-017). It takes a shadow copy of the
/// volume holding a folder, which VSS describes as a copy of that volume with
/// no writers and neither persistent nor kept from release, and answers a
/// name of the shadow copy's own, linked to its device, as the root and the
/// volume's mount point as the base, so the root lists and a file written
/// before the take reads through it as it was though it has changed since. It
/// names the shadow copy by the keeper's name and holds it until released,
/// recording it by that name in the registry before VSS makes it; a release
/// deletes it and then its record, and neither its name, <c>vssadmin</c> nor
/// the record shows it again. A take whose record key another account may
/// change fails, saying so, and leaves no shadow copy. The same holds through
/// the helper's surface, asked by the agent's client, and as its host runs
/// it; stopping the helper releases what it holds; and a helper process that
/// dies holding one takes its name with it and leaves its record, and the
/// next helper started over that record deletes, as it starts, the shadow
/// copy VSS may keep past its requester's death, and logs the reap.
/// </summary>
/// <remarks>
/// Only an elevated process takes a shadow copy. CI's Windows runner runs
/// every test elevated, in the suite's own step, and these are skipped
/// elsewhere, saying why. They run alone: VSS makes one shadow copy set at a
/// time on a machine, and refuses a second begun while one is being made.
/// Each records in a key of its own, so that no helper here reaps another's.
/// </remarks>
[TestClass]
[TestCategory("VolumeSnapshot")]
[DoNotParallelize]
[SupportedOSPlatform("windows")]
public sealed class VssVolumeSnapshotTests : IDisposable
{
    private const string Name = "fallbackplan-20261210T000000Z-0badf00d";

    private readonly string _folder = VssVolume.NewFolder();
    private readonly string _records = TestRecordKeys.New();

    public TestContext TestContext { get; set; } = null!;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        TestRecordKeys.Delete(_records);
    }

    [TestMethod]
    [VssCondition]
    public async Task Take_ReadsAFileAsItWasWhenTaken_ThroughTheRootItAnswers_RecordedFirst_AndAReleaseLeavesNeitherShadowCopyNorRecord()
    {
        var file = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(file, "as it was");
        var volume = VssVolume.Describe(_folder);
        bool? listedWhenRecorded = null;
        var mechanism = new VssMechanism(new WatchedRecords(
            new RegistryShadowCopyRecords(_records), snapshot => listedWhenRecorded = VssVolume.ShadowCopyIds().Contains(snapshot)));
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
            Assert.AreEqual(shadowCopy.SnapshotId, TestRecordKeys.Read(_records)[Name], "recorded by the keeper's name while it is held");
            Assert.IsFalse(listedWhenRecorded, "recorded only before VSS made it");

            await mechanism.ReleaseAsync(Name, CancellationToken.None);

            Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} is still there once released");
            Assert.IsFalse(Directory.Exists(taken.Root), $"the shadow copy's root is still there once released: {taken.Root}");
            Assert.IsFalse(VssVolume.Listed(device), $"vssadmin still lists {device} once released: {VssVolume.Shadows()}");
            Assert.IsEmpty(TestRecordKeys.Read(_records), "its record went with it");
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
    public async Task ATake_WhoseRecordKeyUsersMayChange_FailsSayingSo_AndLeavesNoShadowCopy()
    {
        TestRecordKeys.MakeChangeableByUsers(_records);
        var volume = VssVolume.Describe(_folder);
        var before = VssVolume.ShadowCopyIds();
        var mechanism = new VssMechanism(new RegistryShadowCopyRecords(_records));

        var refused = await Assert.ThrowsExactlyAsync<IOException>(async () => await mechanism.TakeAsync(volume, Name, CancellationToken.None));

        Assert.Contains("S-1-5-32-545", refused.Message, StringComparison.Ordinal);
        Assert.Contains(_records, refused.Message, StringComparison.Ordinal);
        Assert.IsNull(mechanism.ShadowCopyOf(Name));
        var after = VssVolume.ShadowCopyIds();
        Assert.IsEmpty(after.Except(before), $"a shadow copy was left that nothing records: {VssVolume.Shadows()}");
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
        var running = SnapshotHelperHost.RunAsync(
            ["--admit", Self.Account, "--address", address, "--records", _records], output, TextWriter.Null, stop.Token);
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
    public async Task AHelperProcessThatDiesHoldingAShadowCopy_TakesItsNameWithIt_LeavesItsRecord_AndTheNextHelperReapsTheShadowCopyItLeft()
    {
        var address = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
        using var helper = SnapshotHelperProcessTests.Start("--admit", Self.Account, "--address", address, "--records", _records);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = SnapshotHelperProcessTests.ReadAllSayingWhenStartedAsync(helper.StandardOutput, started);
        var error = helper.StandardError.ReadToEndAsync();
        Process? next = null;
        Task<string>? nextOutput = null;
        Task<string>? nextError = null;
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
            var shadowCopy = VssVolume.ShadowCopyIdOf(device);
            Assert.IsNotNull(shadowCopy, $"vssadmin does not list {device} while it is held: {VssVolume.Shadows()}");
            Assert.AreEqual(shadowCopy, TestRecordKeys.Read(_records)[taken.Name], "recorded by the keeper's name while it is held");

            // Ended as a crash ends it: nothing it holds is released.
            helper.Kill(entireProcessTree: true);
            Assert.IsTrue(helper.WaitForExit(TimeSpan.FromSeconds(30)), "the helper did not end when killed");

            // The name goes with the handle that held it, so with the process;
            // the record stays, as the shadow copy may: VSS was seen to keep
            // one eight minutes past its requester's death.
            Assert.IsNull(VssVolume.DeviceOf(taken.Root), $"the name {taken.Root} outlived the helper that made it");
            Assert.AreEqual(shadowCopy, TestRecordKeys.Read(_records)[taken.Name], "the record outlived the helper that wrote it");
            var left = VssVolume.Listed(device);

            // The next helper over the same records reaps it as it starts, by
            // its id, before it says it has started.
            var nextAddress = RunningHelper.AddressFor(RunningHelper.ShortDirectory());
            next = SnapshotHelperProcessTests.Start("--admit", Self.Account, "--address", nextAddress, "--records", _records);
            var nextStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            nextOutput = SnapshotHelperProcessTests.ReadAllSayingWhenStartedAsync(next.StandardOutput, nextStarted);
            nextError = next.StandardError.ReadToEndAsync();
            await Task.WhenAny(nextStarted.Task, next.WaitForExitAsync(), Task.Delay(TimeSpan.FromMinutes(3)));
            Assert.IsTrue(nextStarted.Task.IsCompleted, $"the next helper never started: {(next.HasExited ? await nextError : "it is still starting")}");

            Assert.IsFalse(VssVolume.Listed(device), $"the shadow copy at {device} is still there: {VssVolume.Shadows()}");
            Assert.IsFalse(TestRecordKeys.Read(_records).ContainsKey(taken.Name), "its record went with it");
            next.Kill(entireProcessTree: true);
            Assert.IsTrue(next.WaitForExit(TimeSpan.FromSeconds(30)), "the next helper did not end when killed");
            var reaped = (await nextOutput).Split('\n').Where(line => line.Contains("  4205 ", StringComparison.Ordinal)).ToList();
            Assert.Contains(taken.Name, Assert.ContainsSingle(reaped), StringComparison.Ordinal);
            TestContext.WriteLine(left
                ? $"The shadow copy {shadowCopy:B} outlived its helper, and the next helper deleted it by id as it started."
                : $"The shadow copy {shadowCopy:B} had gone with its helper, and the next helper found it gone and removed its record.");
        }
        finally
        {
            foreach (var each in new[] { helper, next })
            {
                if (each is { HasExited: false })
                {
                    each.Kill(entireProcessTree: true);
                }
            }

            _ = await output;
            _ = await error;
            _ = nextOutput is null ? string.Empty : await nextOutput;
            _ = nextError is null ? string.Empty : await nextError;
            next?.Dispose();
        }
    }

    /// <summary>A store of records that says, as each is written, which shadow copy it names.</summary>
    /// <param name="inner">The store.</param>
    /// <param name="written">Told the id of each shadow copy recorded, before the record is written.</param>
    private sealed class WatchedRecords(IShadowCopyRecords inner, Action<Guid> written) : IShadowCopyRecords
    {
        public IReadOnlyDictionary<string, Guid> Read() => inner.Read();

        public void Write(string name, Guid snapshot)
        {
            written(snapshot);
            inner.Write(name, snapshot);
        }

        public void Remove(string name) => inner.Remove(name);
    }
}
