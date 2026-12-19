using System.Text.RegularExpressions;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// What the verbs that work on a repository in this process say of what they
/// did, read whole (NFR-UX-002, ADR-0031 Amendment 87): a repository created,
/// with what its passphrase is; one file version verified end to end; and one
/// file restored.
/// </summary>
[TestClass]
public sealed class DirectVerbSentencesTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task ANewRepository_SaysWhatItCreated_WhatThePassphraseIs_AndThatItsFormatIsUnstable()
    {
        var created = await _cli.InitAsync();

        var said = Lines(created.Output);
        Assert.ContainsSingle(said.Where(line => Regex.IsMatch(line, "^created repository [A-Za-z2-7]+$")), created.All);
        CollectionAssert.Contains(said, "the passphrase is the only key: it can never change, and losing it loses the backup.", created.All);
        CollectionAssert.Contains(
            said, "note: format is UNSTABLE (phase 0) — the descriptor says so (specification 01 §3.2).", created.All);
    }

    [TestMethod]
    public async Task OneFileVersionVerified_SaysEverySegmentAndTheWholeFileHashWereVerified()
    {
        await _cli.InitAsync();
        var archive = await _cli.RunAsync("archive", _cli.WriteFile("notes.txt", "kept"));
        var version = Field(Lines(archive.Output), "file version");

        var verify = await _cli.RunAsync("verify", "--file", version);

        Assert.AreEqual(0, verify.ExitCode, verify.All);
        CollectionAssert.Contains(Lines(verify.Output), "file: OK (every segment and the whole-file hash verified)", verify.All);
    }

    [TestMethod]
    public async Task OneFileRestored_SaysHowManyBytesItWroteAndWhere()
    {
        await _cli.InitAsync();
        var archive = await _cli.RunAsync("archive", _cli.WriteFile("notes.txt", "kept"));
        var snapshot = Field(Lines(archive.Output), "snapshot id");
        var destination = Path.Combine(_cli.WorkPath, "restored.txt");

        var restore = await _cli.RunAsync("restore-file", "--snapshot", snapshot, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        CollectionAssert.Contains(Lines(restore.Output), $"restored 4 bytes to {destination} (whole-file hash verified)", restore.All);
    }

    private static string Field(string[] lines, string label) =>
        Assert.ContainsSingle(lines.Where(line => line.StartsWith(label, StringComparison.Ordinal)))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];

    private static string[] Lines(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
