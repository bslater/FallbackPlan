using FallbackPlan.Agent;
using FallbackPlan.Application;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// No pass sweeps a staging archive (ADR-0233 Amendment 14). A converted
/// set's staging archive is the seed its catch-up reads history from, retired
/// whole once a destination holds that history (FR-DEST-015). What it held is
/// proven where it lands, at each destination (FR-VER-002), not where it
/// waits. This suite does not establish FR-VER-009, which that amendment
/// withdraws.
/// </summary>
/// <remarks>
/// The archive is the one an older build left (<see cref="OlderBuildStaging"/>),
/// synced to the vault as that build's sync left it. A second path is away,
/// so the drain keeps the archive across the pass.
/// </remarks>
[TestClass]
public sealed class StagingArchiveUnsweptTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string SecondVault => Path.Combine(_harness.WorkPath, "vault-two");

    [TestMethod]
    public async Task Pass_ReadsNoStagingArchiveThrough_RepairsNothingThere_AndKeepsNoRecordOfASweep()
    {
        WriteConfiguration();
        await OlderBuildStaging.BackUpAsync(_harness);
        await OlderBuildStaging.SyncAsync(_harness, "vault", Vault, Timeout);
        var victim = FirstDataBlob(_harness.RepositoryPath);
        var rotted = Rot(victim);

        await using var runtime = await StartAsync();
        var pass = await Scheduler.RunPassAsync(runtime, DateTimeOffset.Now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);
        await pass.Drills.WaitAsync(Timeout);

        Assert.IsTrue(File.Exists(victim), "the premise: the drain kept the archive, waiting on the path away");
        CollectionAssert.AreEqual(
            rotted, await File.ReadAllBytesAsync(victim, Timeout),
            "nothing reads the staging archive through, so nothing finds the rot to replace it");
        Assert.IsFalse(
            File.Exists(Path.Combine(_harness.StateDirectory, "staging-sweeps.json")),
            "no sweep runs, so none keeps a record");
        Assert.DoesNotContain(
            notice => notice.Key.StartsWith($"staging-damaged:{_harness.DocsSetId}", StringComparison.Ordinal)
                || notice.Key.StartsWith($"staging-sweep-stalled:{_harness.DocsSetId}", StringComparison.Ordinal),
            runtime.Notices.Unacknowledged);
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    private static string FirstDataBlob(string root) =>
        Directory.GetFiles(Path.Combine(root, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .First();

    /// <summary>Flips one byte in the middle of the file, and returns what it now holds.</summary>
    private static byte[] Rot(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        return bytes;
    }

    /// <summary>The set over the vault and a second path, which is away: its folder does not exist.</summary>
    private void WriteConfiguration()
    {
        _harness.WriteSourceFile("docs/report.txt", "the words worth keeping");
        _harness.WriteSourceFile("docs/big.bin", new string('b', 300_000));
        Directory.CreateDirectory(Vault);

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations =
            [
                new DestinationConfiguration
                {
                    Id = new string('1', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
                },
                new DestinationConfiguration
                {
                    Id = new string('2', 32), Name = "vault-two", Kind = DestinationKind.LocalPath, Path = SecondVault,
                },
            ],
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Destinations =
                    [
                        new SetDestinationReference { Ref = "vault" },
                        new SetDestinationReference { Ref = "vault-two" },
                    ],
                    // A staging set, as the older build named it.
                    DirectShip = false,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }

    private async Task<ServiceRuntime> StartAsync()
    {
        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                ConvertsStagingSets = true,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume.
                VolumeIdentityOverride = path => path.Contains("vault", StringComparison.Ordinal) ? 2UL : 1UL,
            },
            Timeout);
    }
}
