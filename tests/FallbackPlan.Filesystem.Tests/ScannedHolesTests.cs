using System.Globalization;
using System.Runtime;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// What the local scanner keeps of a sparse file's holes (ADR-0201
/// Amendment 6; NFR-PERF-001, FR-ARCH-013): nothing for each. A scanned
/// entry's holes are found in the file as they are enumerated, and found again
/// from the file's start each time, so its entry costs the same however many
/// holes the file has, and a capture can take them one at a time.
/// </summary>
/// <remarks>
/// The measurement is the heap after a compacting collection, with the entry
/// held and again once it has been let go, as the repository's retention
/// tests read it. The collector's settings and its heap are the process's, so
/// the class runs alone.
/// </remarks>
[DoNotParallelize] // The heap and the collector's compaction setting are the process's.
[TestClass]
public sealed class ScannedHolesTests : IDisposable
{
    /// <summary>
    /// How many holes the file has: enough that a list of them, at 16 bytes a
    /// hole, is far past what an entry holds of its own.
    /// </summary>
    private const int Holes = 8_192;

    /// <summary>
    /// A byte of data at the start of every stride and a hole for the rest, so
    /// every hole is whole blocks on a filesystem of blocks of up to 32 KiB.
    /// The data allocates a block a stride, 32 MiB in all at 4 KiB blocks.
    /// </summary>
    private const int Stride = 64 * 1024;

    /// <summary>What an entry may keep for each hole of its file.</summary>
    private const double BytesPerHole = 1;

    private const int Releases = 3;

    private const int LargeObjectHeap = 3;

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-scan-holes", Guid.NewGuid().ToString("n"));

    private readonly LocalFileSystemSource _source = new();

    public ScannedHolesTests() => Directory.CreateDirectory(_root);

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
    [PlatformCondition(TestPlatforms.Posix, "NTFS allocates a sparse file in 64 KiB units, so a byte every 64 KiB leaves it no hole")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task AScannedSparseFile_KeepsNothingInItsEntryForEachOfItsHoles()
    {
        var path = Path.Combine(_root, "sparse.bin");
        using (var stream = File.Create(path))
        {
            for (var stretch = 0; stretch <= Holes; stretch++)
            {
                stream.Seek((long)stretch * Stride, SeekOrigin.Begin);
                stream.WriteByte(1);
            }
        }

        // Whether the filesystem kept the holes, from an oracle apart from
        // the scanner's probe: one that did must have them found.
        if (AllocatedSize.Of(path) > (long)Holes * Stride / 2)
        {
            Assert.Inconclusive("This filesystem keeps no holes, so the scan has none to find.");
        }

        List<string> releases = [];
        var perHole = double.PositiveInfinity;
        for (var release = 0; release < Releases && perHole >= BytesPerHole; release++)
        {
            var (held, found, entry) = await ScanHeldAsync();
            Assert.IsGreaterThanOrEqualTo(Holes / 2, found, "the filesystem kept the holes, so the scan finds them");

            for (var attempt = 0; entry.IsAlive && attempt < 50; attempt++)
            {
                await Task.Delay(20);
                _ = Settled();
            }

            var after = Settled();
            Assert.IsFalse(entry.IsAlive, "the measurement needs the entry to be gone");

            var released = (held.Live - after.Live) / (double)found;
            perHole = Math.Min(perHole, released);
            releases.Add(string.Create(CultureInfo.InvariantCulture,
                $"{released:f1} over {found} holes (heap {held.Heap} then {after.Heap} bytes, large objects {held.LargeObjects} then {after.LargeObjects})"));
        }

        Assert.IsLessThan(
            BytesPerHole,
            perHole,
            string.Create(CultureInfo.InvariantCulture,
                $"a scanned entry kept at least {perHole:f1} bytes for each hole of its file, in every release: {string.Join("; ", releases)}"));
    }

    /// <summary>
    /// Scans the folder and reads the heap while the file's entry is held, in a
    /// method of its own, so that once it returns nothing of the caller's
    /// refers to the entry. The holes are counted before the reading, so that
    /// whatever finding them keeps is in it.
    /// </summary>
    private async Task<((long Live, long Heap, long LargeObjects) Held, int Found, WeakReference Entry)> ScanHeldAsync()
    {
        ScanEntry? entry = null;
        await foreach (var scanEvent in _source.ScanAsync(_root, new ScanOptions(), CancellationToken.None))
        {
            if (scanEvent is ScanEvent.Leaf leaf)
            {
                entry = leaf.Entry;
            }
        }

        Assert.IsNotNull(entry);
        var found = 0;
        foreach (var hole in entry.SparseExtents)
        {
            Assert.AreNotEqual(0UL, hole.Length);
            found++;
        }

        await Task.Delay(100);

        var held = Settled();
        GC.KeepAlive(entry);
        return (held, found, new WeakReference(entry));
    }

    private static (long Live, long Heap, long LargeObjects) Settled()
    {
        for (var pass = 0; pass < 2; pass++)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        return (
            info.HeapSizeBytes - info.FragmentedBytes,
            info.HeapSizeBytes,
            info.GenerationInfo[LargeObjectHeap].SizeAfterBytes);
    }
}
