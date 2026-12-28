using System.Text.RegularExpressions;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// In direct mode, <c>verify</c> and <c>check</c> sweep the repository's
/// blobs eight at once, and name the blobs that fail in listing order, as a
/// sweep of one blob at a time named them (FR-VER-004; ADR-0249).
/// </summary>
/// <remarks>
/// The repository is on a local path, which answers at once; its reads are
/// held here as an object store's round trip would hold them, which is what
/// a sweep one blob at a time waited out at every blob.
/// </remarks>
[TestClass]
public sealed class DirectVerifySweepAheadTests : IDisposable
{
    private static readonly Regex Failed = new(@"FAILED\s+(blobs/\S+):", RegexOptions.CultureInvariant);

    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    [DataRow("verify")]
    [DataRow("check")]
    public async Task ASweep_VerifiesEightBlobsAtOnce_AndNoMore(string verb)
    {
        await ArchiveAsync(runs: 6);
        var blobs = await BlobsAsync();
        Assert.IsGreaterThan(8, blobs.Length, "premise: the repository holds more blobs than a window does");

        var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(20));
        CliSession.StoreInFlow = gauge.Wrap;
        var swept = await _cli.RunAsync(verb, "--level", "digest");

        Assert.AreEqual(0, swept.ExitCode, swept.All);
        Assert.AreEqual(8, gauge.PeakHeld, "the sweep verifies eight blobs at once, and no more");
        Assert.AreEqual(0, gauge.Held);
    }

    [TestMethod]
    [DataRow("verify")]
    [DataRow("check")]
    public async Task TheBlobsThatFail_AreNamedInListingOrder_ThoughTheirAnswersComeBackLastFirst(string verb)
    {
        await ArchiveAsync(runs: 6);
        var blobs = await BlobsAsync();
        var damaged = blobs.Where((_, index) => index % 4 == 1).ToArray();
        foreach (var key in damaged)
        {
            var path = Path.Combine(_cli.RepositoryPath, key.Replace('/', Path.DirectorySeparatorChar));
            var bytes = await File.ReadAllBytesAsync(path);
            bytes[200] ^= 0x5A;
            await File.WriteAllBytesAsync(path, bytes);
        }

        var gauge = new BlobReadGauge(TimeSpan.FromMilliseconds(10)) { LastFirst = true };
        CliSession.StoreInFlow = gauge.Wrap;
        var swept = await _cli.RunAsync(verb, "--level", "digest");

        Assert.AreNotEqual(0, swept.ExitCode, swept.All);
        Assert.IsGreaterThan(1, gauge.PeakHeld, "premise: the blobs were verified together");
        CollectionAssert.AreEqual(
            damaged,
            Failed.Matches(swept.All).Select(match => match.Groups[1].Value).ToArray(),
            swept.All);
    }

    /// <summary>Archives one file a run, each run sealing blobs of its own.</summary>
    private async Task ArchiveAsync(int runs)
    {
        await _cli.InitAsync();
        for (var run = 0; run < runs; run++)
        {
            var file = _cli.WriteFile($"run{run}/notes.txt", new string((char)('a' + run), 4_000 + run));
            var archive = await _cli.RunAsync("archive", file);
            Assert.AreEqual(0, archive.ExitCode, archive.All);
        }
    }

    private async Task<string[]> BlobsAsync()
    {
        var keys = new List<string>();
        await foreach (var entry in new LocalFileSystemObjectStore(_cli.RepositoryPath)
            .ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return [.. keys];
    }
}
