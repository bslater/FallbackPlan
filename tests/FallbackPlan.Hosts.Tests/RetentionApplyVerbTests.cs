using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent's `retention --apply` verb over a set's archive. It takes no
/// historic data blob from the staging archive a converted set keeps as its
/// seed, however many destinations prove they hold it: the staging trim is
/// gone (ADR-0233 Amendment 13), and the seed stays whole for the catch-up
/// that reads it until it is retired. Applying needs the installation's own passphrase,
/// because the service holds the key that publishes and not the one that
/// authorises a deletion (ADR-0055). Establishes FR-GC-009's clause that
/// retention takes no blob from a staging archive.
/// </summary>
[TestClass]
public sealed class RetentionApplyVerbTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-retention-verb", Guid.NewGuid().ToString("n"));

    private const string PassphraseText = "retention-verb-passphrase!!";
    private static readonly string SetId = new('a', 32);
    private static readonly DateTimeOffset Day1 = new(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);

    private string ArchivesRoot => Path.Combine(_root, "archives");
    private string StateDirectory => Path.Combine(_root, "state");
    private string SourceRoot => Path.Combine(_root, "source");
    private string VaultPath => Path.Combine(_root, "vault");

    /// <summary>Where a set converted from staging keeps its old archive as a seed (ADR-0233 §2).</summary>
    private string SeedPath => Path.Combine(ArchivesRoot, SetId);

    /// <summary>The set's metadata copy here, where a tombstone it writes would land beside its destinations.</summary>
    private string MetadataPath => Path.Combine(StateDirectory, "sets", SetId);

    public RetentionApplyVerbTests()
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
                new DestinationConfiguration
                {
                    Id = new string('2', 32), Name = "friend",
                    Kind = DestinationKind.Peer,
                    Fingerprint = new string('b', 64),
                    Endpoint = "127.0.0.1:9",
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
                    Destinations =
                    [
                        new SetDestinationReference
                        {
                            Ref = "vault",
                            Retention = new RetentionConfiguration { MinGenerations = 10 },
                        },
                        new SetDestinationReference { Ref = "friend" },
                    ],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(StateDirectory, "config.json"));
    }

    [TestMethod]
    public async Task RetentionApplyVerb_TakesNoHistoricBlobFromAConvertedSetsSeed_ThatEveryDestinationHolds()
    {
        var variable = "FBP_RETENTION_VERB_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, PassphraseText);
        try
        {
            // Three days of backups, each shipped straight to the vault; the
            // unreachable peer is recorded without failing the pass.
            await BackUpAsync(Day1);
            File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
            await BackUpAsync(Day1.AddDays(1));
            File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day three content");
            await BackUpAsync(Day1.AddDays(2));

            // The peer's row as a proven sync leaves it, so that every
            // destination vouches for every historic blob: the most the trim
            // ever needed before it would take one.
            var syncedAt = (ulong)DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds();
            var ledger = DestinationSyncStore.Open(StateDirectory);
            ledger.RecordSuccess(SetId, "friend", 0, syncedAt, syncedSequence: 1_000_000);
            ledger.RecordVerification(
                SetId, "friend", objects: 4, population: 12, verifiedSequence: 1_000_000, sampleCursor: null,
                syncedAt);

            // The set as one converted from staging finds it: its old archive
            // kept as the seed, made here from the vault's copy, which is the
            // same archive.
            CopyDirectory(Directory.GetDirectories(VaultPath).Single(), SeedPath);
            var seed = new LocalFileSystemObjectStore(SeedPath);
            var before = await ListAsync(seed, "blobs/data/");
            Assert.HasCount(3, before, "the premise: three days of data in the seed");

            var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var exit = await RunAgentAsync(
                ["retention", "--archives", ArchivesRoot, "--state", StateDirectory,
                    "--passphrase-env", variable, "--apply"],
                output, error, CancellationToken.None);

            Assert.AreEqual(0, exit, error.ToString());
            Assert.DoesNotContain("trimmed:", output.ToString(), StringComparison.Ordinal);
            CollectionAssert.AreEquivalent(before, await ListAsync(seed, "blobs/data/"));

            var replica = new LocalFileSystemObjectStore(Directory.GetDirectories(VaultPath).Single());
            Assert.HasCount(3, await ListAsync(replica, "blobs/data/"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public async Task RetentionApplyVerb_APassphraseThatIsNotTheInstallations_IsRefusedBeforeItAuthorsAnything()
    {
        // The service holds the key that publishes and not the key that
        // authorises a deletion (ADR-0055), so the verb re-derives that
        // authority from the passphrase — and a wrong passphrase must be
        // caught HERE, against the stored credential, not discovered later
        // as tombstones nothing can verify. A fresh archive holds no
        // tombstone to disagree with, which is exactly why the check cannot
        // wait for the sweep's own proof.
        var variable = "FBP_RETENTION_VERB_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "not this installation's passphrase at all");
        try
        {
            await BackUpAsync(Day1);
            File.WriteAllText(Path.Combine(SourceRoot, "a.txt"), "day two content");
            await BackUpAsync(Day1.AddDays(1));

            var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            var exit = await RunAgentAsync(
                ["retention", "--archives", ArchivesRoot, "--state", StateDirectory,
                    "--passphrase-env", variable, "--apply"],
                output, error, CancellationToken.None);

            Assert.AreEqual(1, exit, output.ToString());
            Assert.Contains("does not reproduce this installation's credential", error.ToString(), StringComparison.Ordinal);

            Assert.IsEmpty(await ListAsync(new LocalFileSystemObjectStore(MetadataPath), "tombstones/"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [TestMethod]
    public async Task RetentionApplyVerb_WithoutAPassphrase_IsRefusedNamingWhatItNeeds()
    {
        // A set-up installation runs with no passphrase at all, so the verb
        // is easy to invoke without one — and a dry run needs none. Applying
        // does, and the refusal says so rather than passing the question on
        // to the service, whose answer is written for a console.
        await BackUpAsync(Day1);

        var dryOutput = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var dryError = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var dry = await RunAgentAsync(
            ["retention", "--archives", ArchivesRoot, "--state", StateDirectory],
            dryOutput, dryError, CancellationToken.None);
        Assert.AreEqual(0, dry, dryError.ToString());

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var exit = await RunAgentAsync(
            ["retention", "--archives", ArchivesRoot, "--state", StateDirectory, "--apply"],
            output, error, CancellationToken.None);

        Assert.AreEqual(1, exit, output.ToString());
        Assert.Contains("--passphrase-env", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("authorises a deletion", error.ToString(), StringComparison.Ordinal);
    }

    private static Task<int> RunAgentAsync(
        string[] arguments, StringWriter output, StringWriter error, CancellationToken cancellationToken)
    {
        return AgentHost.RunAsync(arguments, output, error, cancellationToken);
    }

    private async Task BackUpAsync(DateTimeOffset now)
    {
        using var passphrase = Passphrase.Create(PassphraseText);
        var result = await AgentPass.RunAsync(ArchivesRoot, StateDirectory, now, CancellationToken.None);
        Assert.AreEqual(1, result.Ran, string.Join("; ", result.Sets.Select(set => $"{set.Outcome}:{set.Detail}")));
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static async Task<List<string>> ListAsync(LocalFileSystemObjectStore store, string prefix)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse(prefix), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return keys;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
