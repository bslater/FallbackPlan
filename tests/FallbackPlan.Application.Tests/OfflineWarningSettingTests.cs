using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// How long a destination may stay offline before it is warned of (FR-DEST-022,
/// ADR-0233 §4): a destination's <c>offline_warning_days</c>, seven where it
/// names none, a whole number of days above zero. Every file written before
/// schema 14 says seven by not mentioning it.
/// </summary>
[TestClass]
public sealed class OfflineWarningSettingTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize() => _directory = Directory.CreateTempSubdirectory("fbp-offline-warning-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    public void ADestinationNamingNoTime_IsWarnedOfAfterSevenDays()
    {
        Save(offlineWarningDays: null);

        var destination = Assert.ContainsSingle(ClientConfiguration.Load(ConfigPath).Destinations);

        Assert.IsNull(destination.OfflineWarningDays);
        Assert.AreEqual(TimeSpan.FromDays(7), destination.OfflineWarningAfter);
    }

    [TestMethod]
    public void ADestinationsOwnTime_IsReadAndKept()
    {
        Save(offlineWarningDays: 2);

        var destination = Assert.ContainsSingle(ClientConfiguration.Load(ConfigPath).Destinations);

        Assert.AreEqual(2, destination.OfflineWarningDays);
        Assert.AreEqual(TimeSpan.FromDays(2), destination.OfflineWarningAfter);
        Assert.Contains("\"offline_warning_days\": 2", File.ReadAllText(ConfigPath), StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-3)]
    public void ATimeOfNoDaysOrFewer_IsRefusedNamingTheDestination(int days)
    {
        var refused = Assert.ThrowsExactly<ClientStateException>(() => Save(offlineWarningDays: days));

        Assert.Contains("'vault'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("offline_warning_days", refused.Message, StringComparison.Ordinal);
        Assert.IsFalse(File.Exists(ConfigPath), "a refused configuration must not reach the disk");
    }

    [TestMethod]
    public void AFileOfSchema13_LoadsWithEveryDestinationAtTheDefault()
    {
        var vault = Path.Combine(_directory, "vault");
        File.WriteAllText(ConfigPath, $$"""
            { "schema_version": 13,
              "destinations": [ { "id": "{{new string('1', 32)}}", "name": "vault", "kind": "local-path",
                                  "path": {{System.Text.Json.JsonSerializer.Serialize(vault)}} } ],
              "backup_sets": [] }
            """);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual(ClientConfiguration.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.AreEqual(TimeSpan.FromDays(7), Assert.ContainsSingle(loaded.Destinations).OfflineWarningAfter);
    }

    [TestMethod]
    public void TheSchemaRises_WithTheOfflineTime()
    {
        // Unknown fields are refused, so a file carrying the time is a
        // compatibility event for any build that cannot read it.
        Assert.IsGreaterThanOrEqualTo(14, ClientConfiguration.CurrentSchemaVersion);
    }

    private void Save(int? offlineWarningDays) =>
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
                    Path = Path.Combine(_directory, "vault"),
                    OfflineWarningDays = offlineWarningDays,
                },
            ],
        }.Save(ConfigPath);
}
