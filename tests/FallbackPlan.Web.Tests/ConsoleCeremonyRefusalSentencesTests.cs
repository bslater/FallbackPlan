using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// What the console's host answers a ceremony it will not carry out, each
/// case read whole as the page receives it (FR-WOR-007, ADR-0042 §11, ADR-0044;
/// NFR-UX-002, ADR-0031 Amendment 70): a loss acknowledgement not given, a
/// service that does not describe itself, list its sets or publish a key to
/// seal to, a set or an archive it does not have, two passphrases that differ
/// or one too weak, and an answer of a kind the console does not expect.
/// </summary>
[TestClass]
public sealed class ConsoleCeremonyRefusalSentencesTests
{
    private const string Strong = "Correct Horse 42 Battery!";

    private static ServiceDescriptionResult Described(string? recipientHex = null) =>
        new("1.56", "test", "vm", "/state", false, 0, RestoreGrantRecipient: recipientHex);

    private static string RecipientHex() =>
        Convert.ToHexStringLower(ContentSealing.PublicKeyOf(RandomNumberGenerator.GetBytes(32)));

    private static async Task<(string Outcome, string? Detail)> PostAsync(ConsoleHarness harness, string path, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", harness.Auth.Token);
        using var response = await harness.Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var detail = body.RootElement.TryGetProperty("detail", out var said) && said.ValueKind == JsonValueKind.String
            ? said.GetString()
            : null;
        return (body.RootElement.GetProperty("outcome").GetString()!, detail);
    }

    [TestMethod]
    public async Task TheGate_WithNothingFromTheService_SaysItHadNothingToCheckAgainst()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        var (outcome, detail) = await PostAsync(harness, "/api/restore-gate", """{"passphrase":"anything at all"}""");

        Assert.AreEqual("unavailable", outcome);
        Assert.AreEqual("The service did not say what to check the passphrase against.", detail);
    }

    [TestMethod]
    public async Task Adoption_WithoutTheAcknowledgement_OrAKey_OrTheArchive_IsRefusedWhole()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Request = """{"destinationName":"vault","repositoryId":"abc","passphrase":"p","acknowledged":ACK}""";

        Assert.AreEqual(
            ("refused", "Adoption needs the loss acknowledgement: the passphrase can never change, and if it is lost the backup is unrecoverable."),
            await PostAsync(harness, "/api/adopt-archive", Request.Replace("ACK", "false", StringComparison.Ordinal)));

        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described() : new AcknowledgedResult();
        Assert.AreEqual(
            ("unavailable", "The service does not publish a grant-recipient key."),
            await PostAsync(harness, "/api/adopt-archive", Request.Replace("ACK", "true", StringComparison.Ordinal)));

        var recipient = RecipientHex();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Described(recipient),
            DiscoverArchivesCommand => new ArchivesDiscoveredResult("vault", [], []),
            _ => new AcknowledgedResult(),
        };
        Assert.AreEqual(
            ("unavailable", "Destination 'vault' does not list an archive 'abc' — discover again and pick one it shows."),
            await PostAsync(harness, "/api/adopt-archive", Request.Replace("ACK", "true", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Provisioning_WithoutTheAcknowledgement_OrAKey_OrTheSet_IsRefusedWhole()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Request = """{"setName":"docs","passphrase":"p","acknowledged":ACK}""";

        Assert.AreEqual(
            ("refused", "Provisioning needs the loss acknowledgement: the passphrase can never change, and if it is lost the backup is unrecoverable."),
            await PostAsync(harness, "/api/provision-write-only", Request.Replace("ACK", "false", StringComparison.Ordinal)));

        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described() : new AcknowledgedResult();
        Assert.AreEqual(
            ("unavailable", "The service does not publish a grant-recipient key."),
            await PostAsync(harness, "/api/provision-write-only", Request.Replace("ACK", "true", StringComparison.Ordinal)));

        var recipient = RecipientHex();
        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Described(recipient),
            ListBackupSetsCommand => new BackupSetsResult([]),
            _ => new AcknowledgedResult(),
        };
        Assert.AreEqual(
            ("unavailable", "No backup set named 'docs' is configured."),
            await PostAsync(harness, "/api/provision-write-only", Request.Replace("ACK", "true", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task RetentionAndDeletion_WithAServiceThatDoesNotDescribeOrList_SayWhichItDidNot()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Retention = """{"passphrase":"p"}""";
        const string Deletion = """{"setId":"x","snapshotIds":["s1"],"passphrase":"p"}""";

        Assert.AreEqual(("unavailable", "The service did not describe itself."), await PostAsync(harness, "/api/retention-apply", Retention));
        Assert.AreEqual(("unavailable", "The service did not describe itself."), await PostAsync(harness, "/api/delete-snapshots", Deletion));

        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described() : new AcknowledgedResult();
        Assert.AreEqual(("unavailable", "The service did not list its backup sets."), await PostAsync(harness, "/api/retention-apply", Retention));
        Assert.AreEqual(("unavailable", "The service did not list its backup sets."), await PostAsync(harness, "/api/delete-snapshots", Deletion));

        harness.Clients.Client.Respond = command => command switch
        {
            DescribeServiceCommand => Described(),
            ListBackupSetsCommand => new BackupSetsResult([]),
            _ => new AcknowledgedResult(),
        };
        Assert.AreEqual(("unavailable", "No backup set 'x' is configured."), await PostAsync(harness, "/api/delete-snapshots", Deletion));
    }

    [TestMethod]
    public async Task ACredential_WithNoKeyToSealTo_OrAnUnexpectedAnswer_IsSaidWhole()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Request = """{"destinationName":"vault","credentialKind":"sas","secret":"a signature"}""";

        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described() : new AcknowledgedResult();
        Assert.AreEqual(
            ("unavailable", "The service does not publish a recipient key to seal to."),
            await PostAsync(harness, "/api/destination-credentials", Request));

        var recipient = RecipientHex();
        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described(recipient) : new AcknowledgedResult();
        Assert.AreEqual(
            ("refused", "Unexpected result 'AcknowledgedResult'."),
            await PostAsync(harness, "/api/destination-credentials", Request));
    }

    [TestMethod]
    public async Task Setup_WithoutTheAcknowledgement_OrMatchingStrongPassphrases_OrAKey_IsRefusedWhole()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        Assert.AreEqual(
            ("refused", "Setup needs the acknowledgement: this passphrase is the master key for the installation, it can never be changed, and if it is lost every backup is permanently unrecoverable."),
            await PostAsync(harness, "/api/setup", $$"""{"passphrase":"{{Strong}}","confirmation":"{{Strong}}","acknowledged":false}"""));
        Assert.AreEqual(
            ("refused", "The two passphrases do not match."),
            await PostAsync(harness, "/api/setup", $$"""{"passphrase":"{{Strong}}","confirmation":"{{Strong}}.","acknowledged":true}"""));
        Assert.AreEqual(
            ("weak", "This passphrase is too weak to be an installation's master key (it needs at least 16 characters including an uppercase letter, two digits and a special character, and more than one repeated unit)."),
            await PostAsync(harness, "/api/setup", """{"passphrase":"weak","confirmation":"weak","acknowledged":true}"""));

        harness.Clients.Client.Respond = command => command is DescribeServiceCommand ? Described() : new AcknowledgedResult();
        Assert.AreEqual(
            ("unavailable", "The service does not publish a grant-recipient key."),
            await PostAsync(harness, "/api/setup", $$"""{"passphrase":"{{Strong}}","confirmation":"{{Strong}}","acknowledged":true}"""));
    }
}
