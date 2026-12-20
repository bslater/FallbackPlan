using System.CommandLine;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The command line run against a running service in the pseudo-localised
/// culture (NFR-UX-002, ADR-0031 Amendment 102): what the service answers, and
/// what the command line says of it, read as the run in direct mode is.
/// </summary>
/// <remarks>
/// <para>
/// The service runs in this process, started inside the culture, so what it
/// says is said in the culture too: the culture flows with the execution
/// context into every task the service starts. The script is the verbs a
/// person runs against their own service: the status matrix, a backup of the
/// configured set, the snapshots and jobs it leaves, a verification, a check,
/// a sync, the changes since the backup, a retention pass asked, the
/// settings, the log and the receipts.
/// </para>
/// <para>
/// The words the code still writes are owed, each by the verb that says it.
/// The list is exact: a word added fails, and one put right leaves the list.
/// A destination's kind and failure domain, as the configuration spells
/// them, are not the code's words but the configuration's (ADR-0031
/// Amendment 103).
/// </para>
/// </remarks>
[TestClass]
public sealed class ServicePseudoLocalisedRunTests : IDisposable
{
    private static readonly string[] Owed =
    [
        "status: drill",
        "status: full",
        "status: never",
        "status: next",
        "status: sweep",
        "status: waiting",
        "status: walk",
    ];

    /// <summary>
    /// How the configuration spells a destination's kind and its failure
    /// domain, which the status matrix prints as written, so that a person
    /// reads back what they write.
    /// </summary>
    private static readonly string[] ConfigurationSpellings =
        [.. SpellingsOf<DestinationKind>(), .. SpellingsOf<FailureDomain>()];

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    [TestMethod]
    public async Task ThePseudoLocalisedRunThroughTheService_SaysOnlyItsMessages_AndCutsNoneShort()
    {
        var said = await RunAsync();
        Assert.IsGreaterThan(20, said.Count, "the run said too little to read");

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, "messages cut short: " + string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.GetDirectoryName(_harness.StateDirectory)!, ["notes.txt", "docs", "vault", .. ConfigurationSpellings]);
        CollectionAssert.AreEqual(
            Owed,
            english,
            "the words the code writes itself: " + string.Join(", ", english.Select(word => $"\"{word}\"")));
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    /// <summary>Every line the script's verbs write, each with its verb, in the pseudo-localised culture.</summary>
    private async Task<List<(string Verb, string Line)>> RunAsync()
    {
        var said = new List<(string Verb, string Line)>();
        void Heard(string verb, HostHarness.Invocation run) =>
            said.AddRange(run.All.Split('\n').Select(line => (verb, line.TrimEnd('\r'))).Where(entry => entry.Item2.Length > 0));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        try
        {
            await _harness.CreateRepositoryAsync();
            _harness.WriteSourceFile("notes.txt", "the words worth keeping");
            _harness.WriteConfiguration("every 1h");
            await _harness.SetupAsync();
            await using var runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions { ArchivesRoot = _harness.ArchivesRoot, StateDirectory = _harness.StateDirectory },
                _timeout.Token);
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var state = _harness.StateDirectory;
            Heard("status", await CliAsync("status", "--state", state));
            Heard("backup", await CliAsync("backup", "--set", "docs", "--state", state));

            // The backup's copy is proven at the destination before the
            // snapshots are listed, so the listing says the same each run.
            var setId = runtime.Configuration.BackupSets.Single().Id;
            while (runtime.DestinationSync.Find(setId, "vault")?.VerifiedAt is null)
            {
                await Task.Delay(50, _timeout.Token);
            }

            Heard("snapshots", await CliAsync("snapshots", "--state", state));
            Heard("jobs", await CliAsync("jobs", "--state", state));
            Heard("verify", await CliAsync("verify", "--state", state));
            Heard("check", await CliAsync("check", "--state", state));
            Heard("sync", await CliAsync("sync", "--state", state));
            Heard("changes", await CliAsync("changes", "--set", "docs", "--state", state));
            Heard("retention", await CliAsync("retention", "--state", state));
            Heard("settings", await CliAsync("settings", "--state", state));
            Heard("logs", await CliAsync("logs", "--state", state));
            Heard("receipts", await CliAsync("receipts", "--state", state));
            Heard("status", await CliAsync("status", "--state", state));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        return said;
    }

    private static IEnumerable<string> SpellingsOf<TEnum>()
        where TEnum : struct, Enum =>
        typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name);

    private static Task<HostHarness.Invocation> CliAsync(params string[] args) =>
        HostHarness.RunAsync(
            (a, o, e, c) => Cli.CliApplication.RunAsync(
                a, new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false }),
            args);
}
