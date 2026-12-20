using System.CommandLine;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using FallbackPlan.Agent;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// The agent's own verbs, and a notice the service raises, run in the
/// pseudo-localised culture (NFR-UX-002, ADR-0031 Amendments 107 and 109):
/// what the agent says, read as the command line's runs are.
/// </summary>
/// <remarks>
/// <para>
/// The service runs in this process, started inside the culture. Its set ships
/// straight to its destination while a staging archive remains, so when the
/// service first opens the set it raises a notice that it will retire that
/// archive: a notice every run raises. The script is what a person reads of
/// the agent: the status matrix, which opens the set and shows the notice;
/// the notices; an upgrade of the set's format, which the service refuses
/// because the set already writes the newest; the notices again; the notice
/// acknowledged, and the notices once more; then the pairings, two pinned
/// before the service starts, and the receipts.
/// </para>
/// <para>
/// A pairing's role is listed as the verbs spell it, what a person types to
/// make another like it, so the run hands the reading those spellings with the
/// names it gave its files, its set and its pairings.
/// </para>
/// <para>
/// The words the code still writes are owed, each by the verb that says it.
/// The list is exact: a word added fails, and one put right leaves the list.
/// </para>
/// </remarks>
[TestClass]
public sealed class AgentPseudoLocalisedRunTests : IDisposable
{
    private static readonly string[] Owed = [];

    private static readonly (string Label, PeerRole Role)[] Pinned =
        [("garage", PeerRole.StoresHere), ("office", PeerRole.StoresForUs)];

    private static readonly string[] ConfigurationSpellings =
        [.. SpellingsOf<DestinationKind>(), .. SpellingsOf<FailureDomain>(), "stores-here", "stores-for-us"];

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(2));

    [TestMethod]
    public async Task ThePseudoLocalisedRunOfTheAgent_SaysOnlyItsMessages_AndCutsNoneShort()
    {
        var said = await RunAsync();
        Assert.IsGreaterThan(5, said.Count, "the run said too little to read");
        Assert.HasCount(
            2,
            said.Where(entry => entry.Verb == "notices" && entry.Line.StartsWith('[')),
            "the premise: each listing of the notices before the acknowledgement lists the set's notice");
        Assert.HasCount(
            Pinned.Length,
            said.Where(entry => entry.Verb == "pairings"),
            "the premise: the pairings list each pairing pinned");

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, "messages cut short: " + string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.GetDirectoryName(_harness.StateDirectory)!, ["notes.txt", "docs", "vault", .. Pinned.Select(pin => pin.Label), .. ConfigurationSpellings]);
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
        void Heard(string verb, string text) =>
            said.AddRange(text.Split('\n').Select(line => (verb, line.TrimEnd('\r'))).Where(entry => entry.Item2.Length > 0));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = PseudoLocalisedReading.Culture;
        try
        {
            await _harness.CreateRepositoryAsync();
            _harness.WriteSourceFile("notes.txt", "the words worth keeping");
            _harness.WriteConfiguration("every 1h");
            await _harness.SetupAsync();
            var grants = PeerGrantStore.Open(_harness.StateDirectory);
            foreach (var (label, role) in Pinned)
            {
                using var peer = PeerKeypair.Generate();
                grants.Pin(new PeerGrant(peer.Identity, label, role, PeerTerms.None, 1_722_600_000_000));
            }

            await using var runtime = await ServiceRuntime.StartAsync(
                new ServiceOptions { ArchivesRoot = _harness.ArchivesRoot, StateDirectory = _harness.StateDirectory },
                _timeout.Token);
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            await using var listener = LocalServiceListener.Start(handler, _harness.StateDirectory);

            var state = _harness.StateDirectory;
            Heard("status", (await CliAsync("status", "--state", state)).All);
            Heard("notices", await AgentAsync("notices", "--state", state));
            Heard("upgrade-format", await AgentAsync("upgrade-format", "--set", "docs", "--state", state));
            Heard("notices", await AgentAsync("notices", "--state", state));
            Heard("notices --ack", await AgentAsync("notices", "--ack", runtime.Notices.Unacknowledged[0].Id, "--state", state));
            Heard("notices", await AgentAsync("notices", "--state", state));
            Heard("pairings", await AgentAsync("pairings", "--state", state));
            Heard("receipts", await AgentAsync("receipts", "--state", state));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        return said;
    }

    private async Task<string> AgentAsync(params string[] args)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);
        await AgentHost.RunAsync(args, output, error, _timeout.Token);
        return output.ToString() + error.ToString();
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
