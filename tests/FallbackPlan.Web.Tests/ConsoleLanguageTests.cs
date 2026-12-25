using System.Globalization;
using System.Net;
using System.Text.Json;
using FallbackPlan.Api;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// The console's host answers a browser in the language it gives the page
/// (NFR-UX-002, ADR-0238 §3): a command the browser posts is asked of the
/// service under the culture <c>/words.js</c> chooses from the same
/// <c>Accept-Language</c>, the first named that has words and English
/// otherwise, and the host's own words are said in it too.
/// </summary>
[TestClass]
public sealed class ConsoleLanguageTests
{
    [TestMethod]
    [DataRow("qps-ploc", "qps-ploc", DisplayName = "the pseudo culture")]
    [DataRow("fr-CA, qps-ploc;q=0.5", "qps-ploc", DisplayName = "a language without words passed over")]
    [DataRow("fr-CA", "en", DisplayName = "English where nothing named has words")]
    [DataRow(null, "en", DisplayName = "English for a browser naming none")]
    public async Task ACommandTheBrowserPosts_IsAskedInTheLanguageThePageIsGiven(string? acceptLanguage, string asked)
    {
        await using var harness = await ConsoleHarness.StartAsync();
        string? heard = null;
        harness.Clients.Client.Respond = _ =>
        {
            heard = CultureInfo.CurrentUICulture.Name;
            return new AcknowledgedResult();
        };

        using var request = harness.Command("""{"command":"list_snapshots"}""");
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        using var response = await harness.Http.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(asked, heard, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task TheHostsOwnWords_AreSaidInTheLanguageThePageIsGiven()
    {
        await using var harness = await ConsoleHarness.StartAsync();

        Assert.StartsWith("⟦Ťĥé ŕéǫúéšť ƀóďý ŵáš ñóť á çóɱɱáñď", await MalformedAsync(harness, "qps-ploc"), StringComparison.Ordinal);
        Assert.StartsWith("The request body was not a command this contract knows:", await MalformedAsync(harness, null), StringComparison.Ordinal);
    }

    /// <summary>What the host says of a body that is no command, to a browser naming <paramref name="acceptLanguage"/>.</summary>
    private static async Task<string> MalformedAsync(ConsoleHarness harness, string? acceptLanguage)
    {
        using var request = harness.Command("{not json");
        if (acceptLanguage is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        }

        using var response = await harness.Http.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("message").GetString() ?? "";
    }
}
