using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A person deletes named snapshots through the agent's own verb, on an
/// installation with no console and no CLI to hand (FR-GC-013, ADR-0080
/// Amendment 2): `delete-snapshots` says what would go and where each is held
/// without --apply, and with it takes the snapshot out of the set's archive
/// and its copies under a grant derived from the passphrase it names, as
/// `retention --apply` derives its own, and the audit record names the agent
/// as who asked, where a sessionless CLI request is named `cli`. An apply
/// without a passphrase, or under one that is not the installation's, is
/// refused before anything is written, and so is an apply to a set made under
/// another passphrase than the one that opens the installation's others, and a
/// set or a request this installation cannot name. A set configured here but
/// never backed up holds no snapshot, and is told so by its name, dry run or
/// apply, as the service tells every client (ADR-0080 Amendment 3).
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
                    DirectShip = true,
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
    public async Task ADryRunThroughTheService_SaysInItsLinesWhereEachSnapshotIsHeld()
    {
        var (older, _) = await TwoBackupsAsync();

        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = ArchivesRoot, StateDirectory = StateDirectory }, CancellationToken.None);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<DeleteSnapshotsResult>(
            await handler.ExecuteAsync(new DeleteSnapshotsCommand(SetId, [older]), CancellationToken.None), out var dry);

        Assert.AreEqual(
            $"docs: would delete {older[..12]}… from this machine and from vault", Assert.ContainsSingle(dry.Lines));
    }

    [TestMethod]
    public async Task ADryRun_SaysWhatWouldGoAndWhereItIsHeld_AndDeletesNothing()
    {
        var (older, _) = await TwoBackupsAsync();

        var (exit, output, error) = await RunAsync("--set", "docs", "--snapshot", older);

        Assert.AreEqual(0, exit, error);
        Assert.Contains($"{older}: would delete from this machine", output, StringComparison.Ordinal);
        Assert.DoesNotContain("staging", output, StringComparison.Ordinal);
        Assert.HasCount(2, await ListAsync(SetMetadata, "snapshots/"), "a dry run deleted something");
        Assert.IsEmpty(await ListAsync(SetMetadata, "tombstones/"), "a dry run wrote a request");
    }

    [TestMethod]
    public async Task AnApply_TakesTheSnapshotOutOfTheSetAndTheVault()
    {
        var (older, newer) = await TwoBackupsAsync();
        Environment.SetEnvironmentVariable(_variable, PassphraseText);

        var (exit, output, error) = await RunAsync(
            "--set", SetId, "--snapshot", older, "--passphrase-env", _variable, "--apply");

        Assert.AreEqual(0, exit, error + output);
        Assert.Contains($"{older}: deleted", output, StringComparison.Ordinal);
        Assert.Contains("deletion requested for 1 snapshot(s) by agent", output, StringComparison.Ordinal);
        Assert.HasCount(1, await ListAsync(SetMetadata, "snapshots/"), output);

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
        Assert.IsEmpty(await ListAsync(SetMetadata, "tombstones/"), "a refused apply wrote a request");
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
        Assert.IsEmpty(await ListAsync(SetMetadata, "tombstones/"), "a refused apply wrote a request");
        Assert.HasCount(2, await ListAsync(SetMetadata, "snapshots/"));
    }

    [TestMethod]
    public async Task AnApply_ToASetMadeUnderAnotherPassphrase_IsRefusedByName_ThoughThePassphraseOpensTheOthers()
    {
        // The passphrase reproduces the credential the installation's own set
        // records, so it derives a grant, but not for a set provisioned under
        // another passphrase: that set is named, and nothing is asked of it.
        await TwoBackupsAsync();
        var photos = await AddSetMadeUnderAnotherPassphraseAsync("photos");
        Environment.SetEnvironmentVariable(_variable, PassphraseText);

        var (exit, output, error) = await RunAsync(
            "--set", "photos", "--snapshot", new string('0', 64), "--passphrase-env", _variable, "--apply");

        Assert.AreEqual(1, exit, output);
        Assert.Contains("the passphrase does not open set 'photos'", error, StringComparison.Ordinal);
        Assert.DoesNotContain("reproduce this installation's credential", error, StringComparison.Ordinal);
        Assert.IsEmpty(await ListAsync(MetadataOf(photos), "tombstones/"));
        Assert.IsEmpty(await ListAsync(SetMetadata, "tombstones/"), "a refused apply wrote a request for the other set");
    }

    [TestMethod]
    public async Task AnApply_ToASetNotYetBackedUp_SaysItHoldsNoSnapshot_NotThatAnotherPassphraseMadeIt()
    {
        // The passphrase opens the set that has an archive; the set beside it
        // has none yet, so nothing was made under any passphrase there and
        // there is nothing to delete.
        await TwoBackupsAsync();
        AddSet("photos");
        Environment.SetEnvironmentVariable(_variable, PassphraseText);

        var (exit, output, error) = await RunAsync(
            "--set", "photos", "--snapshot", new string('0', 64), "--passphrase-env", _variable, "--apply");

        // The service's own answer, as the CLI and the console are given it.
        Assert.AreEqual(2, exit, output);
        Assert.Contains("No backup set 'photos' has an archive here, so it holds no snapshot to delete", error, StringComparison.Ordinal);
        Assert.DoesNotContain("made under another one", error, StringComparison.Ordinal);
        Assert.IsEmpty(await ListAsync(SetMetadata, "tombstones/"), "a refused apply wrote a request for the other set");
    }

    [TestMethod]
    public async Task ADryRun_OfASetNotYetBackedUp_NamesTheSetAsItIsConfigured()
    {
        await TwoBackupsAsync();
        var photos = AddSet("photos");

        var (exit, output, error) = await RunAsync("--set", "photos", "--snapshot", new string('0', 64));

        Assert.AreEqual(2, exit, output);
        Assert.Contains("No backup set 'photos' has an archive here", error, StringComparison.Ordinal);
        Assert.DoesNotContain(photos, error, StringComparison.Ordinal);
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

    /// <summary>
    /// The set's metadata copy here: the set ships straight to the vault, and
    /// every object that is not a blob, a snapshot or a request among them,
    /// is kept here too.
    /// </summary>
    private LocalFileSystemObjectStore SetMetadata => MetadataOf(SetId);

    private LocalFileSystemObjectStore MetadataOf(string setId) => new(Path.Combine(StateDirectory, "sets", setId));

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

    /// <summary>
    /// Configures a second set and provisions it write-only under a passphrase
    /// that is not the installation's, with a salt of its own; its id.
    /// </summary>
    private async Task<string> AddSetMadeUnderAnotherPassphraseAsync(string name)
    {
        var id = AddSet(name);

        await using var runtime = await ServiceRuntime.StartAsync(
            new ServiceOptions { ArchivesRoot = ArchivesRoot, StateDirectory = StateDirectory }, CancellationToken.None);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), CancellationToken.None), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var parameters = RepositoryCreationSettings.Default.KdfParameters;
        using var passphrase = Passphrase.Create("another-passphrase-entirely!!");
        using var authority = WriteOnlyDerivation.Derive(passphrase, parameters, salt, KdfValidationMode.OpenRepository);
        var envelope = Convert.ToHexStringLower(WriteOnlyProvisioning.SealProvision(
            Convert.FromHexString(description.RestoreGrantRecipient!), authority, salt, parameters));
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(new ProvisionWriteOnlySetCommand(name, envelope), CancellationToken.None));
        return id;
    }

    /// <summary>Configures a second set, never backed up, beside the first; its id.</summary>
    private string AddSet(string name)
    {
        var id = new string('b', 32);
        var configurationPath = Path.Combine(StateDirectory, "config.json");
        var configuration = ClientConfiguration.Load(configurationPath);
        new ClientConfiguration
        {
            SchemaVersion = configuration.SchemaVersion,
            Destinations = configuration.Destinations,
            BackupSets =
            [
                .. configuration.BackupSets,
                new BackupSetConfiguration
                {
                    Id = id,
                    Name = name,
                    Roots = [new BackupRootConfiguration { Path = SourceRoot }],
                    Schedule = "every 4h",
                    Destinations = [new SetDestinationReference { Ref = "vault" }],
                    DirectShip = true,
                },
            ],
        }.Save(configurationPath);
        return id;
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
