using System.Globalization;
using System.Text.RegularExpressions;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the engineering verbs print of a repository's records, each field
/// named as the specification names it (ADR-0031 Amendment 82): an archived
/// snapshot's objects, a blob's envelope and record table, and a file
/// version's decoded manifest. These are diagnostic records, read beside the
/// specification and left aside from translation as findings and logs are,
/// so this holds their shape where a move might change it; it does not
/// establish NFR-UX-002.
/// </summary>
[TestClass]
public sealed class RecordDumpLinesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task AnArchive_NamesEachObjectItPublished()
    {
        var archive = await ArchiveAsync();

        AssertLines(
            Lines(archive.Output),
            "^snapshot id       [0-9a-f]{32}$",
            "^snapshot object   [0-9a-f]{64}$",
            "^file version      [0-9a-f]{64}$",
            "^root tree         [0-9a-f]{64}$",
            "^index delta       [a-z2-7]+$",
            "^segments          1 \\(4 bytes\\) in 1 data blob\\(s\\)$");
    }

    [TestMethod]
    public async Task AFileVersionsManifest_IsDecodedFieldByField()
    {
        var archive = await ArchiveAsync();
        var version = Field(Lines(archive.Output), "file version");

        var inspected = await _cli.RunAsync("inspect-manifest", version);

        Assert.AreEqual(0, inspected.ExitCode, inspected.All);
        AssertLines(
            Lines(inspected.Output),
            "^object type    FileVersionManifest$",
            "^name           notes\\.txt$",
            "^length         4$",
            "^segments       1 \\(\\+0 sparse extents\\)$",
            "^whole-file     sha256:[0-9a-f]{64}$");
    }

    [TestMethod]
    public async Task ABlob_IsOpenedToItsEnvelopeAndRecordTable()
    {
        await ArchiveAsync();
        var key = Directory.EnumerateFiles(Path.Combine(_cli.RepositoryPath, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(_cli.RepositoryPath, file).Replace('\\', '/'))
            .First();

        var inspected = await _cli.RunAsync("inspect-blob", key);

        Assert.AreEqual(0, inspected.ExitCode, inspected.All);
        var lines = Lines(inspected.Output);
        AssertLines(
            lines[..5],
            "^blob id        [0-9a-f]{32}$",
            "^class          Data$",
            "^key generation [0-9]+$",
            "^counter        [0-9]+$",
            "^records        [0-9]+ in [0-9]+ bytes$");
        var records = int.Parse(lines[4].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture);
        Assert.IsGreaterThan(0, records);
        Assert.HasCount(records, lines[5..], string.Join(" | ", lines));
        Assert.IsTrue(lines[5..].All(line => Regex.IsMatch(line, "^  \\[[0-9]+\\] ")), string.Join(" | ", lines));
    }

    private async Task<CliHarness.Invocation> ArchiveAsync()
    {
        await _cli.InitAsync();
        var archive = await _cli.RunAsync("archive", _cli.WriteFile("notes.txt", "kept"));
        Assert.AreEqual(0, archive.ExitCode, archive.All);
        return archive;
    }

    private static string Field(string[] lines, string label) =>
        Assert.ContainsSingle(lines.Where(line => line.StartsWith(label, StringComparison.Ordinal)))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];

    private static void AssertLines(string[] lines, params string[] patterns)
    {
        Assert.HasCount(patterns.Length, lines, string.Join(" | ", lines));
        for (var at = 0; at < patterns.Length; at++)
        {
            Assert.IsTrue(Regex.IsMatch(lines[at], patterns[at]), $"line {at}: '{lines[at]}' is not /{patterns[at]}/");
        }
    }

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
