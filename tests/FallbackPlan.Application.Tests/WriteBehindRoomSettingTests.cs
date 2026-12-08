using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// The size of the write-behind room (FR-DEST-021, ADR-0196 Amendment 9): the
/// grammar a person writes in the configuration file, a whole number and a
/// binary unit, and the one place it is written, the installation's
/// <c>write_behind_room</c>.
/// </summary>
/// <remarks>
/// <para>
/// Strict, with the defect named, as the byte rates are: a size this build
/// misreads is a room nobody asked for, so a form it cannot read is refused at
/// load, and a decimal unit is refused with the binary one named rather than
/// guessed. Zero is a size: a room of nothing keeps no copy, and the sync after
/// the run fills the store from the peer.
/// </para>
/// <para>
/// Every file written before schema 13 says "1 GiB" by not mentioning the
/// room, which is the size Amendment 8 fixed.
/// </para>
/// </remarks>
[TestClass]
public sealed class WriteBehindRoomSettingTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize() => _directory = Directory.CreateTempSubdirectory("fbp-write-behind-room-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    [DataRow("0 B", 0L)]
    [DataRow("1 B", 1L)]
    [DataRow("512 KiB", 512L << 10)]
    [DataRow("256 MiB", 256L << 20)]
    [DataRow("2 GiB", 2L << 30)]
    [DataRow("1 TiB", 1L << 40)]
    [DataRow("4GiB", 4L << 30)]
    [DataRow("  64 MiB ", 64L << 20)]
    public void ASize_ReadsAsAWholeNumberOfBinaryUnits(string text, long bytes)
    {
        Assert.AreEqual(bytes, Parse(text).Bytes);
    }

    [TestMethod]
    public void ASize_KeepsItsTextForDisplay()
    {
        Assert.AreEqual("2 GiB", Parse(" 2 GiB ").Text);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("large")]
    [DataRow("2")]
    [DataRow("GiB")]
    [DataRow("1.5 GiB")]
    [DataRow("-1 GiB")]
    [DataRow("2 GiB/s")]
    [DataRow("2 gib")]
    public void ASizeThisBuildCannotRead_IsRefusedWithTheGrammarNamed(string text)
    {
        Assert.IsFalse(ByteSize.TryParse(text, out var size, out var defect));
        Assert.IsNull(size);
        Assert.Contains("2 GiB", defect!, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("1 GB")]
    [DataRow("500 MB")]
    [DataRow("4 kB")]
    public void ADecimalUnit_IsRefusedWithTheBinaryOneNamed(string text)
    {
        Assert.IsFalse(ByteSize.TryParse(text, out _, out var defect));
        Assert.Contains("binary unit", defect!, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ASizeTooLargeToRepresent_IsRefused()
    {
        Assert.IsFalse(ByteSize.TryParse("99999999999 TiB", out _, out var defect));
        Assert.Contains("too large", defect!, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AConfiguration_WrittenBeforeTheRoomWasASetting_LoadsAndKeepsTheFixedRoom()
    {
        File.WriteAllText(
            ConfigPath,
            """
            { "schema_version": 12, "background_cpu_limit": "25%", "destinations": [], "backup_sets": [] }
            """);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual(ClientConfiguration.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.IsNull(loaded.WriteBehindRoom);
        Assert.IsNull(loaded.EffectiveWriteBehindRoom, "absent is the fixed 1 GiB, which the service supplies");
        Assert.AreEqual("25%", loaded.BackgroundCpuLimit, "what a schema-12 file states is kept");
    }

    [TestMethod]
    public void AConfiguration_WithARoom_RoundTripsThroughSaveAndLoad()
    {
        new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            WriteBehindRoom = "256 MiB",
        }.Save(ConfigPath);

        var loaded = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual("256 MiB", loaded.WriteBehindRoom);
        Assert.AreEqual(256L << 20, loaded.EffectiveWriteBehindRoom!.Bytes);
        Assert.Contains("\"write_behind_room\"", File.ReadAllText(ConfigPath), StringComparison.Ordinal);
    }

    [TestMethod]
    public void AConfiguration_WithoutARoom_WritesNone()
    {
        ClientConfiguration.Default.Save(ConfigPath);

        Assert.DoesNotContain("write_behind_room", File.ReadAllText(ConfigPath), StringComparison.Ordinal);
    }

    [TestMethod]
    public void AConfiguration_WithARoomThisBuildCannotRead_IsRefusedByName()
    {
        File.WriteAllText(
            ConfigPath,
            $$"""
            { "schema_version": {{ClientConfiguration.CurrentSchemaVersion}}, "write_behind_room": "1 GB",
              "destinations": [], "backup_sets": [] }
            """);

        var refusal = Assert.ThrowsExactly<ClientStateException>(() => ClientConfiguration.Load(ConfigPath));
        Assert.Contains("write_behind_room", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("binary unit", refusal.Message, StringComparison.Ordinal, "the refusal carries the grammar's defect");
    }

    [TestMethod]
    public void AConfiguration_WithARoomThisBuildCannotRead_IsNotSaved()
    {
        var configuration = new ClientConfiguration
        {
            SchemaVersion = ClientConfiguration.CurrentSchemaVersion,
            WriteBehindRoom = "lots",
        };

        Assert.ThrowsExactly<ClientStateException>(() => configuration.Save(ConfigPath));
        Assert.IsFalse(File.Exists(ConfigPath), "a refused configuration must not reach the disk");
    }

    [TestMethod]
    public void TheSchemaRises_WithTheRoom()
    {
        // Unknown fields are refused, so a file carrying the room is a
        // compatibility event for any build that cannot read it, and the
        // version has to say so.
        Assert.IsGreaterThanOrEqualTo(13, ClientConfiguration.CurrentSchemaVersion);
    }

    private static ByteSize Parse(string text)
    {
        Assert.IsTrue(ByteSize.TryParse(text, out var size, out var defect), defect);
        return size!;
    }
}
