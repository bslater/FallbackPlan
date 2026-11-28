using System.Runtime.InteropServices;
using FallbackPlan.Domain;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// Hole enumeration (architecture 06 §1: record sparse extents as logical
/// zero extents, never read zeroes). POSIX via <c>lseek</c> with
/// <c>SEEK_DATA</c>/<c>SEEK_HOLE</c> — whose values are swapped between
/// Linux and Darwin, pinned per platform here. Degrades to "no holes" on
/// any failure: sparse detection is an optimisation, never a correctness
/// input, because restore materialises whatever the manifest says.
/// </summary>
internal static partial class SparseProbe
{
    [LibraryImport("libc", EntryPoint = "lseek", SetLastError = true)]
    private static partial long NativeSeek(SafeFileHandle fd, long offset, int whence);

    private static (int Data, int Hole) Whence =>
        OperatingSystem.IsMacOS() ? (4, 3) : (3, 4);

    /// <summary>
    /// The file's holes as sparse extents, found in it as they are
    /// enumerated, from its start each time, rather than held (ADR-0201
    /// Amendment 6). None when the file is dense, the filesystem does not
    /// report holes, or this platform's probe is unavailable.
    /// </summary>
    public static IEnumerable<SparseExtent> FindHoles(string path, long length)
    {
        if (length == 0 || OperatingSystem.IsWindows())
        {
            yield break; // NTFS sparse ranges are a later refinement; dense capture stays correct.
        }

        using var stream = TryOpen(path);
        if (stream is null)
        {
            yield break;
        }

        var (data, hole) = Whence;
        long position = 0;

        while (position < length)
        {
            var holeStart = NativeSeek(stream.SafeFileHandle, position, hole);
            if (holeStart < 0 || holeStart >= length)
            {
                yield break; // no further holes (or unsupported: lseek fails with ENXIO/EINVAL)
            }

            var dataStart = NativeSeek(stream.SafeFileHandle, holeStart, data);
            var holeEnd = dataStart < 0 ? length : Math.Min(dataStart, length);
            if (holeEnd > holeStart)
            {
                yield return new SparseExtent((ulong)holeStart, (ulong)(holeEnd - holeStart));
            }

            position = Math.Max(holeEnd, holeStart + 1);
        }

        // Every filesystem reports one implicit "hole" at EOF; a real hole
        // list never includes it, and SEEK_HOLE at EOF was already excluded
        // by the length guard above.
    }

    private static FileStream? TryOpen(string path)
    {
        try
        {
            return File.Open(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
            });
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
