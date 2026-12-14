using System.Runtime.Versioning;
using System.Security.Cryptography;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// A file the walk reads is opened without a buffer of the stream's own
/// ([ADR-0229](../../docs/adr/0229-small-files-are-archived-several-at-a-time.md)
/// Amendment 3). Every reader reads it into a buffer of its own, so a buffer
/// of the stream's would only be a second copy, and a stream that keeps one
/// makes it for the first read shorter than itself: the read past a small
/// file's end that tells a file in flight it did not grow. So that read,
/// after the whole file, allocates nothing, whether the file is opened through
/// the walk's descriptor or by its name, and so does an alternate data stream's
/// on Windows. NFR-PERF-001 (what reading a file holds is bounded by the
/// reader's buffers).
/// </summary>
[TestClass]
public sealed class OpenedFileBufferTests : IDisposable
{
    private const int FileBytes = 8_000;

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-opened-file-tests", Guid.NewGuid().ToString("n"));

    private readonly LocalFileSystemSource _source = new();

    public OpenedFileBufferTests() => Directory.CreateDirectory(_root);

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "only a POSIX walk holds a descriptor for the file it names")]
    [PlatformTrait(TestPlatforms.Posix)]
    public async Task AFileOpenedThroughTheWalksDescriptor_KeepsNoBufferOfItsOwn()
    {
        var content = RandomNumberGenerator.GetBytes(FileBytes);
        await File.WriteAllBytesAsync(Path.Combine(_root, "small.bin"), content);

        var entry = await DetachedLeafAsync("small.bin");
        Assert.IsNotNull(entry.ContentHandle, "the walk lent the entry a descriptor of its own");
        try
        {
            AssertTheReadPastItsEndAllocatesNothing(_source.OpenRead(entry), content);
        }
        finally
        {
            entry.ContentHandle?.Dispose();
        }
    }

    [TestMethod]
    public async Task AFileOpenedByItsName_KeepsNoBufferOfItsOwn()
    {
        var content = RandomNumberGenerator.GetBytes(FileBytes);
        await File.WriteAllBytesAsync(Path.Combine(_root, "small.bin"), content);

        var entry = await DetachedLeafAsync("small.bin");
        entry.ContentHandle?.Dispose();
        AssertTheReadPastItsEndAllocatesNothing(_source.OpenRead(entry with { ContentHandle = null }), content);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only an NTFS file carries an alternate data stream")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public async Task AnAlternateStreamOpened_KeepsNoBufferOfItsOwn()
    {
        var content = RandomNumberGenerator.GetBytes(FileBytes);
        var path = Path.Combine(_root, "small.bin");
        await File.WriteAllBytesAsync(path, []);
        await File.WriteAllBytesAsync(path + ":extra", content);

        var entry = await DetachedLeafAsync("small.bin");
        entry.ContentHandle?.Dispose();
        AssertTheReadPastItsEndAllocatesNothing(_source.OpenAlternateStream(entry, "extra"), content);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static void AssertTheReadPastItsEndAllocatesNothing(Stream opened, byte[] content)
    {
        using var stream = opened;

        // As a file in flight reads: the whole file into a buffer of the
        // reader's, then one byte past it to learn the file did not grow.
        var whole = new byte[FileBytes];
        Span<byte> beyond = stackalloc byte[1];
        var before = GC.GetAllocatedBytesForCurrentThread();
        var filled = 0;
        int read;
        while (filled < whole.Length && (read = stream.Read(whole.AsSpan(filled))) > 0)
        {
            filled += read;
        }

        var past = stream.Read(beyond);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(FileBytes, filled);
        CollectionAssert.AreEqual(content, whole);
        Assert.AreEqual(0, past);
        Assert.IsLessThan(512L, allocated, $"reading the file and past its end allocated {allocated} bytes");
    }

    private async Task<ScanEntry> DetachedLeafAsync(string relativePath)
    {
        await foreach (var scanEvent in _source.ScanAsync(_root, new ScanOptions(), CancellationToken.None))
        {
            if (scanEvent is ScanEvent.Leaf leaf && leaf.Entry.RelativePath == relativePath)
            {
                return _source.Detach(leaf.Entry);
            }
        }

        throw new InvalidOperationException($"The scan never reached '{relativePath}'.");
    }
}
