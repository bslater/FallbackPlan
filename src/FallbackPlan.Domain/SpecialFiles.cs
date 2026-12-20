using Bodu;
using System.Globalization;
using System.Runtime.InteropServices;
using FallbackPlan.Domain.Resources;

namespace FallbackPlan.Domain;

/// <summary>
/// The special files a snapshot records (ADR-0026 §4): which kind a capture
/// named, and the call that makes a FIFO again where the platform has one.
/// </summary>
/// <remarks>
/// <para>
/// Only a FIFO is made. A socket is a node with no listener behind it, and a
/// device needs a privilege a restore does not ask for, so both stay
/// recorded (ADR-0026 §4, amended 2026-12).
/// </para>
/// <para>
/// Nothing here, or in what a restore does to a FIFO afterwards, opens it:
/// an open for reading waits for a writer, and one for writing for a
/// reader.
/// </para>
/// <para>
/// Sits beside <see cref="FileOwnership"/> for the reason it gives: Domain
/// is the one assembly the engine's restore and the recovery tool may both
/// reach.
/// </para>
/// </remarks>
public static partial class SpecialFiles
{
    /// <summary>The capture diagnostic that names a FIFO (ADR-0026 §2).</summary>
    public const string FifoDiagnostic = "special-kind: fifo";

    /// <summary>
    /// The mode a FIFO is made with: its owner's alone, until the mode it was
    /// captured with is given to it.
    /// </summary>
    private const uint OwnerOnly = 0x180; // 0600

    /// <summary>Whether this platform makes a FIFO: Linux and macOS do, Windows has none.</summary>
    public static bool CanMakeFifos { get; } = !OperatingSystem.IsWindows();

    /// <summary>Whether a special file's capture named it a FIFO.</summary>
    /// <param name="diagnostics">The capture diagnostics its manifest carries.</param>
    /// <returns>True for a FIFO.</returns>
    public static bool IsFifo(IReadOnlyList<string> diagnostics)
    {
        ThrowHelper.ThrowIfNull(diagnostics);
        return diagnostics.Contains(FifoDiagnostic, StringComparer.Ordinal);
    }

    /// <summary>Makes a FIFO at <paramref name="path"/>, where nothing stands.</summary>
    /// <param name="path">Where to make it.</param>
    /// <returns>Null once it is made; otherwise why it was not.</returns>
    public static string? TryMakeFifo(string path)
    {
        ThrowHelper.ThrowIfNullOrEmpty(path);
        if (!CanMakeFifos)
        {
            return Strings.SpecialFiles_NotOnThisPlatform;
        }

        return MakeFifo(path, OwnerOnly) == 0
            ? null
            : Strings.FormatTarget_RefusedWithError(Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Whether a FIFO stands at <paramref name="path"/>, read without opening
    /// it and without following a link at its last name.
    /// </summary>
    /// <param name="path">Where to look.</param>
    /// <returns>True only for a FIFO; false for anything else, for nothing, and on a platform that makes none.</returns>
    public static bool IsFifoAt(string path)
    {
        ThrowHelper.ThrowIfNullOrEmpty(path);
        return ModeAt(path) is { } mode && (mode & TypeMask) == FifoType;
    }

    // The type bits of a mode, and a FIFO's: alike on Linux and macOS.
    private const ushort TypeMask = 0xF000;
    private const ushort FifoType = 0x1000;

    // statx's layout is the kernel's, alike on every architecture; its mode is
    // at byte 28 of 256. Darwin's 64-bit-inode stat keeps its mode at byte 4
    // of 144, under lstat$INODE64 on x64 and plain lstat on arm64.
    private const int AtFdcwd = -100;
    private const int AtSymlinkNofollow = 0x100;
    private const uint StatxType = 0x1;

    private static ushort? ModeAt(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            return LinuxStatx(AtFdcwd, path, AtSymlinkNofollow, StatxType, out var statx) == 0 ? statx.Mode : null;
        }

        if (OperatingSystem.IsMacOS())
        {
            var stat = default(DarwinStat);
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? DarwinLstatX64(path, out stat)
                : DarwinLstat(path, out stat);
            return result == 0 ? stat.Mode : null;
        }

        return null;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(28)]
        public ushort Mode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(4)]
        public ushort Mode;
    }

    [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeFifo(string path, uint mode);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxStatx(int directory, string path, int flags, uint mask, out Statx buffer);

    [LibraryImport("libSystem", EntryPoint = "lstat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DarwinLstatX64(string path, out DarwinStat buffer);

    [LibraryImport("libSystem", EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DarwinLstat(string path, out DarwinStat buffer);
}
