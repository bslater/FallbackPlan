using Bodu;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FallbackPlan.Domain;

/// <summary>
/// The times a restore writes back onto a file it landed or a folder it made
/// (specification 06 §4.1 keys 1 to 3; FR-RST-004).
/// </summary>
/// <remarks>
/// <para>
/// .NET sets modification and access times on every platform, one at a time,
/// and on Linux and macOS each setter first reads what the entry holds so it
/// can pass back the time it leaves alone. There both go in one
/// <c>utimensat</c> instead, told to leave a time not given as it is and not
/// to follow a final link (ADR-0084 Amendment 1). A creation time needs a
/// call of its own. Windows sets one through .NET. macOS
/// sets one through <c>setattrlist</c>, called here because .NET's setter
/// writes the modification time instead whenever a volume keeps no creation
/// times. Linux has no call that sets a creation time, and .NET's setter there
/// writes the modification time as well. Either substitution would silently
/// replace the time a restore had just put back, so a time that cannot be set
/// is answered as not set.
/// </para>
/// <para>
/// Sits beside <see cref="SparseFile"/> for the same reason: the engine's
/// restore and the standalone recovery tool both write restored files, and
/// Domain is the one assembly both may reach.
/// </para>
/// </remarks>
public static partial class FileTimes
{
    /// <summary>The last millisecond a file's time can carry here, at the end of the year 9999.</summary>
    private static readonly ulong LastMillisecond = (ulong)DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    /// <summary>Whether this platform has a call that sets a file's creation time: Windows and macOS do, Linux does not.</summary>
    public static bool CanSetCreationTime { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>
    /// Whether this platform has one call that sets an entry's modification
    /// and access times together, onto the entry itself: Linux and macOS do
    /// in a 64-bit process, the only layout of the time the call takes that
    /// is relied on here.
    /// </summary>
    public static bool CanSetBothTimesAtOnce { get; } =
        (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && Environment.Is64BitProcess;

    /// <summary>
    /// A captured time, in milliseconds since the Unix epoch, as a UTC instant;
    /// or null when there is none, or when it lies beyond the last instant a
    /// file can carry. A manifest is untrusted input, so an impossible time is
    /// nothing to apply rather than an exception.
    /// </summary>
    /// <param name="milliseconds">The captured time.</param>
    public static DateTime? FromUnixMilliseconds(ulong? milliseconds) =>
        milliseconds is { } value && value <= LastMillisecond
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)value).UtcDateTime
            : null;

    /// <summary>Sets the creation time of the file or folder at <paramref name="path"/>.</summary>
    /// <param name="path">The file or folder.</param>
    /// <param name="utc">The time, in UTC.</param>
    /// <returns>
    /// Whether it now carries it. False on Linux, which has no call that sets
    /// one; on a macOS volume that keeps none; and wherever the filesystem
    /// refuses the write.
    /// </returns>
    public static bool TrySetCreationTime(string path, DateTime utc)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(path);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                // Windows opens a folder for its times only when asked to
                // open a folder, so the file's call is refused for one.
                if (Directory.Exists(path))
                {
                    Directory.SetCreationTimeUtc(path, utc);
                }
                else
                {
                    File.SetCreationTimeUtc(path, utc);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return OperatingSystem.IsMacOS() && DarwinCreationTime.Set(path, utc);
    }

    /// <summary>
    /// Sets the modification and access times of the file, folder or link at
    /// <paramref name="path"/> in one call, onto the entry itself and never
    /// through a final link.
    /// </summary>
    /// <param name="path">The entry.</param>
    /// <param name="modifiedUtc">Its modification time, or null to leave it.</param>
    /// <param name="accessedUtc">Its access time, or null to leave it.</param>
    /// <returns>
    /// Whether it now carries them: false where the platform has no such call
    /// (<see cref="CanSetBothTimesAtOnce"/>), and wherever it refuses.
    /// </returns>
    public static bool TrySetTimes(string path, DateTime? modifiedUtc, DateTime? accessedUtc)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(path);

        if (!CanSetBothTimesAtOnce)
        {
            return false;
        }

        // The access time comes first, as the call takes them.
        Span<UnixTime> times = [UnixTime.Of(accessedUtc), UnixTime.Of(modifiedUtc)];
        return OperatingSystem.IsMacOS()
            ? DarwinTimes.Set(DarwinTimes.CurrentDirectory, path, ref times[0], DarwinTimes.NoFollow) == 0
            : LinuxTimes.Set(LinuxTimes.CurrentDirectory, path, ref times[0], LinuxTimes.NoFollow) == 0;
    }

    /// <summary>
    /// One time as <c>utimensat</c> takes it: seconds and nanoseconds since
    /// the Unix epoch, or the platform's marker for a time to leave as it is.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UnixTime
    {
        public long Seconds;
        public long Nanoseconds;

        public static UnixTime Of(DateTime? utc)
        {
            if (utc is not { } instant)
            {
                return new UnixTime { Nanoseconds = OperatingSystem.IsMacOS() ? DarwinTimes.Omit : LinuxTimes.Omit };
            }

            var ticks = instant.Ticks - DateTime.UnixEpoch.Ticks;
            return new UnixTime
            {
                Seconds = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out var remainder) - (remainder < 0 ? 1 : 0),
                Nanoseconds = (remainder < 0 ? remainder + TimeSpan.TicksPerSecond : remainder) * 100,
            };
        }
    }

    private static partial class LinuxTimes
    {
        public const int CurrentDirectory = -100;

        public const int NoFollow = 0x100;

        public const long Omit = (1L << 30) - 2;

        [LibraryImport("libc", EntryPoint = "utimensat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        public static partial int Set(int directory, string path, ref UnixTime times, int flags);
    }

    [SupportedOSPlatform("macos")]
    private static partial class DarwinTimes
    {
        public const int CurrentDirectory = -2;

        public const int NoFollow = 0x0020;

        public const long Omit = -2;

        [LibraryImport("libSystem", EntryPoint = "utimensat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        public static partial int Set(int directory, string path, ref UnixTime times, int flags);
    }

    [SupportedOSPlatform("macos")]
    private static partial class DarwinCreationTime
    {
        private const ushort AttributeBitmapCount = 5;

        private const uint CommonCreationTime = 0x00000200;

        private const uint NoFollow = 0x00000001;

        private static readonly long EpochSeconds = DateTime.UnixEpoch.Ticks / TimeSpan.TicksPerSecond;

        public static bool Set(string path, DateTime utc)
        {
            var list = new AttributeList { BitmapCount = AttributeBitmapCount, CommonAttributes = CommonCreationTime };
            var time = new TimeSpec
            {
                Seconds = (utc.Ticks / TimeSpan.TicksPerSecond) - EpochSeconds,
                Nanoseconds = utc.Ticks % TimeSpan.TicksPerSecond * 100,
            };

            return SetAttributeList(path, ref list, ref time, (nuint)Marshal.SizeOf<TimeSpec>(), NoFollow) == 0;
        }

        // struct attrlist: the bitmap count, a reserved half-word, then one
        // attribute group per kind. Only the common group's creation time is
        // asked for, so the buffer is that one timespec.
        [StructLayout(LayoutKind.Sequential)]
        private struct AttributeList
        {
            public ushort BitmapCount;
            public ushort Reserved;
            public uint CommonAttributes;
            public uint VolumeAttributes;
            public uint DirectoryAttributes;
            public uint FileAttributes;
            public uint ForkAttributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TimeSpec
        {
            public long Seconds;
            public long Nanoseconds;
        }

        [LibraryImport("libSystem", EntryPoint = "setattrlist", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        private static partial int SetAttributeList(
            string path, ref AttributeList list, ref TimeSpec buffer, nuint size, uint options);
    }
}
