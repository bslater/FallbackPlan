using System.Text.RegularExpressions;
using FallbackPlan.Domain;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// <c>restore-file --snapshot</c> finds the snapshot it names as a targeted
/// forensic rebuild does (ADR-0243 Amendment 1; FR-RST-001): it reads the
/// snapshot keys that name it first, and the rest only when none of them
/// holds it, so it neither reads nor warns of a snapshot it was not asked for.
/// </summary>
/// <remarks>
/// The key is never evidence. A snapshot filed under a key that does not name
/// it is found among the rest, as one read in listing order found it. Before,
/// the lookup read every snapshot in listing order until it met the one named,
/// and said that each one before it that would not open had failed
/// authentication.
/// </remarks>
[TestClass]
public sealed class RestoreFileSnapshotLookupTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task ASnapshotNamed_IsReadFirst_SoOneListedBeforeItThatWillNotOpenGoesUnmentioned()
    {
        var (first, second) = await TwoSnapshotsAsync();
        var tampered = File.ReadAllBytes(first.Path);
        tampered[^1] ^= 0xFF;
        File.WriteAllBytes(first.Path, tampered);
        var destination = Path.Combine(_cli.WorkPath, "named.txt");

        var restore = await _cli.RunAsync("restore-file", "--snapshot", second.Id, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.AreEqual(second.Content, File.ReadAllText(destination));
        Assert.DoesNotContain("failed authentication", restore.All, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ASnapshotFiledUnderAKeyThatDoesNotNameIt_IsFoundAmongTheRest()
    {
        var (first, _) = await TwoSnapshotsAsync();
        var elsewhere = Path.Combine(Path.GetDirectoryName(first.Path)!, Base32.Encode(Enumerable.Repeat((byte)0xEE, 16).ToArray()));
        File.Move(first.Path, elsewhere);
        var destination = Path.Combine(_cli.WorkPath, "misfiled.txt");

        var restore = await _cli.RunAsync("restore-file", "--snapshot", first.Id, "--output", destination);

        Assert.AreEqual(0, restore.ExitCode, restore.All);
        Assert.AreEqual(first.Content, File.ReadAllText(destination));
    }

    [TestMethod]
    public async Task ASnapshotNoKeyHolds_IsNotFound()
    {
        await TwoSnapshotsAsync();
        var destination = Path.Combine(_cli.WorkPath, "absent.txt");

        var restore = await _cli.RunAsync(
            "restore-file", "--snapshot", Convert.ToHexStringLower(Enumerable.Repeat((byte)0xEF, 16).ToArray()), "--output", destination);

        Assert.AreNotEqual(0, restore.ExitCode, restore.All);
        Assert.IsFalse(File.Exists(destination));
    }

    /// <summary>
    /// Archives two one-file snapshots and answers each one's identifier, the
    /// file it is filed under and what its file holds, in the order the store
    /// lists them.
    /// </summary>
    private async Task<(Archived First, Archived Second)> TwoSnapshotsAsync()
    {
        await _cli.InitAsync();
        var archived = new List<(string Id, string Content)>();
        foreach (var content in (string[])["one", "two"])
        {
            var archive = await _cli.RunAsync("archive", _cli.WriteFile($"{content}/a.txt", content));
            Assert.AreEqual(0, archive.ExitCode, archive.All);
            archived.Add((Regex.Match(archive.Output, @"^snapshot id\s+([0-9a-f]+)\s*$", RegexOptions.Multiline).Groups[1].Value, content));
        }

        var files = Directory.GetFiles(Path.Combine(_cli.RepositoryPath, "snapshots"), "*", SearchOption.AllDirectories);
        var filed = archived
            .Select(each => new Archived(
                each.Id, files.Single(file => Path.GetFileName(file) == Base32.Encode(Convert.FromHexString(each.Id))), each.Content))
            .OrderBy(each => each.Path, StringComparer.Ordinal)
            .ToArray();
        return (filed[0], filed[1]);
    }

    private sealed record Archived(string Id, string Path, string Content);
}
