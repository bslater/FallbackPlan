using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// A sparse file's holes as the local scanner finds them, on every platform
/// (FR-ARCH-013; ADR-0079 Amendment 1): POSIX asks the file for its holes,
/// and Windows asks NTFS which ranges it allocated. A hole between data, one
/// at the end, one the whole length of the file and more of them than one of
/// the filesystem's answers holds are each found where they are; a file
/// whose zeroes were written has none. On Windows only a sparse file that is
/// no reparse point and whose content is on this device is asked: a
/// deduplicated file, one the overlay filter compresses and a cloud
/// provider's placeholder are each sparse with their data kept elsewhere, so
/// what NTFS has not allocated in them is not zeroes.
/// </summary>
/// <remarks>
/// Each file is made with <see cref="SparseFile.Create"/>, which marks it
/// sparse on Windows before anything is written, as a restore does: NTFS
/// allocates and zero-fills the ranges an ordinary file skips. Whether the
/// filesystem kept the holes is read from an oracle apart from the scanner,
/// the file's allocated size, and a filesystem that kept none makes the test
/// inconclusive rather than passing. NTFS allocates a sparse file in units of
/// 64 KiB, so a hole begins and ends on such a unit there, and the data here
/// is spaced so that each gap holds whole units.
/// </remarks>
[TestClass]
public sealed class ScannedSparseFileTests : IDisposable
{
    private const int KiB = 1024;
    private const int MiB = 1024 * KiB;

    /// <summary>Twice NTFS's sparse allocation unit, so each gap holds one whole.</summary>
    private const int Stride = 128 * KiB;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-scanned-sparse", Guid.NewGuid().ToString("n"))).FullName;

    private readonly LocalFileSystemSource _source = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public async Task AHoleBetweenData_IsFoundInsideTheGap()
    {
        var path = Path.Combine(_root, "between.bin");
        using (var file = SparseFile.Create(path, FileMode.CreateNew, holes: true))
        {
            file.Write("head"u8);
            file.Seek(MiB + 4, SeekOrigin.Begin);
            file.Write("tail"u8);
        }

        RequireKeptHoles(path);
        var hole = Assert.ContainsSingle(await HolesAsync());
        Assert.IsTrue(
            hole.Offset >= 4 && hole.Offset + hole.Length <= MiB + 4,
            $"hole [{hole.Offset}, +{hole.Length}) must sit inside the written gap");
    }

    [TestMethod]
    public async Task AHoleAtTheEnd_RunsToTheFilesLength()
    {
        var path = Path.Combine(_root, "tail.bin");
        using (var file = SparseFile.Create(path, FileMode.CreateNew, holes: true))
        {
            file.Write("head"u8);
            file.SetLength(2 * MiB);
        }

        RequireKeptHoles(path);
        var hole = Assert.ContainsSingle(await HolesAsync());
        Assert.IsGreaterThanOrEqualTo(4UL, hole.Offset);
        Assert.IsLessThanOrEqualTo((ulong)Stride, hole.Offset, "the hole begins after the data's first unit");
        Assert.AreEqual((ulong)(2 * MiB), hole.Offset + hole.Length, "the hole runs to the file's length");
    }

    [TestMethod]
    public async Task AFileThatIsAHoleFromEndToEnd_IsOneHoleOfItsLength()
    {
        var path = Path.Combine(_root, "empty.bin");
        using (var file = SparseFile.Create(path, FileMode.CreateNew, holes: true))
        {
            file.SetLength(4 * MiB);
        }

        RequireKeptHoles(path);
        var hole = Assert.ContainsSingle(await HolesAsync());
        Assert.AreEqual(0UL, hole.Offset);
        Assert.AreEqual((ulong)(4 * MiB), hole.Length);
    }

    [TestMethod]
    public async Task MoreHolesThanOneAnswerHolds_AreEachFound()
    {
        // A byte at the start of every stride, the last of them ending the
        // file, so that every hole is between data: far more of them than one
        // answer of the filesystem's carries.
        const int Islands = 300;
        var path = Path.Combine(_root, "many.bin");
        using (var file = SparseFile.Create(path, FileMode.CreateNew, holes: true))
        {
            for (var island = 0; island < Islands; island++)
            {
                file.Seek((long)island * Stride, SeekOrigin.Begin);
                file.WriteByte(1);
            }
        }

        RequireKeptHoles(path);
        var holes = await HolesAsync();
        Assert.HasCount(Islands - 1, holes, "a hole between each island and the next");
        for (var gap = 0; gap < holes.Count; gap++)
        {
            var hole = holes[gap];
            Assert.IsTrue(
                hole.Offset > (ulong)gap * Stride && hole.Offset + hole.Length <= (ulong)(gap + 1) * Stride,
                $"hole {gap} [{hole.Offset}, +{hole.Length}) must sit inside its gap, in order");
        }
    }

    [TestMethod]
    public async Task AFileWhoseZeroesWereWritten_HasNoHoles()
    {
        var path = Path.Combine(_root, "dense.bin");
        await File.WriteAllBytesAsync(path, new byte[2 * MiB]);

        Assert.IsEmpty(await HolesAsync(), "zeroes that were written are data");
    }

    [TestMethod]
    [DataRow(FileAttributes.SparseFile, true, DisplayName = "a sparse file")]
    [DataRow(FileAttributes.SparseFile | FileAttributes.Archive | FileAttributes.ReadOnly, true, DisplayName = "a sparse file with other bits")]
    [DataRow(FileAttributes.Normal, false, DisplayName = "a file not marked sparse")]
    [DataRow(FileAttributes.Archive, false, DisplayName = "a file with other bits, not sparse")]
    [DataRow(FileAttributes.SparseFile | FileAttributes.ReparsePoint, false, DisplayName = "a sparse reparse point: deduplicated, overlay-compressed or a placeholder")]
    [DataRow(FileAttributes.SparseFile | FileAttributes.Offline, false, DisplayName = "a sparse file whose content is offline")]
    [DataRow(FileAttributes.SparseFile | (FileAttributes)0x4_0000, false, DisplayName = "a sparse file recalled when opened")]
    [DataRow(FileAttributes.SparseFile | (FileAttributes)0x40_0000, false, DisplayName = "a sparse file recalled when its data is read")]
    public void NtfsIsAskedForTheHoles_OnlyOfASparseFileThatIsNoReparsePointAndIsOnThisDevice(
        FileAttributes attributes, bool asked) =>
        Assert.AreEqual(asked, SparseProbe.AsksNtfsForHoles(attributes));

    private static void RequireKeptHoles(string path)
    {
        var length = new FileInfo(path).Length;
        if (AllocatedSize.Of(path) > length / 2)
        {
            Assert.Inconclusive("This filesystem keeps no holes, so the scan has none to find.");
        }
    }

    private async Task<List<SparseExtent>> HolesAsync()
    {
        ScanEntry? entry = null;
        await foreach (var scanEvent in _source.ScanAsync(_root, new ScanOptions(), CancellationToken.None))
        {
            if (scanEvent is ScanEvent.Leaf leaf)
            {
                Assert.IsNull(entry, "the folder holds one file");
                entry = leaf.Entry;
            }
        }

        Assert.IsNotNull(entry);
        return [.. entry.SparseExtents];
    }
}
