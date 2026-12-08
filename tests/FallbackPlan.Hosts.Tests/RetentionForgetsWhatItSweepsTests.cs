using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A snapshot a retention pass deletes is one the catalogue forgets, as it
/// forgets a person's deletion (FR-GC-006, ADR-0080 Amendment 1): the
/// listing names only the snapshots the archive still holds, and a restore
/// of one that went is refused before it begins rather than failing on
/// records that are no longer there. A snapshot tombstoned and still in its
/// grace stays listed and restores, because it is still there. A blob the
/// pass deletes is one the catalogue stops naming among the blobs it locates
/// anything in (ADR-0232 §5), which is what a sync asks a store to hold.
/// </summary>
[TestClass]
public sealed class RetentionForgetsWhatItSweepsTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private int _runs;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ASnapshotRetentionDeleted_IsNoLongerListed()
    {
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var (swept, _) = await SweepTwoAsync(runtime, handler);

        var listed = await ListAsync(handler);
        Assert.IsFalse(
            listed.Any(snapshot => swept.Contains(snapshot.SnapshotId)),
            "a snapshot the pass deleted is still listed: " + string.Join(", ", listed.Select(snapshot => snapshot.SnapshotId[..12])));
        Assert.HasCount(VaultSnapshotCount(), listed, "the listing and the archive disagree about how many snapshots there are");
    }

    [TestMethod]
    public async Task ASnapshotRetentionDeleted_IsRefusedByARestore_BeforeItBegins()
    {
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var (swept, _) = await SweepTwoAsync(runtime, handler);

        var output = Path.Combine(_harness.WorkPath, "restored");
        var answer = await handler.ExecuteAsync(
            new RunRestoreCommand(
                swept[0],
                null,
                output,
                Source: (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout)).SourceId),
            Timeout);

        // What the snapshot alone needed went with it, so a restore that
        // began would quarantine what it could not read and file a receipt.
        Assert.IsInstanceOfType<ServiceError>(answer, out var refused, answer.GetType().Name);
        Assert.AreEqual(ServiceErrorReason.NotFound, refused.Reason, refused.Message);
        Assert.IsFalse(Directory.Exists(output), "a refused restore made its output directory");
    }

    [TestMethod]
    public async Task ABlobRetentionDeleted_IsNoLongerOneTheCatalogueLocates()
    {
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        _ = await SweepTwoAsync(runtime, handler);

        var archive = await runtime.ExistingArchiveAsync(_harness.DocsSetId, Timeout);
        Assert.IsNotNull(archive);
        using var catalogue = archive.OpenReadCatalogue();
        Assert.HasCount(
            VaultBlobCount(), catalogue.LocatedBlobs(),
            "the catalogue names a blob the pass deleted among those it locates");
    }

    [TestMethod]
    public async Task ASnapshotInItsGrace_StaysListedAndRestores()
    {
        await using var runtime = await StartAsync();
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        var (_, graced) = await SweepTwoAsync(runtime, handler);

        var listed = await ListAsync(handler);
        var inGrace = Assert.ContainsSingle(listed.Where(snapshot => snapshot.SnapshotId == graced));
        var output = Path.Combine(_harness.WorkPath, "restored");
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(
                new RunRestoreCommand(
                    inGrace.SnapshotId,
                    null,
                    output,
                    Source: (await _harness.OpenGrantedSourceAsync(handler.ExecuteAsync, "docs", null, Timeout)).SourceId),
                Timeout),
            out var restored);
        Assert.AreEqual("complete", restored.Outcome);
        var recovered = Assert.ContainsSingle(Directory.GetFiles(output, "a.txt", SearchOption.AllDirectories));
        Assert.AreEqual("third", await File.ReadAllTextAsync(recovered, Timeout));
    }

    /// <summary>
    /// Three backups of one day, of which the policy keeps the newest: the
    /// first pass tombstones the two older, a fourth backup is the grace
    /// they wait out, and the second pass deletes them and tombstones the
    /// third, which the fourth now represents the day for.
    /// </summary>
    /// <returns>The two snapshots the second pass deleted, oldest first, and the one it left in its grace.</returns>
    private async Task<(List<string> Swept, string Graced)> SweepTwoAsync(ServiceRuntime runtime, ServiceCommandHandler handler)
    {
        var grant = await _harness.ReclaimGrantAsync(handler, Timeout);
        await BackUpAsync(runtime, "first");
        await BackUpAsync(runtime, "second");
        await BackUpAsync(runtime, "third");
        var before = (await ListAsync(handler)).OrderBy(snapshot => snapshot.CapturedAt).ToList();
        Assert.HasCount(3, before, "the premise: three snapshots before any pass");

        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var first);
        await BackUpAsync(runtime, "fourth");
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: true, ReclaimGrant: grant), Timeout), out var second);
        Assert.AreEqual(
            2, VaultSnapshotCount(),
            "the premise: the second pass deleted the two older snapshots and kept the third in its grace: "
            + string.Join(" | ", first.Lines.Concat(second.Lines)));

        return ([before[0].SnapshotId, before[1].SnapshotId], before[2].SnapshotId);
    }

    private async Task<IReadOnlyList<SnapshotDescriptor>> ListAsync(ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), Timeout), out var listed);
        return listed.Snapshots;
    }

    /// <summary>The blobs at the vault, the one place the set's blobs are held.</summary>
    private int VaultBlobCount() =>
        Directory.GetFiles(Path.Combine(VaultReplica(), "blobs"), "*", SearchOption.AllDirectories).Length;

    private int VaultSnapshotCount() =>
        Directory.GetFiles(Path.Combine(VaultReplica(), "snapshots"), "*", SearchOption.AllDirectories).Length;

    private string VaultReplica() => Assert.ContainsSingle(Directory.GetDirectories(Vault));

    private async Task BackUpAsync(ServiceRuntime runtime, string content)
    {
        _harness.WriteSourceFile("docs/a.txt", content);
        var set = runtime.Configuration.BackupSets.Single();
        var when = DateTimeOffset.Now.AddMinutes(5 * ++_runs);
        var outcome = await Scheduler.Enqueue(runtime, set, when, userInitiated: true).WaitAsync(Timeout);
        Assert.AreEqual("ran", outcome.Outcome, outcome.Detail);
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        Directory.CreateDirectory(Vault);
        CaptureDay.HoldToOneDay();
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32),
                    Name = "vault",
                    Kind = DestinationKind.LocalPath,
                    Path = Vault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 4h",
                    Retention = new RetentionConfiguration { KeepDaily = 1, MinGenerations = 1 },
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));

        await _harness.SetupAsync();

        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
            },
            Timeout);
    }
}
