using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Repository;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A set the configuration file says stages ships straight all the same
/// (ADR-0233 §1): a person may write the old shape back into the file by
/// hand, or the conversion may fail to save, and nothing the service does
/// with the set reads that word. Before any pass converts it, a person's run
/// of such a set ships to its destination and keeps no staging archive, the
/// service lists it as shipping straight, a save asking to keep it staging is
/// refused and one naming no shape writes it back as shipping straight, its
/// removal names the metadata store it leaves, a restore source opened on it
/// is that store, and the retirement command finds no staging archive to
/// retire rather than saying its backups live in one. Establishes FR-DEST-015.
/// </summary>
[TestClass]
public sealed class HandWrittenStagingFlagTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.StateDirectory, "vault");

    private string ConfigurationPath => Path.Combine(_harness.StateDirectory, "config.json");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task APersonsRun_ShipsToItsDestination_AndKeepsNoStagingArchive()
    {
        _harness.WriteSourceFile("docs/report.txt", "backed up after the file was edited by hand");
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();

        var set = runtime.Configuration.BackupSets.Single();
        Assert.IsFalse(set.DirectShip, "the file says the set stages");
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);

        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        Assert.IsFalse(
            File.Exists(Path.Combine(_harness.RepositoryPath, RepositoryLifecycle.DescriptorKey.Value)),
            "no staging archive is made for the set");
        Assert.IsTrue(
            File.Exists(Path.Combine(
                _harness.StateDirectory, "sets", _harness.DocsSetId, RepositoryLifecycle.DescriptorKey.Value)),
            "the run wrote the set's metadata store");
        Assert.IsTrue(
            Directory.EnumerateFiles(Vault, "*", SearchOption.AllDirectories).Any(),
            "the run shipped to the vault");
    }

    [TestMethod]
    public async Task TheService_ListsItAsShippingStraight()
    {
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<BackupSetsResult>(
            await handler.ExecuteAsync(new ListBackupSetsCommand(), Timeout), out var listed);

        Assert.AreEqual(true, listed.Sets.Single().DirectShip);
    }

    [TestMethod]
    public async Task ASaveAskingToKeepItStaging_IsRefused()
    {
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();

        Assert.IsInstanceOfType<ServiceError>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault"], DirectShip: false)),
            Timeout), out var refused);

        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refused.Reason);
        Assert.Contains("No set stages", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASaveNamingNoShape_WritesItBackAsShippingStraight()
    {
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var set = runtime.Configuration.BackupSets.Single();

        Assert.IsInstanceOfType<AcknowledgedResult>(await handler.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                set.Id, set.Name, _harness.SourceRoot, set.Schedule, [], [], ["vault"])),
            Timeout));

        Assert.IsTrue(ClientConfiguration.Load(ConfigurationPath).BackupSets.Single().DirectShip);
    }

    [TestMethod]
    public async Task ItsRemoval_NamesTheMetadataStoreItLeaves()
    {
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new DeleteBackupSetCommand("docs"), Timeout), out var removed);

        Assert.IsTrue(
            removed.Lines.Any(line => line.Contains("metadata store", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, removed.Lines));
        Assert.IsFalse(
            removed.Lines.Any(line => line.Contains("staging", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, removed.Lines));
    }

    [TestMethod]
    public async Task ARestoreSourceOpenedOnIt_IsItsMetadataStore()
    {
        _harness.WriteSourceFile("docs/report.txt", "browsed after the file was edited by hand");
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var set = runtime.Configuration.BackupSets.Single();
        var outcome = await Scheduler.Enqueue(runtime, set, DateTimeOffset.Now, userInitiated: true)
            .WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
            await handler.ExecuteAsync(
                new OpenRestoreSourceCommand("docs", Envelope: await _harness.RestoreGrantAsync(handler.ExecuteAsync, Timeout)),
                Timeout),
            out var opened);

        Assert.AreEqual("metadata store", opened.Location);
    }

    [TestMethod]
    public async Task TheRetireCommand_FindsNoStagingArchive_RatherThanCallingItsBackupsStaged()
    {
        await using var runtime = await StartAsync();
        WriteBackToStagingByHand();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(new RetireStagingCommand("docs"), Timeout), out var refused);

        Assert.Contains("holds no staging archive to retire", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Writes the set's old shape back into the file once the service has
    /// started, so the start's conversion has not seen it.
    /// </summary>
    private void WriteBackToStagingByHand() => _harness.WriteConfiguration("every 1h", directShip: false);

    private async Task<ServiceRuntime> StartAsync()
    {
        _harness.WriteConfiguration("every 1h");
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vault is
                // told apart by name.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
