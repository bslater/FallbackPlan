using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// The entries of each folder a tree snapshot holds, kept in its session's
/// spool until the catalogue records them (ADR-0151; ADR-0201 Amendment 5;
/// NFR-PERF-001): each folder reads back as it was written, in order, its
/// entries across as many blocks as they fill, whatever their names; and
/// entries the catalogue does not read, for a folder it already holds, are
/// read past.
/// </summary>
/// <remarks>Does not establish FR-MAN-006: nothing here is reused.</remarks>
[TestClass]
public sealed class CapturedFolderLogTests : ArchiveTestHarness
{
    private string LogPath => Path.Combine(SpoolDirectory, $"record-tables-{Guid.NewGuid():N}.folders");

    private static ObjectId Id(int seed)
    {
        var bytes = new byte[ObjectId.Size];
        BitConverter.TryWriteBytes(bytes, seed);
        bytes[^1] = 0xC3;
        return ObjectId.FromBytes(bytes);
    }

    private static List<CatalogueFolderEntry> Entries(int from, int count) =>
    [
        .. Enumerable.Range(from, count).Select(index => new CatalogueFolderEntry(
            $"entry-{index:d5}.bin", index % 2 == 0 ? EntryKind.File : EntryKind.DirectoryPlaceholder, Id(index))),
    ];

    [TestMethod]
    public void EachFolder_ReadsBackAsItWasWritten_InTheOrderItWasWritten()
    {
        Directory.CreateDirectory(SpoolDirectory);

        // A block's worth and one more, the last block of one; a folder of
        // none; names no ASCII spells; and two blocks and more.
        var blockAndOne = Entries(0, 257);
        List<CatalogueFolderEntry> named =
        [
            new("café.txt", EntryKind.File, Id(9_001)),
            new("日本語の名前", EntryKind.DirectoryPlaceholder, Id(9_002)),
            new("link", EntryKind.Symlink, Id(9_003)),
        ];
        var many = Entries(1_000, 600);

        using var log = CapturedFolderLog.Create(LogPath);
        log.Append(Id(1), blockAndOne);
        log.Append(Id(2), []);
        log.Append(Id(3), named);
        log.Append(Id(4), many);
        Assert.AreEqual(4, log.Count);

        List<(ObjectId Tree, List<CatalogueFolderEntry> Entries)> read =
            [.. log.ReadAll().Select(folder => (folder.TreeId, folder.Entries.ToList()))];

        SequenceAssert.AreEqual([Id(1), Id(2), Id(3), Id(4)], read.Select(folder => folder.Tree));
        SequenceAssert.AreEqual(blockAndOne, read[0].Entries);
        Assert.IsEmpty(read[1].Entries);
        SequenceAssert.AreEqual(named, read[2].Entries);
        SequenceAssert.AreEqual(many, read[3].Entries);
    }

    [TestMethod]
    public void AFoldersEntriesLeftUnread_AreReadPast()
    {
        Directory.CreateDirectory(SpoolDirectory);
        using var log = CapturedFolderLog.Create(LogPath);
        log.Append(Id(1), Entries(0, 300));
        log.Append(Id(2), Entries(400, 600));
        log.Append(Id(3), Entries(2_000, 2));

        // The first not read at all, as for a folder the catalogue already
        // holds; the second only into its second block; the third whole.
        List<(ObjectId Tree, List<CatalogueFolderEntry> Entries)> read = [];
        var index = 0;
        foreach (var (tree, entries) in log.ReadAll())
        {
            List<CatalogueFolderEntry> taken = index++ switch
            {
                0 => [],
                1 => [.. entries.Take(260)],
                _ => [.. entries],
            };
            read.Add((tree, taken));
        }

        SequenceAssert.AreEqual([Id(1), Id(2), Id(3)], read.Select(folder => folder.Tree));
        SequenceAssert.AreEqual(Entries(400, 260), read[1].Entries);
        SequenceAssert.AreEqual(Entries(2_000, 2), read[2].Entries);
    }

    [TestMethod]
    public void AFoldersEntries_AreReadOnce_AndNothingIsAddedOnceTheyHaveBeenRead()
    {
        Directory.CreateDirectory(SpoolDirectory);
        using var log = CapturedFolderLog.Create(LogPath);
        log.Append(Id(1), Entries(0, 4));

        foreach (var (_, entries) in log.ReadAll())
        {
            Assert.HasCount(4, entries.ToList());
            var twice = Assert.ThrowsExactly<InvalidOperationException>(() => entries.ToList());
            Assert.Contains("once", twice.Message, StringComparison.Ordinal);
        }

        var late = Assert.ThrowsExactly<InvalidOperationException>(() => log.Append(Id(2), []));
        Assert.Contains("published", late.Message, StringComparison.Ordinal);
    }
}
