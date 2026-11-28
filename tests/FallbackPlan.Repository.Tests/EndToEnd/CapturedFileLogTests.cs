using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The catalogue facts of each version a tree snapshot creates, kept in its
/// session's spool until the snapshot publishes (ADR-0201 Amendment 4;
/// NFR-PERF-001): each reads back as it was written, in the order it was
/// written, with the objects it needs across as many blocks as they fill. The
/// log is the session's and goes when the session does, and one a crashed
/// session left is removed by the next that spills.
/// </summary>
/// <remarks>
/// That the walk writes what the catalogue records, and the projection
/// records what it reads, is held by the suites that read the catalogue after
/// a tree snapshot: the incremental, metadata-only, damage-reach and run
/// suites. Does not establish FR-MAN-006: nothing here is reused.
/// </remarks>
[TestClass]
public sealed class CapturedFileLogTests : ArchiveTestHarness
{
    private string LogPath => Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.files");

    private static ObjectId Id(int seed)
    {
        var bytes = new byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, seed);
        bytes[^1] = 0xA5;
        return ObjectId.FromBytes(bytes);
    }

    private static List<ObjectId> Ids(int from, int count) => [.. Enumerable.Range(from, count).Select(Id)];

    [TestMethod]
    public void EachVersion_ReadsBackAsItWasWritten_InTheOrderItWasWritten()
    {
        Directory.CreateDirectory(SpoolDirectory);
        CapturedFileFacts full = new(
            Id(1), 123_456_789_012, 1_722_600_000_000, ulong.MaxValue, 42, HasAlternateStreams: true,
            MetadataDigest: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32 },
            ContentsOf: Id(2));
        CapturedFileFacts bare = new(Id(3), 0, null, null, null, false, null, null);
        CapturedFileFacts large = new(Id(4), 7, 9, null, 11, false, new byte[] { 0xFF }, null);
        CapturedFileFacts past = new(Id(5), 8, null, 12, null, false, null, null);

        // Three blocks' worth and more, the last short: 1,024 a block. And a
        // block's worth and one more, the last block of one.
        var many = Ids(1_000, 2_500);
        var blockAndOne = Ids(5_000, 1_025);

        using var log = CapturedFileLog.Create(LogPath);
        log.Append(full, Ids(10, 3));
        log.Append(bare, []);
        log.Append(large, many);
        log.Append(past, blockAndOne);
        Assert.AreEqual(4, log.Count);

        List<(CapturedFileFacts Facts, List<ObjectId> Contents)> read = [];
        log.ReadEach((facts, contents) => read.Add((facts, [.. contents])));

        Assert.HasCount(4, read);
        AssertSame(full, read[0].Facts);
        SequenceAssert.AreEqual(Ids(10, 3), read[0].Contents);
        AssertSame(bare, read[1].Facts);
        Assert.IsEmpty(read[1].Contents);
        AssertSame(large, read[2].Facts);
        SequenceAssert.AreEqual(many, read[2].Contents);
        AssertSame(past, read[3].Facts);
        SequenceAssert.AreEqual(blockAndOne, read[3].Contents);
    }

    [TestMethod]
    public void AVersionsContentsLeftUnread_AreReadPast()
    {
        Directory.CreateDirectory(SpoolDirectory);
        using var log = CapturedFileLog.Create(LogPath);
        log.Append(new(Id(1), 1, null, null, null, false, null, null), Ids(100, 1_500));
        log.Append(new(Id(2), 2, null, null, null, false, null, null), Ids(200, 2_100));
        log.Append(new(Id(3), 3, null, null, null, false, null, null), Ids(300, 2));

        List<(ObjectId Version, List<ObjectId> Contents)> read = [];
        log.ReadEach((facts, contents) =>
        {
            // The first not read at all, the second only into its second
            // block, the third whole.
            List<ObjectId> taken = facts.LogicalLength switch
            {
                1 => [],
                2 => [.. contents.Take(1_030)],
                _ => [.. contents],
            };
            read.Add((facts.ObjectId, taken));
        });

        SequenceAssert.AreEqual([Id(1), Id(2), Id(3)], read.Select(version => version.Version));
        SequenceAssert.AreEqual(Ids(200, 1_030), read[1].Contents);
        SequenceAssert.AreEqual(Ids(300, 2), read[2].Contents);
    }

    [TestMethod]
    public void AVersionsContents_AreReadOnce_AndNothingIsAddedOnceTheyHaveBeenRead()
    {
        Directory.CreateDirectory(SpoolDirectory);
        using var log = CapturedFileLog.Create(LogPath);
        log.Append(new(Id(1), 1, null, null, null, false, null, null), Ids(100, 4));

        log.ReadEach((_, contents) =>
        {
            Assert.HasCount(4, contents.ToList());
            var twice = Assert.ThrowsExactly<InvalidOperationException>(() => contents.ToList());
            Assert.Contains("once", twice.Message, StringComparison.Ordinal);
        });

        var late = Assert.ThrowsExactly<InvalidOperationException>(
            () => log.Append(new(Id(2), 2, null, null, null, false, null, null), []));
        Assert.Contains("published", late.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task OnceATreeSnapshotPublishes_ItsSpoolHoldsNothingOfItsCapturedFiles()
    {
        var source = new FakeFileSystemSource();
        source.AddFile("docs/a.txt", [1, 2, 3]);
        source.AddFile("docs/b.txt", [4, 5, 6]);
        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, "catalogue.db"), Repo);

        var published = await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory, FormatVersions.SealedDataPlane, observer: null, catalogue)
            .PublishAsync(new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = Enumerable.Repeat((byte)0xC7, 16).ToArray(),
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "fallbackplan-tests/1.0",
            }, CancellationToken.None);

        // The catalogue learned both versions from the log, which is gone.
        Assert.AreEqual(2, published.FileCount);
        Assert.IsNotNull(catalogue.LookupPath(Enumerable.Repeat((byte)0xC7, 16).ToArray(), "docs/a.txt"));
        Assert.IsNotNull(catalogue.LookupPath(Enumerable.Repeat((byte)0xC7, 16).ToArray(), "docs/b.txt"));
        Assert.IsEmpty(Directory.GetFiles(SpoolDirectory, "record-tables-*"));
    }

    [TestMethod]
    public async Task ALogACrashedSessionLeft_IsRemovedByTheNextSessionThatSpills()
    {
        // What a session that died mid-run leaves: its spill, and its log
        // beside it, held by nothing; and a log whose spill the system deleted
        // when its session died, as Windows does with a file opened to be
        // deleted on close.
        Directory.CreateDirectory(SpoolDirectory);
        var left = Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.spill");
        await File.WriteAllBytesAsync(left, new byte[4096]);
        var leftLog = Path.ChangeExtension(left, ".files");
        await File.WriteAllBytesAsync(leftLog, new byte[4096]);
        var orphanLog = Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.files");
        await File.WriteAllBytesAsync(orphanLog, new byte[4096]);

        // And the folders' log and the hints the same session kept beside the
        // spill (Amendment 5), and both of another's whose spill is gone.
        string[] beside = [Path.ChangeExtension(left, ".folders"), Path.ChangeExtension(left, ".hints")];
        string[] orphans =
        [
            Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.folders"),
            Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.hints"),
        ];
        foreach (var path in beside.Concat(orphans))
        {
            await File.WriteAllBytesAsync(path, new byte[4096]);
        }

        var store = CreateStore();
        using var keys = CreateKeys();
        var session = CreateArchiver(store, keys).OpenSession();
        await using (session)
        {
            using var source = new MemoryStream(BuildTestFile());
            _ = await session.ArchiveFileAsync(source, priorVersion: null, CancellationToken.None);
            await session.FlushAsync(CancellationToken.None);

            Assert.IsFalse(File.Exists(left), "the next session that spilled should have removed the crashed one's spill");
            Assert.IsFalse(File.Exists(leftLog), "and the log beside it");
            Assert.IsFalse(File.Exists(orphanLog), "and a log with no spill beside it");
            foreach (var path in beside.Concat(orphans))
            {
                Assert.IsFalse(File.Exists(path), $"and {Path.GetFileName(path)}");
            }
        }
    }

    private static void AssertSame(CapturedFileFacts expected, CapturedFileFacts actual)
    {
        Assert.AreEqual(expected.ObjectId, actual.ObjectId);
        Assert.AreEqual(expected.LogicalLength, actual.LogicalLength);
        Assert.AreEqual(expected.ModifiedAt, actual.ModifiedAt);
        Assert.AreEqual(expected.IdentityDevice, actual.IdentityDevice);
        Assert.AreEqual(expected.IdentityFileId, actual.IdentityFileId);
        Assert.AreEqual(expected.HasAlternateStreams, actual.HasAlternateStreams);
        Assert.AreEqual(expected.MetadataDigest is null, actual.MetadataDigest is null);
        if (expected.MetadataDigest is { } digest)
        {
            SequenceAssert.AreEqual(digest.ToArray(), actual.MetadataDigest!.Value.ToArray());
        }

        Assert.AreEqual(expected.ContentsOf, actual.ContentsOf);
    }
}
