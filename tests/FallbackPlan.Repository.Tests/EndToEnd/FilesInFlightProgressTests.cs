namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// What a run has backed up counts each file in flight against its own
/// planned length (ADR-0229 §6; FR-SVC-006). The tally kept one current
/// file's budget, which the walk set as each file began and its segments
/// counted against. Files archived at once would each overwrite it, and
/// one file's segments would spend another's budget. Here files of
/// different lengths are archived at once through one session, each begun
/// with its own length, and once the store has acknowledged every blob the
/// count is every byte they hold; once each is ended, every file counts.
/// </summary>
[TestClass]
public sealed class FilesInFlightProgressTests : ArchiveTestHarness
{
    [TestMethod]
    public async Task FilesArchivedAtOnce_EachCountsAgainstItsOwnPlannedLength()
    {
        // Lengths differ widely, so a segment charged to another file's
        // budget is cut short there, and the count falls below the bytes.
        var contents = Enumerable.Range(0, 16)
            .Select(at => RandomBytes(at % 4 == 0 ? (3 * 64 * 1024) + at : 1_000 + (at * 997), seed: 70 + at))
            .ToList();

        using var keys = CreateKeys();
        var session = CreateArchiver(CreateStore(), keys, SmallBlobPolicy with { Concurrency = 4 }, firstCounter: 1).OpenSession();
        await using (session)
        {
            var files = await Task.WhenAll(contents.Select(content => Task.Run(async () =>
            {
                var file = session.BackedUp.BeginFile(content.Length);
                using var source = new MemoryStream(content, writable: false);
                await session.ArchiveFileAsync(source, priorVersion: null, file, CancellationToken.None);
                return file;
            })));
            await session.FlushAsync(CancellationToken.None);

            Assert.AreEqual(
                (contents.Sum(content => (long)content.Length), 0L),
                session.BackedUp.Read(),
                "every byte each file archived counts against its own length, and no file has ended");

            foreach (var file in files)
            {
                session.BackedUp.EndFile(file, published: true);
            }

            Assert.AreEqual((contents.Sum(content => (long)content.Length), (long)contents.Count), session.BackedUp.Read());
        }
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
