using System.Net;
using System.Text.Json;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// What the console's host says of what a person typed, each case read
/// whole as the page receives it (ADR-0044 §6, FR-USR-001; NFR-UX-002,
/// ADR-0031 Amendment 71): a credential request missing a part or holding one
/// that does not belong, the setup meter's advice on a passphrase, and the
/// account form's checklist for a password.
/// </summary>
[TestClass]
public sealed class ConsoleAdviceSentencesTests
{
    private static HttpRequestMessage Post(ConsoleHarness harness, string path, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", harness.Auth.Token);
        return request;
    }

    private static async Task<string> RefusalAsync(ConsoleHarness harness, string json)
    {
        using var request = Post(harness, "/api/destination-credentials", json);
        using var response = await harness.Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("message").GetString()!;
    }

    private static async Task<string[]> FindingsAsync(ConsoleHarness harness, string path, string candidate)
    {
        using var request = Post(harness, path, JsonSerializer.Serialize(new { candidate }));
        using var response = await harness.Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. body.RootElement.GetProperty("findings").EnumerateArray().Select(finding => finding.GetString()!)];
    }

    [TestMethod]
    public async Task ACredentialRequest_MissingAPartOrHoldingOneThatDoesNotBelong_IsRefusedWhole()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Opening = "The request body was not a command this contract knows: ";

        Assert.AreEqual(Opening + "a destination and a credential are required", await RefusalAsync(harness, "null"));
        Assert.AreEqual(
            Opening + "'bearer' is not a credential kind (access-key, shared-key, sas)",
            await RefusalAsync(harness, """{"destinationName":"vault","credentialKind":"bearer","secret":"s"}"""));
        Assert.AreEqual(
            Opening + "a destination is required",
            await RefusalAsync(harness, """{"credentialKind":"sas","secret":"s"}"""));
        Assert.AreEqual(
            Opening + "an access key needs its access key id",
            await RefusalAsync(harness, """{"destinationName":"vault","secretAccessKey":"s"}"""));
        Assert.AreEqual(
            Opening + "an access key id goes with an access key only",
            await RefusalAsync(harness, """{"destinationName":"vault","credentialKind":"sas","accessKeyId":"AK","secret":"s"}"""));
        Assert.AreEqual(
            Opening + "the secret to store is required",
            await RefusalAsync(harness, """{"destinationName":"vault","credentialKind":"sas"}"""));
    }

    [TestMethod]
    public async Task TheSetupMeter_SaysEachFindingAsAWholeSentence()
    {
        await using var harness = await ConsoleHarness.StartAsync();
        const string Path = "/api/passphrase-strength";

        CollectionAssert.AreEqual(
            new[] { "Too short — use at least 16 characters." },
            await FindingsAsync(harness, Path, "short"));
        CollectionAssert.AreEqual(
            new[] { "This is one character repeated, which is one character's worth of secret however long it is. Use several different words instead." },
            await FindingsAsync(harness, Path, new string('a', 20)));
        CollectionAssert.AreEquivalent(
            new[]
            {
                "Good length — ordinary words carry it, once the required characters are in.",
                "Long, but built from very few different characters. Use more different letters, digits or punctuation.",
                "This repeats a short run over and over, so its length is not doing the work it looks like it is. Use words that do not repeat.",
                "Add at least one uppercase letter.",
                "Add at least two digits.",
                "Add at least one special character — anything that is not a letter or digit.",
            },
            await FindingsAsync(harness, Path, "abababababababababab"));
        CollectionAssert.Contains(
            await FindingsAsync(harness, Path, "abcdefghijklmnopq"),
            "Only one kind of character. Either make it longer, or mix in capitals, digits or punctuation.");
        CollectionAssert.AreEqual(
            new[] { "Several kinds of character, which is what you want." },
            await FindingsAsync(harness, Path, "Correct Horse 42 Battery!"));
    }

    [TestMethod]
    public async Task TheAccountChecklist_SaysEachUnmetRuleAsAWholeSentence()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        CollectionAssert.AreEquivalent(
            new[]
            {
                "At least 10 characters.",
                "At least one uppercase letter.",
                "At least two digits.",
                "At least one special character — anything that is not a letter or digit.",
            },
            await FindingsAsync(harness, "/api/password-check", "abc"));
    }
}
