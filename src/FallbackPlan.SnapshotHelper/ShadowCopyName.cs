using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// A shadow copy's own name in the object manager (ADR-0072 Amendment 9):
/// <c>\??\FallbackPlan-ShadowCopy-{id}</c>, a link to its device, so that
/// <c>\\?\FallbackPlan-ShadowCopy-{id}\</c> is the shadow copy's root as a
/// path every file API keeps for a root, as it keeps a volume GUID path.
/// </summary>
/// <remarks>
/// The device's own path as a folder,
/// <c>\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\</c>, is not one: a file
/// API takes <c>\\?\GLOBALROOT\</c> for its root and trims the separator that
/// ends it, and the device with none opens the volume rather than its root
/// folder. The link is made temporary, so it is there only while its handle
/// is open: disposing it removes the name, and so does the end of the process
/// holding it, however it ends, leaving nothing to remove later. Made by the
/// system's account it is in the global namespace, which every account looks
/// in; made by another, in that account's logon session's. What a name and
/// its root are is decided apart from the platform, and tested everywhere.
/// </remarks>
internal sealed partial class ShadowCopyName : IDisposable
{
    private const string Prefix = "FallbackPlan-ShadowCopy-";
    private const string GlobalRoot = @"\\?\GLOBALROOT";
    private const uint SymbolicLinkQuery = 0x0001;
    private const uint CaseInsensitive = 0x40;

    private readonly SafeFileHandle _link;

    private ShadowCopyName(SafeFileHandle link, string root)
    {
        _link = link;
        Root = root;
    }

    /// <summary>The shadow copy's root, through the name.</summary>
    public string Root { get; }

    /// <summary>The name a shadow copy is given.</summary>
    /// <param name="snapshot">The shadow copy's id, as VSS gave it.</param>
    /// <returns>The name, as <c>FallbackPlan-ShadowCopy-6f1d3c2b8a4e4b5d9c7f0e1a2b3c4d5e</c>.</returns>
    public static string NameOf(Guid snapshot) => Prefix + snapshot.ToString("N");

    /// <summary>The root a shadow copy is read at, through its name.</summary>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <returns>The root, ending in a separator.</returns>
    public static string RootOf(Guid snapshot) => @"\\?\" + NameOf(snapshot) + @"\";

    /// <summary>
    /// The device a name links to, as the object manager names it: the device
    /// <c>GetSnapshotProperties</c> names, without <c>\\?\GLOBALROOT</c> before
    /// it or a separator after.
    /// </summary>
    /// <param name="deviceObject">The device, as <c>\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7</c>.</param>
    /// <returns>The device, as <c>\Device\HarddiskVolumeShadowCopy7</c>.</returns>
    /// <exception cref="IOException">The device is not one the object manager names that way.</exception>
    public static string TargetOf(string deviceObject)
    {
        ArgumentNullException.ThrowIfNull(deviceObject);
        var target = deviceObject.StartsWith(GlobalRoot + @"\", StringComparison.OrdinalIgnoreCase)
            ? deviceObject[GlobalRoot.Length..].TrimEnd('\\')
            : string.Empty;
        return target.Length > 0 ? target : throw new IOException(Strings.FormatShadowCopyName_NotADevice(deviceObject));
    }

    /// <summary>Names a shadow copy's device, for as long as the name is held.</summary>
    /// <param name="snapshot">The shadow copy's id.</param>
    /// <param name="deviceObject">Its device, as <c>GetSnapshotProperties</c> names it.</param>
    /// <returns>The name, held.</returns>
    /// <exception cref="IOException">The name could not be made, among other reasons because one is already there.</exception>
    [SupportedOSPlatform("windows")]
    public static unsafe ShadowCopyName Create(Guid snapshot, string deviceObject)
    {
        var target = TargetOf(deviceObject);
        var name = NameOf(snapshot);
        var path = @"\??\" + name;
        fixed (char* pathChars = path)
        fixed (char* targetChars = target)
        {
            var objectName = UnicodeString.Of(pathChars, path.Length);
            var linkTarget = UnicodeString.Of(targetChars, target.Length);
            var attributes = new ObjectAttributes
            {
                Length = sizeof(ObjectAttributes),
                ObjectName = &objectName,
                Attributes = CaseInsensitive,
            };

            var status = NtCreateSymbolicLinkObject(out var handle, SymbolicLinkQuery, &attributes, &linkTarget);
            if (status < 0)
            {
                var error = RtlNtStatusToDosError(status);
                throw new IOException(Strings.FormatShadowCopyName_NotMade(
                    name, target, $"0x{status:X8}", Marshal.GetPInvokeErrorMessage(error)));
            }

            return new ShadowCopyName(new SafeFileHandle(handle, ownsHandle: true), RootOf(snapshot));
        }
    }

    /// <summary>Removes the name. Removing it again does nothing.</summary>
    public void Dispose() => _link.Dispose();

    [LibraryImport("ntdll")]
    private static unsafe partial int NtCreateSymbolicLinkObject(
        out nint linkHandle, uint desiredAccess, ObjectAttributes* objectAttributes, UnicodeString* linkTarget);

    [LibraryImport("ntdll")]
    private static partial int RtlNtStatusToDosError(int status);

    /// <summary><c>UNICODE_STRING</c>: lengths in bytes, and the characters, unterminated.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;

        public static UnicodeString Of(char* characters, int count) => new()
        {
            Length = checked((ushort)(count * sizeof(char))),
            MaximumLength = checked((ushort)(count * sizeof(char))),
            Buffer = characters,
        };
    }

    /// <summary><c>OBJECT_ATTRIBUTES</c>, naming an object by its full path, with the default security.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ObjectAttributes
    {
        public int Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public nint SecurityDescriptor;
        public nint SecurityQualityOfService;
    }
}
