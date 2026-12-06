using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FallbackPlan.Cli;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// In direct mode a restore keeps its receipt (FR-RST-004, ADR-0122), where
/// the service keeps one: the run's own file under the state directory's
/// receipts, named by the run. The report says where. A run that writes
/// nothing, refused before it begins, keeps none, and a plan keeps none.
/// A run says how many files it restored as a version backed up before,
/// standing in for one its backup could not fetch, and its receipt names
/// each with what the backup said of it (ADR-0194 Amendment 1).
/// A run says every byte its store gave it, within a hundredth of what its
/// plan said it would read, and its receipt keeps the figure and names no
/// other copy, so the listing says it too (ADR-0075 Amendment 8).
/// </summary>
[TestClass]
public sealed class RestoreReceiptDirectTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    private string Receipts => Path.Combine(_cli.StatePath, "receipts");

    [TestMethod]
    public async Task ARestore_KeepsItsReceipt_AndSaysWhere()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var run = await _cli.RunAsync("restore", snapshot, "--output", destination);

        Assert.AreEqual(0, run.ExitCode, run.All);
        var kept = Assert.ContainsSingle(Directory.GetFiles(Receipts, "*.json"));
        Assert.MatchesRegex(@"^[0-9a-f]{16}\.json$", Path.GetFileName(kept), "named by its run");
        Assert.Contains($"receipt: {kept}", run.Output, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(kept));
        var root = document.RootElement;
        Assert.AreEqual(snapshot, root.GetProperty("snapshot_id").GetString());
        Assert.AreEqual(destination, root.GetProperty("written_to").GetString());
        Assert.AreEqual("Complete", root.GetProperty("outcome").GetString());
        Assert.IsFalse(root.TryGetProperty("set", out _), "a snapshot of no set configured here names none");
        var paths = root.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("path").GetString()).ToList();
        CollectionAssert.Contains(paths, "one.txt");
        CollectionAssert.Contains(paths, "nested/two.txt");
    }

    [TestMethod]
    public async Task AConfigurationThatDoesNotRead_StopsNoRestore_AndItsReceiptNamesNoSet()
    {
        var snapshot = await BackUpAsync();
        await File.WriteAllTextAsync(Path.Combine(_cli.StatePath, "config.json"), "{ not a configuration");

        var run = await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "restored"));

        Assert.AreEqual(0, run.ExitCode, run.All);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Assert.ContainsSingle(Directory.GetFiles(Receipts, "*.json"))));
        Assert.IsFalse(document.RootElement.TryGetProperty("set", out _), "naming a set never stops a restore");
    }

    [TestMethod]
    public async Task TwoRestores_KeepTwoReceipts()
    {
        var snapshot = await BackUpAsync();

        var first = await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "a"));
        var second = await _cli.RunAsync("restore", snapshot, "--output", Path.Combine(_cli.WorkPath, "b"));

        Assert.AreEqual(0, first.ExitCode, first.All);
        Assert.AreEqual(0, second.ExitCode, second.All);
        Assert.HasCount(2, Directory.GetFiles(Receipts, "*.json"));
    }

    [TestMethod]
    public async Task ARestoreRefusedBeforeItBegins_AndAPlan_KeepNoReceipt()
    {
        var snapshot = await BackUpAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");
        DirectGateway.AvailableBytesInFlow = _ => 1;

        var refused = await _cli.RunAsync("restore", snapshot, "--output", destination);
        var plan = await _cli.RunAsync("restore", snapshot, "--output", destination, "--plan");

        Assert.AreNotEqual(0, refused.ExitCode, refused.All);
        Assert.AreNotEqual(0, plan.ExitCode, plan.All);
        Assert.IsFalse(Directory.Exists(Receipts) && Directory.GetFiles(Receipts, "*.json").Length > 0, "nothing ran, so nothing is receipted");
    }

    [TestMethod]
    public async Task ARestore_OfAFileAnEarlierVersionStandsIn_SaysSo_AndItsReceiptNamesItAndWhy()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/a.cloud", "alpha");
        _cli.WriteFile("tree/b.txt", "bravo");
        var delivers = true;
        DirectGateway.SourceInFlow = source => new CloudStandIn(source, () => delivers);
        var first = await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Assert.AreEqual(0, first.ExitCode, first.All);
        _cli.WriteFile("tree/a.cloud", "alpha, changed");
        delivers = false;
        await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var run = await _cli.RunAsync("restore", await NewestSnapshotAsync(), "--output", destination);

        Assert.AreEqual(0, run.ExitCode, run.All);
        Assert.Contains("1 file(s) were restored as the version backed up before", run.Output, StringComparison.Ordinal);
        Assert.Contains("  a.cloud — ", run.Output, StringComparison.Ordinal);
        Assert.AreEqual("alpha", await File.ReadAllTextAsync(Path.Combine(destination, "a.cloud")), "the version backed up before");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Assert.ContainsSingle(Directory.GetFiles(Receipts, "*.json"))));
        var items = document.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("path").GetString()!, StringComparer.Ordinal);
        Assert.Contains("stands in its place", items["a.cloud"].GetProperty("earlier_version").GetString()!, StringComparison.Ordinal);
        Assert.IsFalse(items["b.txt"].TryGetProperty("earlier_version", out _), "its own version");
    }

    [TestMethod]
    public async Task ARestore_SaysWhatItRead_WithinAHundredthOfItsPlan_AndItsReceiptAndTheListingKeepIt()
    {
        // ADR-0075 Amendment 8: direct mode meters its store as the service
        // meters its own. The files are large beside the manifests a run reads
        // and its plan does not count, so the hundredth holds the run to its
        // plan and not merely to more than nothing.
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", Noise(1, 160 * 1024));
        _cli.WriteFile("tree/nested/two.txt", Noise(2, 96 * 1024));
        var backup = await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Assert.AreEqual(0, backup.ExitCode, backup.All);
        var snapshot = await NewestSnapshotAsync();
        var destination = Path.Combine(_cli.WorkPath, "restored");

        var plan = await _cli.RunAsync("restore", snapshot, "--output", destination, "--plan");
        var run = await _cli.RunAsync("restore", snapshot, "--output", destination);
        var listed = await CliHarness.RunRawAsync("restore-receipts", "--state", _cli.StatePath);

        Assert.AreEqual(0, plan.ExitCode, plan.All);
        Assert.AreEqual(0, run.ExitCode, run.All);
        Assert.AreEqual(0, listed.ExitCode, listed.All);
        var planned = long.Parse(
            Regex.Match(plan.Output, @", (\d+) byte\(s\) read").Groups[1].Value,
            CultureInfo.InvariantCulture);
        var said = Regex.Match(run.Output, @"^read: (\d+) byte\(s\)\s*$", RegexOptions.Multiline);
        Assert.IsTrue(said.Success, run.Output);
        var read = long.Parse(said.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.IsLessThan(planned / 100, Math.Abs(read - planned), $"the run read {read} byte(s), its plan said {planned}");
        Assert.DoesNotContain("read from:", run.Output, StringComparison.Ordinal, "direct mode reads from no other copy");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Assert.ContainsSingle(Directory.GetFiles(Receipts, "*.json"))));
        Assert.AreEqual(read, document.RootElement.GetProperty("read_bytes").GetInt64(), "the receipt keeps what the run said");
        Assert.IsFalse(document.RootElement.TryGetProperty("copies_read", out _), "it read from no other copy");
        Assert.Contains($"; read {read} byte(s)", listed.Output, StringComparison.Ordinal);
    }

    /// <summary>Text that compresses little, so what is stored is about what was written.</summary>
    private static string Noise(int seed, int length)
    {
        var random = new Random(seed);
        var bytes = new byte[length * 3 / 4];
        random.NextBytes(bytes);
        return Convert.ToBase64String(bytes);
    }

    private async Task<string> BackUpAsync()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");

        var backup = await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"));
        Assert.IsTrue(backup.ExitCode == 0, backup.All);
        return await NewestSnapshotAsync();
    }

    private async Task<string> NewestSnapshotAsync()
    {
        var snapshots = await _cli.RunAsync("snapshots");
        Assert.IsTrue(snapshots.ExitCode == 0, snapshots.All);

        // The identifier is the leading hex token of the listing line.
        var first = snapshots.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        Assert.IsNotNull(first);
        return first.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }
}
