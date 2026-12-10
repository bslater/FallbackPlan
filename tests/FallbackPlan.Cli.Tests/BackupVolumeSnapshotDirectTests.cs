using FallbackPlan.Application;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// Direct mode does not ask the snapshot helper (FR-SNP-018, ADR-0072
/// Amendment 6). A backup of a set that asks to capture through a volume
/// snapshot reads its roots live, records 1, completes, and says that direct
/// mode did not ask the helper, which the service's backups of the set do. A
/// set that does not ask is told nothing of it.
/// </summary>
[TestClass]
public sealed class BackupVolumeSnapshotDirectTests : IDisposable
{
    private const string NotAsked =
        "consistency    live — direct mode does not ask the snapshot helper; the service's backups of this set do";

    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    private string Tree => Path.Combine(_cli.WorkPath, "tree");

    [TestMethod]
    public async Task ASetThatAsks_IsReadLiveInDirectMode_AndItsBackupSaysTheHelperWasNotAsked()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/a.txt", "alpha");
        WriteSet(asks: true);

        var backup = await _cli.RunAsync("backup", "--set", "docs");

        Assert.AreEqual(0, backup.ExitCode, backup.All);
        Assert.Contains(NotAsked, backup.Output, StringComparison.Ordinal);
        Assert.Contains("status         complete", backup.Output, StringComparison.Ordinal);
        Assert.AreEqual((byte)1, await RecordedMethodAsync());
    }

    [TestMethod]
    public async Task ASetThatDoesNotAsk_IsToldNothingOfTheHelper()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/a.txt", "alpha");
        WriteSet(asks: false);

        var backup = await _cli.RunAsync("backup", "--set", "docs");

        Assert.AreEqual(0, backup.ExitCode, backup.All);
        Assert.DoesNotContain("snapshot helper", backup.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("consistency", backup.Output, StringComparison.Ordinal);
        Assert.AreEqual((byte)1, await RecordedMethodAsync());
    }

    private void WriteSet(bool asks) => new ClientConfiguration
    {
        SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
        Destinations =
        [
            new DestinationConfiguration
            {
                Id = new string('1', 32),
                Name = "vault",
                Kind = DestinationKind.LocalPath,
                Path = Path.Combine(_cli.WorkPath, "vault"),
            },
        ],
        BackupSets =
        [
            new BackupSetConfiguration
            {
                Id = new string('d', 32),
                Name = "docs",
                Roots = [new BackupRootConfiguration { Path = Tree }],
                Destinations = [new SetDestinationReference { Ref = "vault" }],
                CaptureThroughVolumeSnapshot = asks,
            },
        ],
    }.Save(Path.Combine(_cli.StatePath, "config.json"));

    private async Task<byte> RecordedMethodAsync()
    {
        using var session = await _cli.OpenSessionAsync();
        using var catalogue = Catalogue.Open(session.CataloguePath, session.Repository.RepositoryId);
        return Assert.ContainsSingle(catalogue.EnumerateSnapshots()).ConsistencyMethod;
    }
}
