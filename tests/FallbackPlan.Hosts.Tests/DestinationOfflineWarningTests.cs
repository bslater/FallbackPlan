using FallbackPlan.Agent;
using FallbackPlan.Application;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A destination that has not answered for longer than its stated time is
/// warned of on the console (FR-DEST-022, ADR-0233 §4): a notice naming it,
/// how long it has been away and the sets that back up to it, raised by a
/// pass and resolved by the first pass after it answers. A sync that reached
/// it, or a probe that did, is an answer; a destination never reached is
/// measured from when the service first saw it. Each destination is held to
/// its own time, seven days where it names none.
/// </summary>
[TestClass]
public sealed class DestinationOfflineWarningTests : IDisposable
{
    private const string VaultId = "11111111111111111111111111111111";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(3));
    private readonly DateTimeOffset _start = DateTimeOffset.Now;

    private CancellationToken Timeout => _timeout.Token;

    private string Vault => Path.Combine(_harness.WorkPath, "vault");

    private string Spare => Path.Combine(_harness.WorkPath, "spare");

    private static string Offline => $"destination-offline:{VaultId}";

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ADestinationAwayLongerThanItsTime_IsWarnedOf_NamingIt_HowLong_AndItsSets()
    {
        await using var runtime = await StartAsync(vaultPresent: true);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        var warning = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == Offline));
        Assert.Contains("'vault'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("8 days", warning.Message, StringComparison.Ordinal);
        Assert.Contains("7 days", warning.Message, StringComparison.Ordinal);
        Assert.Contains("'docs'", warning.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ADestinationAwayWithinItsTime_IsNotWarnedOf()
    {
        await using var runtime = await StartAsync(vaultPresent: true);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(6));

        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));
    }

    [TestMethod]
    public async Task TheWarning_Resolves_OnceTheDestinationAnswers()
    {
        await using var runtime = await StartAsync(vaultPresent: true);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline), "the premise: warned");

        Directory.CreateDirectory(Vault);
        await PassAsync(runtime, _start.AddDays(9));

        Assert.IsFalse(
            runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline),
            "a destination that answered is no longer away");
    }

    [TestMethod]
    public async Task ADestinationNeverReached_IsMeasuredFromWhenTheServiceFirstSawIt()
    {
        await using var runtime = await StartAsync(vaultPresent: false);
        await PassAsync(runtime, _start);

        await PassAsync(runtime, _start.AddDays(6));
        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));
    }

    [TestMethod]
    public async Task ADestinationsOwnTime_IsTheOneItIsHeldTo()
    {
        await using var runtime = await StartAsync(vaultPresent: true, offlineWarningDays: 1);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(2).AddMinutes(1));

        var warning = Assert.ContainsSingle(runtime.Notices.Unacknowledged.Where(notice => notice.Key == Offline));
        Assert.Contains("2 days", warning.Message, StringComparison.Ordinal);
        Assert.Contains("1 day", warning.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AProbeThatReachedTheDestination_CountsAsItAnswering()
    {
        await using var runtime = await StartAsync(vaultPresent: false);
        await PassAsync(runtime, _start);

        // Reached a day before the pass, by a probe and nothing else.
        Directory.CreateDirectory(Vault);
        var configuration = runtime.Configuration;
        var probed = await DestinationProbe.ProbeAsync(
            runtime, configuration.BackupSets.Single(), configuration.FindDestination("vault")!,
            (ulong)_start.AddDays(7).ToUnixTimeMilliseconds(), Timeout);
        Assert.IsTrue(probed.Viable, probed.Detail);
        Directory.Delete(Vault, recursive: true);

        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));

        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));
    }

    [TestMethod]
    public async Task AProbeOfAKindNotYetServed_IsNoAnswer_AndSaysWhichKind()
    {
        // A reserved kind is a stated incapacity (FR-DEST-005): nothing
        // answered, and the probe names the kind it cannot serve.
        await using var runtime = await StartAsync(vaultPresent: true);
        var reserved = new DestinationConfiguration { Id = new string('9', 32), Name = "reserved", Kind = DestinationKind.Dropbox };

        var probed = await DestinationProbe.ProbeAsync(
            runtime, runtime.Configuration.BackupSets.Single(), reserved, (ulong)_start.ToUnixTimeMilliseconds(), Timeout);

        Assert.IsFalse(probed.Viable);
        Assert.AreEqual("destination kind 'Dropbox' is not yet supported", probed.Detail);
    }

    [TestMethod]
    public async Task ADestinationNoSetBacksUpTo_IsNoLongerWarnedOf()
    {
        await using var runtime = await StartAsync(vaultPresent: true);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline), "the premise: warned");

        // The set moves to another destination; the vault stays declared.
        Directory.CreateDirectory(Spare);
        WriteConfiguration(offlineWarningDays: null, vaultDeclared: true, setRef: "spare");
        await PassAsync(runtime, _start.AddDays(9));

        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));
    }

    [TestMethod]
    public async Task ADestinationTakenOutOfTheConfiguration_IsNoLongerWarnedOf()
    {
        await using var runtime = await StartAsync(vaultPresent: true);
        await PassAsync(runtime, _start);
        Directory.Delete(Vault, recursive: true);
        await PassAsync(runtime, _start.AddDays(8).AddMinutes(1));
        Assert.IsTrue(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline), "the premise: warned");

        Directory.CreateDirectory(Spare);
        WriteConfiguration(offlineWarningDays: null, vaultDeclared: false, setRef: "spare");
        await PassAsync(runtime, _start.AddDays(9));

        Assert.IsFalse(runtime.Notices.Unacknowledged.Any(notice => notice.Key == Offline));
    }

    private async Task PassAsync(ServiceRuntime runtime, DateTimeOffset now)
    {
        var pass = await Scheduler.RunPassAsync(runtime, now, Timeout);
        await pass.Transfers.WaitAsync(Timeout);

        // The pass's drill reads the vault after its transfers, and Windows
        // will not delete a folder holding a file that is open.
        await pass.Drills.WaitAsync(Timeout);
    }

    private async Task<ServiceRuntime> StartAsync(bool vaultPresent, int? offlineWarningDays = null)
    {
        if (vaultPresent)
        {
            Directory.CreateDirectory(Vault);
        }

        _harness.WriteSourceFile("docs/report.txt", "worth keeping");
        WriteConfiguration(offlineWarningDays, vaultDeclared: true, setRef: "vault");

        await _harness.SetupAsync();
        return await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = _harness.StateDirectory,
                // The placement condition (ADR-0051) judges by volume, and the
                // fixture's every path shares one real volume: the vault is
                // told apart by name.
                VolumeIdentityOverride = path =>
                    path.Contains("vault", StringComparison.Ordinal) || path.Contains("spare", StringComparison.Ordinal)
                        ? 2UL
                        : 1UL,
            },
            Timeout);
    }

    private void WriteConfiguration(int? offlineWarningDays, bool vaultDeclared, string setRef)
    {
        List<DestinationConfiguration> destinations =
        [
            new()
            {
                Id = new string('5', 32), Name = "spare", Kind = DestinationKind.LocalPath, Path = Spare,
            },
        ];
        if (vaultDeclared)
        {
            destinations.Add(new()
            {
                Id = VaultId, Name = "vault", Kind = DestinationKind.LocalPath, Path = Vault,
                OfflineWarningDays = offlineWarningDays,
            });
        }

        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            Destinations = destinations,
            BackupSets =
            [
                new BackupSetConfiguration
                {
                    Id = _harness.DocsSetId,
                    Name = "docs",
                    Roots = [new BackupRootConfiguration { Path = _harness.SourceRoot }],
                    Schedule = "every 1h",
                    Destinations = [new() { Ref = setRef }],
                    DirectShip = true,
                },
            ],
        }.Save(Path.Combine(_harness.StateDirectory, "config.json"));
    }
}
