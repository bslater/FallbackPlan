using FallbackPlan.Domain.Identifiers;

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
/// Files are recorded in walk order, so a file is often recorded after a
/// later one has appended. Its end is placed after its own last record, not
/// after the later file's. A file counts once its own records are
/// acknowledged, whichever file was recorded first, so the files counted
/// and the bytes counted name the same files.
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

    [TestMethod]
    public void AFileRecordedAfterLaterFilesAppended_CountsOnceItsOwnRecordsAreAcknowledged()
    {
        // Files are recorded in walk order, and a file after this one may
        // already have appended into the next blob by the time this one is
        // recorded. This file's end is after its own record, not after that
        // file's, so it counts once its own blob is acknowledged.
        var tally = new BackedUpTally();
        var first = tally.BeginFile(10);
        var second = tally.BeginFile(10);

        tally.BlobOpened();
        tally.RecordAppended(first, Id(1), 10);
        tally.BlobSealed(Blob(1));
        tally.BlobOpened();
        tally.RecordAppended(second, Id(2), 10);
        tally.BlobSealed(Blob(2));

        tally.EndFile(first, published: true);
        tally.BlobAcknowledged(Blob(1));
        Assert.AreEqual((10L, 1L), tally.Read(), "the first file's own blob is acknowledged, the second's is not");

        tally.EndFile(second, published: true);
        Assert.AreEqual((10L, 1L), tally.Read(), "the second file's blob is still unacknowledged");
        tally.BlobAcknowledged(Blob(2));
        Assert.AreEqual((20L, 2L), tally.Read());
    }

    [TestMethod]
    public void AFileWhoseRecordLandedFirst_CountsFirst_SoBothMeasuresNameTheSameFiles()
    {
        // Two files in flight append in either order, so at a blob's edge the
        // later file's record can be in the blob acknowledged first. The bytes
        // that blob carried are the later file's; the file that counts is the
        // later file too, not the earlier one, whose record is still held.
        var tally = new BackedUpTally();
        var first = tally.BeginFile(10);
        var second = tally.BeginFile(10);

        tally.BlobOpened();
        tally.RecordAppended(second, Id(2), 10);
        tally.BlobSealed(Blob(1));
        tally.BlobOpened();
        tally.RecordAppended(first, Id(1), 10);
        tally.BlobSealed(Blob(2));

        tally.EndFile(first, published: true);
        tally.EndFile(second, published: true);
        tally.BlobAcknowledged(Blob(1));
        Assert.AreEqual((10L, 1L), tally.Read(), "the file whose record was acknowledged, and only that file");

        tally.BlobAcknowledged(Blob(2));
        Assert.AreEqual((20L, 2L), tally.Read());
    }

    private static ObjectId Id(byte ordinal) => ObjectId.FromBytes(Enumerable.Repeat(ordinal, 32).ToArray());

    private static BlobId Blob(byte ordinal) => BlobId.FromBytes(Enumerable.Repeat(ordinal, 16).ToArray());

    private static byte[] RandomBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
