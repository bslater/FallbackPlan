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

    [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeFifo(string path, uint mode);
}
