using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Repository.Tests;

/// <summary>
/// The spool a run told what changed keeps the folders it takes unwalked in,
/// between deciding so and the walk taking them (ADR-0186; ADR-0201
/// Amendment 8; NFR-PERF-001): each reused folder read back as it was
/// written, folder by folder with its access time and its entries; a stretch
/// abandoned part-way gone, the next written over it; and the file of a run
/// that did not close it removed by the next run's.
/// </summary>
[TestClass]
public sealed class ReusedFolderSpoolTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "fbp-reused-spool-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static ObjectId Id(byte value)
    {
        var bytes = new byte[ObjectId.Size];
        bytes[0] = value;
        bytes[^1] = 0x5A;
        return ObjectId.FromBytes(bytes);
    }

    private static CatalogueFolderEntry Entry(string name, EntryKind kind, byte id) => new(name, kind, Id(id));

    [TestMethod]
    public void ReusedFolders_ReadBackAsWritten_FolderByFolder_WithTheirTimesAndEntries()
    {
        using var spool = ReusedFolderSpool.Create(_directory);

        var docs = spool.Begin();
        spool.Folder(Id(1), 1_722_000_000_000);
        spool.Entry(Entry("a.txt", EntryKind.File, 11));
        spool.Entry(Entry("sub", EntryKind.DirectoryPlaceholder, 2));
        spool.Folder(Id(2), accessedAt: null);
        spool.Entry(Entry("déjà vu.txt", EntryKind.File, 12));
        spool.Folder(Id(3), 7);
        spool.End();

        var photos = spool.Begin();
        spool.Folder(Id(4), accessedAt: null);
        spool.Entry(Entry("beach.jpg", EntryKind.File, 14));
        spool.End();

        // In either order, and more than once.
        var second = spool.Read(photos).ToList();
        var (tree, time, entries) = Assert.ContainsSingle(second);
        Assert.AreEqual(Id(4), tree);
        Assert.IsNull(time);
        Assert.AreEqual(Entry("beach.jpg", EntryKind.File, 14), Assert.ContainsSingle(entries));

        for (var reading = 0; reading < 2; reading++)
        {
            var first = spool.Read(docs).ToList();
            Assert.HasCount(3, first);
            Assert.AreEqual(Id(1), first[0].TreeId);
            Assert.AreEqual(1_722_000_000_000UL, first[0].AccessedAt);
            CollectionAssert.AreEqual(
                new[] { Entry("a.txt", EntryKind.File, 11), Entry("sub", EntryKind.DirectoryPlaceholder, 2) },
                first[0].Entries.ToArray());
            Assert.AreEqual(Id(2), first[1].TreeId);
            Assert.IsNull(first[1].AccessedAt);
            Assert.AreEqual("déjà vu.txt", Assert.ContainsSingle(first[1].Entries).Name);
            Assert.AreEqual(Id(3), first[2].TreeId);
            Assert.AreEqual(7UL, first[2].AccessedAt);
            Assert.IsEmpty(first[2].Entries, "a folder of nothing");
        }
    }

    [TestMethod]
    public void AStretchAbandonedPartWay_IsGone_AndTheNextIsWrittenOverIt()
    {
        using var spool = ReusedFolderSpool.Create(_directory);

        var kept = spool.Begin();
        spool.Folder(Id(1), 1);
        spool.Entry(Entry("kept.txt", EntryKind.File, 11));
        spool.End();

        var abandoned = spool.Begin();
        spool.Folder(Id(2), 2);
        spool.Entry(Entry("chained.txt", EntryKind.File, 12));
        spool.Folder(Id(3), 3);
        spool.Abandon();

        var next = spool.Begin();
        Assert.AreEqual(abandoned, next, "the next is written where the abandoned one began");
        spool.Folder(Id(4), accessedAt: null);
        spool.Entry(Entry("next.txt", EntryKind.File, 14));
        spool.End();

        Assert.AreEqual("kept.txt", Assert.ContainsSingle(Assert.ContainsSingle(spool.Read(kept).ToList()).Entries).Name);
        var (tree, _, entries) = Assert.ContainsSingle(spool.Read(next).ToList());
        Assert.AreEqual(Id(4), tree);
        Assert.AreEqual("next.txt", Assert.ContainsSingle(entries).Name);
    }

    [TestMethod]
    public void ASpool_IsDeletedWhenItCloses_AndOneNoRunHolds_IsRemovedByTheNext()
    {
        Directory.CreateDirectory(_directory);

        // What a crashed run leaves: a spool nobody holds.
        var left = Path.Combine(_directory, "reused-folders-0123456789abcdef0123456789abcdef.spool");
        File.WriteAllBytes(left, [1, 2, 3]);

        using (var spool = ReusedFolderSpool.Create(_directory))
        {
            Assert.IsFalse(File.Exists(left), "the next run's spool removed it");
            Assert.ContainsSingle(Directory.GetFiles(_directory, "reused-folders-*.spool"));

            // A live run's is not removed by another's.
            using var other = ReusedFolderSpool.Create(_directory);
            Assert.HasCount(2, Directory.GetFiles(_directory, "reused-folders-*.spool"));
        }

        Assert.IsEmpty(Directory.GetFiles(_directory, "reused-folders-*.spool"));
    }
}
