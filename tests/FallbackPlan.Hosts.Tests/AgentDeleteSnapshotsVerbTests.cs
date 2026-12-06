using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A person deletes named snapshots through the agent's own verb, on an
/// installation with no console and no CLI to hand (FR-GC-013, ADR-0080
/// Amendment 2): `delete-snapshots` says what would go and where each is held
/// without --apply, and with it takes the snapshot out of staging and the
/// set's copies under a grant derived from the passphrase it names, as
/// `retention --apply` derives its own, and the audit record names the agent
/// as who asked, where a sessionless CLI request is named `cli`. An apply
/// without a passphrase, or under one that is not the installation's, is
/// refused before anything is written, and so is a set or a request this
/// installation cannot name.
/// </summary>
[TestClass]
public sealed class AgentDeleteSnapshotsVerbTests : IDisposable
{
    private const string PassphraseText = "delete-verb-passphrase!!";
    private static readonly string SetId = new('a', 32);
    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-delete-verb", Guid.NewGuid().ToString("n"));

    private readonly string _variable = "FBP_DELETE_VERB_" + Guid.NewGuid().ToString("N");

    private string ArchivesRoot => Path.Combine(_root, "archives");

    private string StateDirectory => Path.Combine(_root, "state");

    private string SourceRoot => Path.Combine(_root, "source");

    private string VaultPath => Path.Combine(_root, "vault");

    public AgentDeleteSnapshotsVerbTests()
    {
        Directory.CreateDirectory(StateDirectory);
        InstallationFixture.Provision(StateDirectory, PassphraseText);
        Directory.CreateDirectory(SourceRoot);
        Directory.CreateDirectory(VaultPath);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day one content");

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "vault",
                    Kind = DestinationKind.LocalPath, Path = VaultPath,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = SetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = SourceRoot }],
                    Schedule = "every 4h",
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_variable, null);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public async Task ADryRun_SaysWhatWouldGoAndWhereItIsHeld_AndDeletesNothing()
    {
        var (older, _) = await TwoBackupsAsync();

        var (exit, output, error) = await RunAsync("--set", "docs", "--snapshot", older);

        Assert.AreEqual(0, exit, error);
        Assert.Contains($"{older}: would delete from staging", output, StringComparison.Ordinal);
        Assert.HasCount(2, await ListAsync(Staging, "snapshots/"), "a dry run deleted something");
        Assert.IsEmpty(await ListAsync(Staging, "tombstones/"), "a dry run wrote a request");
    }

    [TestMethod]
    public async Task AnApply_TakesTheSnapshotOutOfStagingAndTheVault()
    {
        var (older, newer) = await TwoBackupsAsync();
        Environment.SetEnvironmentVariable(_variable, PassphraseText);

        var (exit, output, error) = await RunAsync(
            "--set", SetId, "--snapshot", older, "--passphrase-env", _variable, "--apply");

        Assert.AreEqual(0, exit, error + output);
        Assert.Contains($"{older}: deleted", output, StringComparison.Ordinal);
        Assert.Contains("deletion requested for 1 snapshot(s) by agent", output, StringComparison.Ordinal);
        Assert.HasCount(1, await ListAsync(Staging, "snapshots/"), output);

        var listed = await ListSnapshotsAsync();
        Assert.IsFalse(listed.Contains(older), "the deleted snapshot is still listed");
        Assert.IsTrue(listed.Contains(newer), "the snapshot nobody named went too");

        var replica = Assert.ContainsSingle(Directory.GetDirectories(VaultPath));
        Assert.HasCount(1, await ListAsync(new LocalFileSystemObjectStore(replica), "snapshots/"), "the vault still holds it");
    }

    [TestMethod]
    public async Task AnApply_WithoutAPassphrase_IsRefusedNamingWhatItNeeds()
    {
        var (older, _) = await TwoBackupsAsync();

        var (exit, output, error) = await RunAsync("--set", "docs", "--snapshot", older, "--apply");

        Assert.AreEqual(1, exit, output);
        Assert.Contains("--passphrase-env", error, StringComparison.Ordinal);
        Assert.Contains("delete-snapshots --apply", error, StringComparison.Ordinal);
        Assert.IsEmpty(await ListAsync(Staging, "tombstones/"), "a refused apply wrote a request");
    }

    [TestMethod]
    public async Task AnApply_UnderAnotherPassphrase_IsRefusedBeforeItAuthorsAnything()
    {
        var (older, _) = await TwoBackupsAsync();
        Environment.SetEnvironmentVariable(_variable, "not-this-installation's-passphrase!!");

        var (exit, output, error) = await RunAsync(
            "--set", "docs", "--snapshot", older, "--passphrase-env", _variable, "--apply");

        Assert.AreEqual(1, exit, output);
        Assert.Contains("does not reproduce this installation's credential", error, StringComparison.Ordinal);
        Assert.IsEmpty(await ListAsync(Staging, "tombstones/"), "a refused apply wrote a request");
        Assert.HasCount(2, await ListAsync(Staging, "snapshots/"));
    }

    [TestMethod]
    public async Task ASetThisInstallationDoesNotHave_IsRefusedByName()
    {
        var (older, _) = await TwoBackupsAsync();

        var (exit, output, error) = await RunAsync("--set", "photos", "--snapshot", older);

        Assert.AreEqual(1, exit, output);
        Assert.Contains("'photos'", error, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(new[] { "--snapshot", "0123" }, "--set", DisplayName = "no set")]
    [DataRow(new[] { "--set", "docs" }, "--snapshot", DisplayName = "no snapshot")]
    public async Task ARequestThatNamesNoSetOrNoSnapshot_IsRefusedWithTheUsage(string[] arguments, string missing)
    {
        var (exit, output, error) = await RunAsync(arguments);

        Assert.AreEqual(1, exit, output);
        Assert.Contains(missing, error, StringComparison.Ordinal);
    }

    private LocalFileSystemObjectStore Staging => new(Path.Combine(ArchivesRoot, SetId));

    /// <summary>Two backups on two days, each synced to the vault; their ids, oldest first.</summary>
    private async Task<(string Older, string Newer)> TwoBackupsAsync()
    {
        await BackUpAsync(Day1);
        File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
        await BackUpAsync(Day1.AddDays(1));

        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = ArchivesRoot, StateDirectory = StateDirectory }, CancellationToken.None);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), CancellationToken.None), out var listed);
        var ordered = listed.Snapshots.OrderBy(snapshot => snapshot.CapturedAt).Select(snapshot => snapshot.SnapshotId).ToList();
        Assert.HasCount(2, ordered, "the premise: two snapshots");
        return (ordered[0], ordered[1]);
    }

    private async Task<HashSet<string>> ListSnapshotsAsync()
    {
        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = ArchivesRoot, StateDirectory = StateDirectory }, CancellationToken.None);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<SnapshotsResult>(
            await handler.ExecuteAsync(new ListSnapshotsCommand(), CancellationToken.None), out var listed);
        return [.. listed.Snapshots.Select(snapshot => snapshot.SnapshotId)];
    }

    private async Task BackUpAsync(DateTimeOffset now)
    {
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    private async Task<(int Exit, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await AgentHost.RunAsync(
            ["delete-snapshots", "--archives", ArchivesRoot, "--state", StateDirectory, .. arguments],
            output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }

    private static async Task<List<string>> ListAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
    }
}
