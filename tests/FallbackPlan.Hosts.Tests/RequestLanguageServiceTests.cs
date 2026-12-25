using System.Globalization;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The service answers a request in the language its caller reads (NFR-UX-002,
/// ADR-0238): a service started in English refuses a command in the
/// pseudo-localised culture to a caller who reads it, in English to one who
/// names none, and in the pseudo-localised culture again to the next caller
/// who reads it, all on one connection, while what it says for itself stays in
/// its own.
/// </summary>
[TestClass]
public sealed class RequestLanguageServiceTests : IDisposable
{
    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    [TestMethod]
    public async Task AServiceRunningInEnglish_RefusesInTheLanguageItsCallerReads()
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            await _harness.CreateRepositoryAsync();
            _harness.WriteConfiguration("every 1h");
            await _harness.SetupAsync();
            await using var runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions { ArchivesRoot = _harness.ArchivesRoot, StateDirectory = _harness.StateDirectory },
                _timeout.Token);
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);
            await using var client = await LocalServiceClient.ConnectAsync(_harness.StateDirectory, "test", _timeout.Token);

            Assert.AreEqual(
                "⟦Ñó ƀáçķúþ šéť ñáɱéď 'nowhere' íš çóñƒíĝúŕéď.⟧",
                await RefusalAsync(client, PseudoLocalisedReading.Culture));
            Assert.AreEqual("No backup set named 'nowhere' is configured.", await RefusalAsync(client, CultureInfo.InvariantCulture));
            Assert.AreEqual(
                "⟦Ñó ƀáçķúþ šéť ñáɱéď 'nowhere' íš çóñƒíĝúŕéď.⟧",
                await RefusalAsync(client, PseudoLocalisedReading.Culture));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    /// <summary>Why the service refuses to remove a set it does not have, asked by a caller reading <paramref name="culture"/>.</summary>
    private async Task<string> RefusalAsync(LocalServiceClient client, CultureInfo culture)
    {
        CultureInfo.CurrentUICulture = culture;
        Assert.IsInstanceOfType<ServiceError>(
            await client.ExecuteAsync(new DeleteBackupSetCommand("nowhere"), _timeout.Token), out var refused);
        return refused.Message;
    }
}
