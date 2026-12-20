using System.Globalization;
using System.Text.RegularExpressions;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The command line run in the pseudo-localised culture (NFR-UX-002, ADR-0031
/// Amendment 98): every message is accented and bracketed there, its holes
/// kept, so a word the code wrote itself shows as plain English, inside a
/// bracket where it filled a hole or outside one where it was joined on, and a
/// message cut short shows as a bracket left open.
/// </summary>
/// <remarks>
/// <para>
/// The run is a fixed script of verbs in direct mode: a backup, its listings,
/// a restore planned and run, refusals, a verification and a check, the
/// receipts and parts kept, the status matrix, and a catalogue rebuilt, then
/// rebuilt forensically once the backup's data is gone. What the run supplied is
/// not English the code wrote: the scratch paths, the repository's, the
/// snapshot's and the receipts' identities, the numbers and the files backed
/// up. Nor is a piece of metadata named in the receipt's vocabulary, as a
/// restore receipt's JSON names it for a script to read; which pieces a
/// restore could not apply is the platform's to say. Nor is a verb's name
/// where a line quotes it: it is the command line's grammar, what a person
/// types, as a flag's name is. A log line is the log's,
/// and the parser's own help and refusals are its library's, as ADR-0031
/// Amendment 73 set the help aside.
/// </para>
/// <para>
/// A word the code writes would be owed, by the verb that says it, and the
/// list is exact: it owes none, so a word added fails.
/// </para>
/// </remarks>
[TestClass]
public sealed partial class PseudoLocalisedRunTests : IDisposable
{
    private static readonly string[] Owed = [];

    private readonly CliHarness _cli = new();

    [TestMethod]
    public async Task ThePseudoLocalisedRun_SaysOnlyItsMessages_AndCutsNoneShort()
    {
        var said = await RunAsync();
        Assert.IsGreaterThan(40, said.Count, "the run said too little to read");

        var cut = PseudoLocalisedReading.CutShort(said);
        Assert.IsEmpty(cut, "messages cut short: " + string.Join(" | ", cut));
        var english = PseudoLocalisedReading.EnglishWords(
            said, Path.GetDirectoryName(_cli.WorkPath)!, ["one.txt", "two.txt", "nested"]);
        CollectionAssert.AreEqual(
            Owed,
            english,
            "the words the code writes itself: " + string.Join(", ", english.Select(word => $"\"{word}\"")));
    }

    public void Dispose() => _cli.Dispose();

    /// <summary>Every line the script's verbs write, each with its verb, in the pseudo-localised culture.</summary>
    private async Task<List<(string Verb, string Line)>> RunAsync()
    {
        var said = new List<(string Verb, string Line)>();
        void Heard(string verb, CliHarness.Invocation run) =>
            said.AddRange(run.All.Split('\n').Select(line => (verb, line.TrimEnd('\r'))).Where(entry => entry.Item2.Length > 0));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("qps-ploc");
        try
        {
            Heard("init", await _cli.InitAsync());
            _cli.WriteFile("tree/one.txt", "first");
            _cli.WriteFile("tree/nested/two.txt", "second");
            Heard("backup", await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree")));
            var snapshots = await _cli.RunAsync("snapshots");
            Heard("snapshots", snapshots);
            var snapshot = SnapshotId().Match(snapshots.Output).Value;
            Assert.IsNotEmpty(snapshot, snapshots.All);

            Heard("ls", await _cli.RunAsync("ls", snapshot));
            Heard("restore --plan", await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "planned"), "--plan"));
            Heard("restore", await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "restored")));
            Heard("restore", await _cli.RunAsync("restore", snapshot, "absent.txt", "--output", Path.Combine(_cli.WorkPath, "absent")));
            Heard("restore", await _cli.RunAsync("restore", new string('f', 32), "--output", Path.Combine(_cli.WorkPath, "nowhere")));
            Heard("verify", await _cli.RunAsync("verify"));
            Heard("check", await _cli.RunAsync("check"));
            Heard("restore-receipts", await CliHarness.RunRawAsync("restore-receipts", "--state", _cli.StatePath));
            Heard("restore-parts", await CliHarness.RunRawAsync("restore-parts", "--state", _cli.StatePath));
            Heard("status", await _cli.RunAsync("status"));
            Heard("rebuild-index", await _cli.RunAsync("rebuild-index"));
            Directory.Delete(Path.Combine(_cli.RepositoryPath, "blobs", "data"), recursive: true);
            Heard("rebuild-index", await _cli.RunAsync("rebuild-index", "--forensic"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        return said;
    }

    [GeneratedRegex(@"\b[0-9a-f]{32}\b")]
    private static partial Regex SnapshotId();
}
