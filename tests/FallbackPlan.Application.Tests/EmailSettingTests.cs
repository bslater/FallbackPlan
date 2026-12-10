using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// Where the service sends a warning by email (FR-DEST-023, ADR-0233 §4): an
/// installation's <c>email</c>, naming the SMTP server, how the connection
/// is secured, the sender, the recipients and the account. The password is
/// never in the file: <c>password_env</c> names the environment variable that
/// holds it. Mail is never sent in clear, so the only securities are STARTTLS
/// and TLS from the first byte; anything else is refused at load, by name.
/// Every file written before schema 15 sends no email by not mentioning it.
/// </summary>
[TestClass]
public sealed class EmailSettingTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize() => _directory = Directory.CreateTempSubdirectory("fbp-email-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    private static EmailConfiguration Valid => new()
    {
        Server = "smtp.example.org",
        From = "backups@example.org",
        To = ["owner@example.org"],
        User = "backups@example.org",
        PasswordEnv = "FALLBACKPLAN_SMTP_PASSWORD",
    };

    [TestMethod]
    public void AFileNamingNoEmail_SendsNone()
    {
        Save(email: null);

        Assert.IsNull(ClientConfiguration.Load(ConfigPath).Email);
    }

    [TestMethod]
    public void AnEmailBlock_IsReadAndKept_WithStartTlsOn587WhereItNamesNeither()
    {
        Save(Valid with { To = ["owner@example.org", "deputy@example.org"] });

        var email = ClientConfiguration.Load(ConfigPath).Email;

        Assert.IsNotNull(email);
        Assert.AreEqual("smtp.example.org", email.Server);
        Assert.AreEqual(EmailSecurity.StartTls, email.EffectiveSecurity);
        Assert.AreEqual(587, email.EffectivePort);
        Assert.AreEqual("backups@example.org", email.From);
        CollectionAssert.AreEqual(new[] { "owner@example.org", "deputy@example.org" }, email.To.ToArray());
        Assert.AreEqual("backups@example.org", email.User);
        Assert.AreEqual("FALLBACKPLAN_SMTP_PASSWORD", email.PasswordEnv);
    }

    [TestMethod]
    public void TlsFromTheFirstByte_IsOn465WhereItNamesNoPort()
    {
        Save(Valid with { Security = "tls" });

        var email = ClientConfiguration.Load(ConfigPath).Email!;

        Assert.AreEqual(EmailSecurity.Tls, email.EffectiveSecurity);
        Assert.AreEqual(465, email.EffectivePort);
    }

    [TestMethod]
    public void AStatedPort_IsTheOneUsed()
    {
        Save(Valid with { Port = 2525 });

        Assert.AreEqual(2525, ClientConfiguration.Load(ConfigPath).Email!.EffectivePort);
    }

    [TestMethod]
    public void AnAccountWithNoPasswordVariable_SendsWithoutSigningIn()
    {
        Save(Valid with { User = null, PasswordEnv = null });

        var email = ClientConfiguration.Load(ConfigPath).Email!;

        Assert.IsNull(email.User);
        Assert.IsNull(email.PasswordEnv);
    }

    [TestMethod]
    [DataRow("none", "security")]
    [DataRow("plain", "security")]
    [DataRow("ssl", "security")]
    public void ASecurityThatIsNotTls_IsRefusedByName(string security, string named)
    {
        AssertRefused(Valid with { Security = security }, named, security, "never sent in clear");
    }

    [TestMethod]
    public void NoServer_IsRefusedByName()
    {
        AssertRefused(Valid with { Server = " " }, "server");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(65_536)]
    public void APortOutsideTcp_IsRefusedByName(int port)
    {
        AssertRefused(Valid with { Port = port }, "port", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    [DataRow("backups")]
    [DataRow("@example.org")]
    [DataRow("backups@")]
    [DataRow("back ups@example.org")]
    public void ASenderThatIsNoAddress_IsRefusedByName(string from)
    {
        AssertRefused(Valid with { From = from }, "from", from);
    }

    [TestMethod]
    public void NoRecipient_IsRefusedByName()
    {
        AssertRefused(Valid with { To = [] }, "to");
    }

    [TestMethod]
    public void ARecipientThatIsNoAddress_IsRefusedByName()
    {
        AssertRefused(Valid with { To = ["owner@example.org", "deputy"] }, "to", "deputy");
    }

    [TestMethod]
    public void AnAccountWithNoPasswordVariable_IsRefused_SayingWhereThePasswordIsRead()
    {
        AssertRefused(Valid with { PasswordEnv = null }, "password_env", "environment variable");
    }

    [TestMethod]
    public void APasswordVariableWithNoAccount_IsRefusedByName()
    {
        AssertRefused(Valid with { User = null }, "user", "password_env");
    }

    [TestMethod]
    [DataRow("1PASSWORD")]
    [DataRow("SMTP PASSWORD")]
    [DataRow("smtp-password")]
    public void APasswordVariableThatIsNoVariableName_IsRefusedByName(string name)
    {
        AssertRefused(Valid with { PasswordEnv = name }, "password_env", name);
    }

    [TestMethod]
    public void AFileOfSchema14_LoadsSendingNoEmail()
    {
        File.WriteAllText(ConfigPath, """
            {
              "schema_version": 14,
              "destinations": [],
              "backup_sets": []
            }
            """);

        var configuration = ClientConfiguration.Load(ConfigPath);

        Assert.AreEqual(ClientConfiguration.CurrentSchemaVersion, configuration.SchemaVersion);
        Assert.IsNull(configuration.Email);
    }

    [TestMethod]
    public void TheSchemaRises_WithTheEmail()
    {
        Assert.IsGreaterThanOrEqualTo(15, ClientConfiguration.CurrentSchemaVersion);
    }

    private void Save(EmailConfiguration? email) =>
        new ClientConfiguration { SchemaVersion = ClientConfiguration.CurrentSchemaVersion, Email = email }.Save(ConfigPath);

    private void AssertRefused(EmailConfiguration email, params string[] named)
    {
        var refusal = Assert.ThrowsExactly<ClientStateException>(() => Save(email));
        foreach (var part in named)
        {
            Assert.Contains(part, refusal.Message, StringComparison.Ordinal);
        }

        Assert.IsFalse(File.Exists(ConfigPath), "a refused configuration is not written");
    }
}
