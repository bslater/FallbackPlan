using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FallbackPlan.Api.Transport;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// A request names the language of the one who asked, and the service answers
/// it in that language (NFR-UX-002, ADR-0238): a client sends its caller's UI
/// culture with each request, and none for the invariant culture; the service
/// says its answer under the culture named where the machine knows it, or it
/// is the pseudo culture the build carries, and under its own where the
/// request names none or one it does not take; the culture holds for that
/// answer alone; and a frame from a client before contract 1.117 names none.
/// </summary>
[TestClass]
public sealed class RequestLanguageTests : IDisposable
{
    private readonly string _state = Path.Combine(
        Path.GetTempPath(), "fbp-api", Guid.NewGuid().ToString("n")[..12]);

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

    public RequestLanguageTests() => Directory.CreateDirectory(_state);

    [TestMethod]
    public void ACaller_NamesItsCulture_AndTheInvariantCultureNamesNone()
    {
        Assert.AreEqual("fr-CA", RequestLanguage.Of(CultureInfo.GetCultureInfo("fr-CA")));
        Assert.IsNull(RequestLanguage.Of(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void AServiceTakes_ALanguageTheMachineKnows_OrThePseudoCulture_AndNoOther()
    {
        Assert.AreEqual("fr-CA", RequestLanguage.Accept("fr-CA")?.Name);
        Assert.AreEqual("fr-CA", RequestLanguage.Accept("FR-ca")?.Name);
        Assert.AreEqual("qps-ploc", RequestLanguage.Accept("qps-ploc")?.Name, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", RequestLanguage.Accept("QPS-PLOC")?.Name, ignoreCase: true, CultureInfo.InvariantCulture);

        // A tag the machine would make a culture up for is not one it knows,
        // nor is a private use of one it does.
        foreach (var named in new[] { null, "", "zz-ZZ", "xx", "en-x-abc123", "not a tag", new string('a', 200) })
        {
            Assert.IsNull(RequestLanguage.Accept(named), named ?? "(none)");
        }
    }

    [TestMethod]
    public void ARequestFrame_CarriesItsLanguage_AndOneFromAnOlderClientCarriesNone()
    {
        var json = JsonSerializer.Serialize<WireFrame>(
            new RequestFrame(7, new ListSnapshotsCommand(), "fr-CA"), FrameCodec.SerializerOptions);
        Assert.Contains("\"language\":\"fr-CA\"", json, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RequestFrame>(JsonSerializer.Deserialize<WireFrame>(json, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("fr-CA", read.Language);

        var older = JsonNode.Parse(json)!.AsObject();
        Assert.IsTrue(older.Remove("language"), "the premise: the frame names its language");
        Assert.IsInstanceOfType<RequestFrame>(
            JsonSerializer.Deserialize<WireFrame>(older.ToJsonString(), FrameCodec.SerializerOptions), out var fromOlder);
        Assert.IsNull(fromOlder.Language);
    }

    [TestMethod]
    public async Task ACommand_IsAnsweredInTheLanguageItsCallerReads_AndOneNamingNoneInTheServicesOwn()
    {
        var heard = new List<string>();
        var service = new FakeService
        {
            Respond = _ =>
            {
                lock (heard)
                {
                    heard.Add(CultureInfo.CurrentUICulture.Name);
                }

                return new AcknowledgedResult();
            },
        };

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            // Started in German, the service's own culture is German.
            await using var listener = LocalServiceListener.Start(service, _state);
            await using var client = await LocalServiceClient.ConnectAsync(_state, "test", _timeout.Token);
            await AskAsync(client, CultureInfo.GetCultureInfo("fr-CA"));
            await AskAsync(client, CultureInfo.GetCultureInfo("qps-ploc"));
            await AskAsync(client, CultureInfo.InvariantCulture);
            await AskAsync(client, CultureInfo.GetCultureInfo("fr-CA"));
            await AskAsync(client, CultureInfo.InvariantCulture);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        CollectionAssert.AreEqual(
            new[] { "fr-CA", "qps-ploc", "de-DE", "fr-CA", "de-DE" },
            heard,
            StringComparer.OrdinalIgnoreCase,
            string.Join(", ", heard));
    }

    public void Dispose()
    {
        _timeout.Dispose();
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Asks the service something as a caller reading <paramref name="culture"/>; the culture is this call's alone.</summary>
    private async Task AskAsync(LocalServiceClient client, CultureInfo culture)
    {
        CultureInfo.CurrentUICulture = culture;
        Assert.IsInstanceOfType<AcknowledgedResult>(await client.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token));
    }
}
