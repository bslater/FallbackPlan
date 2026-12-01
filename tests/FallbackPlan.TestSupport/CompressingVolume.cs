using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FallbackPlan.TestSupport;

/// <summary>
/// New directories on a volume that keeps a file's NTFS compression, for a
/// test whose premise is a volume that does.
/// </summary>
/// <remarks>
/// <para>
/// Every test writes under the temp directory, and on Windows the volume
/// that is on need not keep compression: ReFS keeps none, and some CI
/// runners keep their temp directory on a ReFS disk. A compression case
/// written there meets the volume's refusal instead of what it set out to
/// show. The profile's own temp directory, on the system drive, is tried
/// next. A machine where neither keeps compression fails the case, naming
/// each volume's file system: its premise is not met, which is neither a
/// pass nor a skip.
/// </para>
/// <para>
/// Elsewhere no volume keeps a Windows file's compression and no case asks
/// one to, so the directory is under the temp directory.
/// </para>
/// </remarks>
public static partial class CompressingVolume
{
    // FILE_FILE_COMPRESSION, among the flags GetVolumeInformationW reports.
    private const uint KeepsCompression = 0x10;
    private const int PathCapacity = 512;

    /// <summary>
    /// Creates a new, empty directory under <paramref name="name"/>, on a
    /// volume that keeps compression where this platform has one.
    /// </summary>
    /// <param name="name">The folder, below the temp directory chosen, that a suite's directories go in.</param>
    /// <returns>The new directory's full path.</returns>
    public static string NewDirectory(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        var under = OperatingSystem.IsWindows() ? CompressingTemp() : Path.GetTempPath();
        return Directory.CreateDirectory(Path.Combine(under, name, Guid.NewGuid().ToString("n"))).FullName;
    }

    [SupportedOSPlatform("windows")]
    private static string CompressingTemp()
    {
        string[] candidates =
        [
            Path.GetTempPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"),
        ];
        var refused = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!Directory.Exists(candidate))
            {
                refused.Add($"{candidate} (absent)");
                continue;
            }

            var (fileSystem, flags) = VolumeOf(candidate);
            if ((flags & KeepsCompression) != 0)
            {
                return candidate;
            }

            refused.Add($"{candidate} ({fileSystem})");
        }

        throw new InvalidOperationException(
            $"No temp directory here is on a volume that keeps compression: {string.Join(", ", refused)}.");
    }

    [SupportedOSPlatform("windows")]
    private static unsafe (string FileSystem, uint Flags) VolumeOf(string directory)
    {
        var volume = stackalloc char[PathCapacity];
        if (!GetVolumePathName(directory, volume, PathCapacity))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"GetVolumePathNameW({directory}) failed.");
        }

        var root = new string(volume);
        var fileSystem = stackalloc char[PathCapacity];
        if (!GetVolumeInformation(root, null, 0, out _, out _, out var flags, fileSystem, PathCapacity))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"GetVolumeInformationW({root}) failed.");
        }

        return (new string(fileSystem), flags);
    }

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static unsafe partial bool GetVolumePathName(string fileName, char* volumePathName, uint bufferLength);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [SupportedOSPlatform("windows")]
    private static unsafe partial bool GetVolumeInformation(
        string rootPathName, char* volumeName, uint volumeNameSize, out uint volumeSerialNumber,
        out uint maximumComponentLength, out uint fileSystemFlags, char* fileSystemName, uint fileSystemNameSize);
}
