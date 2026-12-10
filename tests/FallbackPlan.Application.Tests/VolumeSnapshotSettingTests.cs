using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// A set's setting to capture through a volume snapshot (FR-SNP-018, ADR-0072
/// Amendment 6): <c>capture_through_volume_snapshot</c>, a choice of the set,
/// written only where it is made. A set that says nothing reads its roots
/// live, as every set before the setting did, so a file written before schema
/// 16 loads with every set off. A value that is not true or false is refused
/// at load, naming the setting.
/// </summary>
[TestClass]
public sealed class VolumeSnapshotSettingTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize() => _directory = Directory.CreateTempSubdirectory("fbp-vss-setting-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    private static BackupSetConfiguration Set(string name, char id) => new()
    {
        Id = new string(id, 32),
        Name = name,
        Roots = [new BackupRootConfiguration { Path = "/data/" + name }],
        Destinations = [new SetDestinationReference { Ref = "vault" }],
    };

    private static ClientConfiguration WithSets(params BackupSetConfiguration[] sets) => new()
    {
        SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
        Destinations =
        [
            new DestinationConfiguration
            {
                Id = new string('1', 32),
                Name = "vault",
                Kind = DestinationKind.LocalPath,
                Path = "/mnt/vault",
            },
        ],
        BackupSets = sets,
    };

    [TestMethod]
    public void ASetThatSaysNothing_DoesNotCaptureThroughAVolumeSnapshot()
    {
        Assert.IsFalse(Set("docs", 'a').CaptureThroughVolumeSnapshot);
    }

    [TestMethod]
    public void TheSetting_RoundTripsUnderItsName_AndIsWrittenOnlyWhereItIsMade()
    {
        WithSets(
            Set("docs", 'a') with { CaptureThroughVolumeSnapshot = true },
            Set("photos", 'b')).Save(ConfigPath);

        var text = File.ReadAllText(ConfigPath);
        Assert.Contains("\"capture_through_volume_snapshot\": true", text, StringComparison.Ordinal);
        Assert.AreEqual(1, text.Split("capture_through_volume_snapshot").Length - 1, "a set that reads live writes nothing");
        var loaded = ClientConfiguration.Load(ConfigPath);
        Assert.IsTrue(loaded.FindSet("docs")!.CaptureThroughVolumeSnapshot);
        Assert.IsFalse(loaded.FindSet("photos")!.CaptureThroughVolumeSnapshot);
    }

    [TestMethod]
    public void AFileOfSchema15_LoadsWithEverySetReadLive()
    {
        File.WriteAllText(ConfigPath, """
            {
              "schema_version": 15,
              "destinations": [
                { "id": "11111111111111111111111111111111", "name": "vault", "kind": "local-path", "path": "/mnt/vault" }
              ],
              "backup_sets": [
                {
                  "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                  "name": "docs",
                  "roots": [ { "path": "/data/docs" } ],
                  "direct_ship": true,
                  "destinations": [ { "ref": "vault" } ]
                }
              ]
            }
            """);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual(ClientConfiguration.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.IsFalse(Assert.ContainsSingle(loaded.BackupSets).CaptureThroughVolumeSnapshot);
    }

    [TestMethod]
    [DataRow("\"yes\"")]
    [DataRow("1")]
    [DataRow("null")]
    public void ASettingThatIsNotTrueOrFalse_IsRefusedAtLoad_NamingIt(string value)
    {
        File.WriteAllText(ConfigPath, $$"""
            {
              "schema_version": {{ClientConfiguration.CurrentSchemaVersion}},
              "destinations": [
                { "id": "11111111111111111111111111111111", "name": "vault", "kind": "local-path", "path": "/mnt/vault" }
              ],
              "backup_sets": [
                {
                  "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                  "name": "docs",
                  "roots": [ { "path": "/data/docs" } ],
                  "direct_ship": true,
                  "capture_through_volume_snapshot": {{value}},
                  "destinations": [ { "ref": "vault" } ]
                }
              ]
            }
            """);

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
        Assert.Contains("capture_through_volume_snapshot", refusal.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheSchemaRises_WithTheSetting()
    {
        // Unknown fields are refused, so a file carrying the setting is a
        // compatibility event for any build that cannot read it.
        Assert.AreEqual(16, ClientConfiguration.CurrentSchemaVersion);
    }
}
