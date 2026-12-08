using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A staging set is converted to direct-ship at upgrade (ADR-0233 §2): at
/// the first load of a configuration naming one, and at the next pass for
/// one written into the file by hand, the set is made direct-ship and the
/// configuration saved, as a person's flip does. Its staging archive stays as
/// a seed source and the migration carries its history to its destinations.
/// A set with a live run is converted once the run settles. The service and
/// <c>agent run</c> convert; a runtime started without asking leaves a
/// staging set as it stands. Establishes FR-DEST-015's conversion at upgrade.
/// </summary>
[TestClass]
public sealed class StagingConversionTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task AStartingService_ConvertsAStagingSet_AndSavesTheConfiguration()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: false);

        await using var runtime = await StartAsync(converts: true);

        Assert.IsTrue(runtime.Configuration.BackupSets.Single().DirectShip);
        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
    }

    [TestMethod]
    public async Task ARuntimeNotAskedToConvert_LeavesAStagingSetAsItStands()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: false);

        await using var runtime = await StartAsync(converts: false);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsFalse(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
    }

    [TestMethod]
    public async Task AConvertedSet_CarriesItsStagedHistoryToItsDestination_AndKeepsTheArchiveAsASeedSource()
    {
        WriteConfiguration(directShip: false);
        _harness.WriteSourceFile("docs/report.txt", "backed up while the set staged");

        // A backup made the old way, into the staging archive, while the
        // vault is away: only the staging archive holds it.
        await using (var before = await StartAsync(converts: false))
        {
            var set = before.Configuration.BackupSets.Single();
            var outcome = await Scheduler.Enqueue(before, set, DateTimeOffset.Now, userInitiated: true)
                .WaitAsync(Timeout);
            Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        }

        // The upgrade, with the vault back: the set is converted, and the
        // pass seeds the vault from the staging archive, which stays.
        Directory.CreateDirectory(Vault);
        await using var runtime = await StartAsync(converts: true);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(2), Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsTrue(runtime.Configuration.BackupSets.Single().DirectShip);
        var replica = Assert.ContainsSingle(Directory.GetDirectories(Vault));
        Assert.HasCount(1, Directory.GetFiles(Path.Combine(replica, "snapshots"), "*", SearchOption.AllDirectories));
        Assert.IsTrue(
            File.Exists(Path.Combine(_harness.ArchivesRoot, _harness.DocsSetId, "repository-format")),
            "the staging archive stays as a seed source until it is retired");
        Assert.IsTrue(
            File.Exists(Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId, "repository-format")),
            "the converted set's metadata was migrated into its metadata store");
    }

    [TestMethod]
    public async Task AStagingSetWrittenIntoTheFileByHand_IsConvertedByTheNextPass()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        await using var runtime = await StartAsync(converts: true);

        WriteConfiguration(directShip: false);
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
    }

    [TestMethod]
    public async Task ASetWithALiveRun_IsConvertedOnceTheRunSettles()
    {
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: true);
        _harness.WriteSourceFile("docs/report.txt", "held mid-run");
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        await using var runtime = await StartAsync(
            converts: true,
            enteredScanning: async (_, token) =>
            {
                entered.Release();
                await release.WaitAsync(token);
            });

        var set = runtime.Configuration.BackupSets.Single();
        var run = Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true);
        await entered.WaitAsync(Timeout);

        // Swapping the archive out from under a live run is what the shape
        // rule refuses a person, and the conversion waits for it the same way.
        WriteConfiguration(directShip: false);
        var during = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await during.Transfers.WaitAsync(Timeout);
        Assert.IsFalse(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);

        release.Release();
        await run.WaitAsync(Timeout);
        var after = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now.AddMinutes(1), Timeout);
        await after.Transfers.WaitAsync(Timeout);
        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
    }

    [TestMethod]
    public async Task TheServicesOwnPass_ConvertsAStagingSet()
    {
        // `agent run --once` starts its runtime through AgentPass, the
        // service's own composition, and so converts without being asked.
        Directory.CreateDirectory(Vault);
        WriteConfiguration(directShip: false);
        await _harness.SetupAsync();

        await AgentPass.RunAsync(_harness.ArchivesRoot, _harness.StateDirectory, DateTimeOffset.Now, Timeout);

        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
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
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vault is
                // told apart by name.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
