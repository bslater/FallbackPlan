using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A converted set's staging archive is drained and removed without a person
/// (ADR-0233 §2): a pass whose catch-up has seeded every destination retires
/// it, with the check the retirement command makes (FR-DEST-016), resolves
/// the notice that announced it, and raises one saying it was retired and
/// what went with it. An archive still holding what no destination has is
/// kept, as is one under a set with a live run, and a runtime not asked to
/// convert retires nothing. Establishes FR-DEST-016's automatic retirement.
/// </summary>
[TestClass]
public sealed class StagingDrainTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly LoggingComposition _logging =
        LoggingComposition.Create(new LoggingOptions { Default = LogLevel.Debug, RingCapacity = 4096 });

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string StagingPath => Path.Combine(_harness.ArchivesRoot, _harness.DocsSetId);

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    private string Retirable => $"staging-retirable:{_harness.DocsSetId}";

    private string Retired => $"staging-retired:{_harness.DocsSetId}";

    private const int StagingArchiveKept = 3804;

    public void Dispose()
    {
        _timeout.Dispose();
        _logging.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task APassThatSeededEveryDestination_RetiresTheStagingArchive_AndSaysWhatWent()
    {
        var snapshot = await StageABackupWhileTheVaultIsAwayAsync();
        Directory.CreateDirectory(Vault);

        await using var runtime = await StartAsync(converts: true);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsFalse(Directory.Exists(StagingPath), "a drained staging archive is retired by the pass");
        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key == Retirable),
            "the notice that announced the archive is resolved");
        var said = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == Retired));
        Assert.Contains("'docs'", said.Message, StringComparison.Ordinal);
        Assert.Contains("retired", said.Message, StringComparison.Ordinal);

        // What staging held restores from the vault alone.
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var output = Path.Combine(_harness.WorkPath, "restored");
        var source = await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout);
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(new RunRestoreCommand(snapshot, null, output, Source: source.SourceId), Timeout),
            out var restored);
        Assert.AreEqual("complete", restored.Outcome);
        var recovered = Assert.ContainsSingle(Directory.GetFiles(output, "report.txt", SearchOption.AllDirectories));
        Assert.AreEqual("backed up while the set staged", await File.ReadAllTextAsync(recovered, Timeout));
    }

    [TestMethod]
    public async Task AStagingArchiveHoldingWhatNoDestinationHas_IsKept()
    {
        await StageABackupWhileTheVaultIsAwayAsync();

        // Converted, with the vault still away: nothing has been seeded.
        await using var runtime = await StartAsync(converts: true);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));
        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Retired));

        // The check reads the whole archive, so it waits for every
        // destination's catch-up: none was made while the vault was away.
        Assert.IsFalse(
            _logging.Ring.Read(0, 4096, LogLevel.Debug).Records.Any(record => record.EventId == StagingArchiveKept),
            "the retirement check is not made while a destination is away");
    }

    [TestMethod]
    public async Task ARuntimeNotAskedToConvert_RetiresNothing()
    {
        await StageABackupWhileTheVaultIsAwayAsync();
        Directory.CreateDirectory(Vault);

        // A person's flip, seeded by the pass: retiring it stays theirs.
        WriteConfiguration(directShip: true);
        await using var runtime = await StartAsync(converts: false);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Retirable));
    }

    [TestMethod]
    public async Task AStagingArchiveUnderALiveRun_IsRetiredOnceTheRunSettles()
    {
        await StageABackupWhileTheVaultIsAwayAsync();
        Directory.CreateDirectory(Vault);
        _harness.WriteSourceFile("docs/later.txt", "taken while the pass ran");
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        await using var runtime = await StartAsync(
            converts: true,
            enteredScanning: async (_, token) =>
            {
                entered.Release();
                await release.WaitAsync(token);
            });

        // The live run may still read the staging archive for content it
        // reuses, so the pass leaves it standing.
        var run = Scheduler.Enqueue(
            runtime, runtime.Configuration.BackupSets.Single(), DateTimeOffset.Now, userInitiated: true);
        await entered.WaitAsync(Timeout);
        var during = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await during.Transfers.WaitAsync(Timeout);
        Assert.IsTrue(File.Exists(Path.Combine(StagingPath, "repository-format")));

        release.Release();
        Assert.AreEqual("ran", (await run.WaitAsync(Timeout)).Outcome);
        var after = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(3), Timeout);
        await after.Transfers.WaitAsync(Timeout);
        Assert.IsFalse(Directory.Exists(StagingPath));
    }

    /// <summary>A backup made the old way, into the staging archive, while the vault is away.</summary>
    /// <returns>The snapshot it took.</returns>
    private async Task<string> StageABackupWhileTheVaultIsAwayAsync()
    {
        WriteConfiguration(directShip: false);
        _harness.WriteSourceFile("docs/report.txt", "backed up while the set staged");
        await using var before = await StartAsync(converts: false);
        var outcome = await Scheduler.Enqueue(
                before, before.Configuration.BackupSets.Single(), DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);

        var handler = new ServiceCommandHandler(before, RemoteBindingState.Off);
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        return Assert.ContainsSingle(listed.Snapshots).SnapshotId;
    }

    private void WriteConfiguration(bool directShip) =>
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new()
                {
                    Id = new string('1', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [new() { Ref = "vault" }],
                    DirectShip = directShip,
                },
            ],
        }.Save(ConfigurationPath);

    private async Task<ServiceRuntime> StartAsync(
        bool converts, Func<string, CancellationToken, ValueTask>? enteredScanning = null)
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ConvertsStagingSets = converts,
                EnteredScanning = enteredScanning,
                Logging = _logging,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vault is
                // told apart by name.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
