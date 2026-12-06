using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Domain;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// Hole enumeration (architecture 06 §1: record sparse extents as logical
/// zero extents, never read zeroes). POSIX via <c>lseek</c> with
/// <c>SEEK_DATA</c>/<c>SEEK_HOLE</c> — whose values are swapped between
/// Linux and Darwin, pinned per platform here. Windows via
/// <c>FSCTL_QUERY_ALLOCATED_RANGES</c>, whose gaps are the holes (ADR-0079
/// Amendment 1). Degrades to "no holes" on any failure, and to no further
/// holes on a failure part way: sparse detection is an optimisation, never a
/// correctness input, because what it does not call a hole is read as data,
/// and restore materialises whatever the manifest says.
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
        if (length == 0)
        {
            yield break;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var unallocated in WindowsHoles.Find(path, length))
            {
                yield return unallocated;
            }

            yield break;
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

    /// <summary>
    /// Whether NTFS's allocated ranges may be read as a file's holes: only for
    /// a file marked sparse that is no reparse point and whose content is on
    /// this device (ADR-0079 Amendment 1). A deduplicated file, one the
    /// overlay filter compresses and a cloud provider's placeholder are each
    /// sparse with their data kept elsewhere, so what NTFS has not allocated
    /// in them is not zeroes.
    /// </summary>
    /// <param name="attributes">The file's Windows attribute bits, as its open handle reports them.</param>
    internal static bool AsksNtfsForHoles(FileAttributes attributes) =>
        (attributes & FileAttributes.SparseFile) != 0
        && (attributes & FileAttributes.ReparsePoint) == 0
        && !MetadataRules.IsOnlineOnly((uint)attributes);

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

    /// <summary>
    /// A file's holes as NTFS reports them: the ranges between those it has
    /// allocated, asked only of a file <see cref="AsksNtfsForHoles"/> allows.
    /// NTFS allocates a sparse file in units of
    /// 16 clusters, 64 KiB at 4 KiB clusters, so a hole begins and ends on
    /// one, and a range a writer skipped within a unit it wrote to reads as
    /// data.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static partial class WindowsHoles
    {
        private const uint FsctlQueryAllocatedRanges = 0x000940CF;

        private const int ErrorMoreData = 234;

        /// <summary>
        /// The most ranges one answer carries. A file with more is asked again
        /// from the end of the last, so finding its holes holds one answer at
        /// a time, however many it has.
        /// </summary>
        private const int RangesPerAnswer = 64;

        public static IEnumerable<SparseExtent> Find(string path, long length)
        {
            using var handle = TryOpenHandle(path);
            if (handle is null || AttributesOf(handle) is not { } attributes || !AsksNtfsForHoles(attributes))
            {
                yield break;
            }

            var ranges = new AllocatedRange[RangesPerAnswer];
            long position = 0;
            while (position < length)
            {
                var (count, complete) = Ask(handle, position, length, ranges);
                if (count < 0 || (count == 0 && !complete))
                {
                    yield break;
                }

                for (var index = 0; index < count; index++)
                {
                    var start = ranges[index].Offset;
                    if (start > position)
                    {
                        yield return new SparseExtent((ulong)position, (ulong)(Math.Min(start, length) - position));
                    }

                    position = Math.Max(position, start + ranges[index].Length);
                    if (position >= length)
                    {
                        yield break;
                    }
                }

                if (complete)
                {
                    yield return new SparseExtent((ulong)position, (ulong)(length - position));
                    yield break;
                }
            }
        }

        /// <summary>
        /// One answer: how many ranges from <paramref name="position"/> to
        /// <paramref name="length"/> it carried, and whether they were all
        /// of them. A count below zero is a query that failed.
        /// </summary>
        private static unsafe (int Count, bool Complete) Ask(
            SafeFileHandle handle, long position, long length, AllocatedRange[] ranges)
        {
            var query = new AllocatedRange { Offset = position, Length = length - position };
            fixed (AllocatedRange* answer = ranges)
            {
                var whole = DeviceIoControl(
                    handle, FsctlQueryAllocatedRanges, &query, (uint)sizeof(AllocatedRange),
                    answer, (uint)(sizeof(AllocatedRange) * ranges.Length), out var returned, 0);
                if (!whole && Marshal.GetLastPInvokeError() != ErrorMoreData)
                {
                    return (-1, false);
                }

                return ((int)(returned / (uint)sizeof(AllocatedRange)), whole);
            }
        }

        private static FileAttributes? AttributesOf(SafeFileHandle handle)
        {
            try
            {
                return File.GetAttributes(handle);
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

        // A synchronous handle, because the query is a synchronous ioctl: an
        // overlapped handle's completion would go to the thread pool's port.
        private static SafeFileHandle? TryOpenHandle(string path)
        {
            try
            {
                return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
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

        [LibraryImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static unsafe partial bool DeviceIoControl(
            SafeFileHandle device, uint ioControlCode, void* inBuffer, uint inBufferSize,
            void* outBuffer, uint outBufferSize, out uint bytesReturned, nint overlapped);

        /// <summary>FILE_ALLOCATED_RANGE_BUFFER: the query's range and each answer's.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct AllocatedRange
        {
            public long Offset;
            public long Length;
        }
    }
}
