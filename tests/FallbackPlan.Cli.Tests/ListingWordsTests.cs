using System.Text.RegularExpressions;
using FallbackPlan.Api;
using FallbackPlan.Domain;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// The snapshot listing says each snapshot's capture, signature and
/// consistency in words of its own, <c>ls</c> says each entry's kind in a word
/// of its own, and a verification says its level in a word of its own, alike
/// through either gateway (NFR-UX-002, ADR-0031 Amendment 100).
/// </summary>
/// <remarks>
/// Each word is a column's, so the column is as wide as its widest word in the
/// culture that says it. A value this build has never heard of is said as it
/// came, or by its number, rather than guessed at. The pseudo-localised run
/// reads each word in a run; these read each in English.
/// </remarks>
[TestClass]
public sealed partial class ListingWordsTests : IDisposable
{
    private readonly CliHarness _cli = new();

    [TestMethod]
    [DataRow((byte)1, "complete")]
    [DataRow((byte)0, "partial")]
    public void EachCaptureStatus_IsSaidInAWordOfItsOwn(byte status, string word) =>
        Assert.AreEqual(word, CliApplication.CaptureWord(status));

    [TestMethod]
    [DataRow(1, "verified")]
    [DataRow(2, "BAD-SIG")]
    [DataRow(0, "unverified")]
    public void EachSignatureState_IsSaidInAWordOfItsOwn(int state, string word) =>
        Assert.AreEqual(word, CliApplication.SignatureWord(state));

    [TestMethod]
    [DataRow((byte)1, "live")]
    [DataRow((byte)2, "vss")]
    [DataRow((byte)3, "filesystem-snapshot")]
    [DataRow((byte)4, "application-quiesced")]
    [DataRow((byte)9, "unknown(9)")]
    public void EachConsistencyMethod_IsSaidInAWordOfItsOwn_AndOneNeverHeardOfByItsNumber(byte method, string word) =>
        Assert.AreEqual(word, CliApplication.ConsistencyWord(method));

    [TestMethod]
    public void AServicesSnapshot_IsListedInWordsOfItsOwn()
    {
        var snapshot = new SnapshotDescriptor(
            "0a1b", "set", 1_793_097_600_000, CaptureStatus: 0, Files: 3, Destinations: ["vault"], ConsistencyMethod: 1);

        Assert.AreEqual("0a1b  2026-10-27 10:40:00  partial   3 file(s)  live  vault", CliApplication.DescribeSnapshot(snapshot));
    }

    [TestMethod]
    [DataRow(EntryKind.DirectoryPlaceholder, "dir ")]
    [DataRow(EntryKind.Symlink, "link")]
    [DataRow(EntryKind.Special, "spec")]
    [DataRow(EntryKind.File, "file")]
    public void EachKindReadHere_IsListedInAColumnAsWideAsItsWidestWord(EntryKind kind, string column) =>
        Assert.AreEqual(column, CliApplication.KindColumn(kind));

    [TestMethod]
    [DataRow("directory", "dir ")]
    [DataRow("symlink", "link")]
    [DataRow("special", "spec")]
    [DataRow("file", "file")]
    [DataRow("fifo", "file")]
    public void EachKindAServiceNames_IsListedInTheSameColumn(string kind, string column) =>
        Assert.AreEqual(column, CliApplication.KindColumn(kind));

    [TestMethod]
    [DataRow("locator", "locator")]
    [DataRow("digest", "digest")]
    [DataRow("records", "records")]
    [DataRow("RECORDS", "records")]
    [DataRow("deep", "deep")]
    public void EachLevel_IsSaidInAWordOfItsOwn_AndOneNeverHeardOfAsItCame(string level, string word) =>
        Assert.AreEqual(word, OperationGateway.LevelWord(level));

    [TestMethod]
    public async Task ABackupReadHere_IsListedInWordsOfItsOwn_AndSoAreItsEntries()
    {
        await _cli.InitAsync();
        _cli.WriteFile("tree/one.txt", "first");
        _cli.WriteFile("tree/nested/two.txt", "second");
        Assert.AreEqual(0, (await _cli.RunAsync("backup", Path.Combine(_cli.WorkPath, "tree"))).ExitCode);

        var snapshots = await _cli.RunAsync("snapshots");
        var snapshot = Assert.ContainsSingle(Lines(snapshots.Output));
        Assert.EndsWith("  complete  verified    live", snapshot, StringComparison.Ordinal);

        var listed = await _cli.RunAsync("ls", snapshot[..snapshot.IndexOf(' ', StringComparison.Ordinal)]);
        Assert.AreEqual(0, listed.ExitCode, listed.All);
        var lines = Lines(listed.Output);
        Assert.ContainsSingle(lines.Where(line => line.StartsWith("dir   ", StringComparison.Ordinal) && line.EndsWith("nested", StringComparison.Ordinal)));
        Assert.ContainsSingle(lines.Where(line => FileLine().IsMatch(line) && line.EndsWith("one.txt", StringComparison.Ordinal)));
    }

    public void Dispose() => _cli.Dispose();

    private static string[] Lines(string text) =>
        text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).ToArray();

    [GeneratedRegex(@"^file\s+5  ")]
    private static partial Regex FileLine();
}
