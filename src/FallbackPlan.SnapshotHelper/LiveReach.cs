using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// Whether every account may reach a volume's root live, which is what lets
/// the helper show a volume snapshot of it where every account may reach it
/// (ADR-0072 Amendment 4).
/// </summary>
/// <remarks>
/// <para>
/// A volume snapshot keeps every mode, owner and access list beneath the root
/// it copies, the root's own included, so beneath it each account reads what
/// it reads live. What it does not keep is the folders above the root, which
/// may stop an account the root itself admits: a subvolume inside a home
/// folder only its owner may enter. Shown elsewhere, its volume snapshot
/// would be past that folder. So the helper takes one only where every
/// account may pass every folder above the root, and the place it shows it
/// lets every account pass too.
/// </para>
/// <para>
/// The rule is judged from modes, not from any one account's rights: a folder
/// passes everyone where its owner, its group and everyone else may search
/// it, and it carries no access list, which could refuse an account its mode
/// admits: a POSIX one on Linux, an extended one on macOS. That refuses some volumes an account could reach live, and they
/// are read live; it never admits one an account could not.
/// </para>
/// </remarks>
internal static partial class LiveReach
{
    /// <summary>A folder's type bits, in a mode.</summary>
    private const uint TypeMask = 0xF000;

    private const uint Directory = 0x4000;

    /// <summary>Search, for the owner, the group and everyone else.</summary>
    private const uint SearchByEveryClass = 0x49;

    /// <summary>The extended attribute a POSIX access list is kept in.</summary>
    private const string AccessList = "system.posix_acl_access";

    /// <summary>Why not every account may reach <paramref name="root"/> live, or null where every one may.</summary>
    /// <param name="root">A volume's root, a full path with no link in it.</param>
    /// <returns>The reason, naming the first folder above the root that stops one, or null.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string? WhyNot(string root) =>
        OperatingSystem.IsMacOS() ? WhyNot(root, MacFolder)
        : OperatingSystem.IsLinux() ? WhyNot(root, Folder)
        : throw new PlatformNotSupportedException();

    /// <summary>Why not every account may reach <paramref name="root"/> live, judging each folder above it from the top down.</summary>
    /// <param name="root">A volume's root, a full path with no link in it.</param>
    /// <param name="folder">A folder's mode and whether it carries an access list, or null where it cannot be stated.</param>
    /// <returns>The reason, naming the first folder above the root that stops one, or null.</returns>
    internal static string? WhyNot(string root, Func<string, (uint Mode, bool AccessList)?> folder)
    {
        foreach (var above in Above(root))
        {
            if (folder(above) is not { } stated)
            {
                return Strings.FormatLiveReach_Unstated(above, root);
            }

            if (!PassesEveryone(stated.Mode, stated.AccessList))
            {
                return Strings.FormatLiveReach_NotEveryone(above, root);
            }
        }

        return null;
    }

    /// <summary>Whether a folder lets every account pass: its owner, its group and everyone else may search it, and no access list says otherwise.</summary>
    /// <param name="mode">Its mode, its type bits included.</param>
    /// <param name="accessList">Whether it carries an access list.</param>
    /// <returns>Whether every account may pass it.</returns>
    internal static bool PassesEveryone(uint mode, bool accessList) =>
        (mode & TypeMask) == Directory && (mode & SearchByEveryClass) == SearchByEveryClass && !accessList;

    /// <summary>Every folder above a path, from the top down.</summary>
    private static IEnumerable<string> Above(string path)
    {
        if (path == "/")
        {
            yield break;
        }

        yield return "/";
        for (var slash = path.IndexOf('/', 1); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            yield return path[..slash];
        }
    }

    [SupportedOSPlatform("linux")]
    private static (uint Mode, bool AccessList)? Folder(string path)
    {
        if (!LocalFileSystemSource.TryStat(path, out var stat))
        {
            return null;
        }

        // An attribute the file system does not keep, or that is absent, is
        // no access list; any other answer is one the helper cannot judge.
        var size = NativeGetXattr(path, AccessList, 0, 0);
        var error = size < 0 ? Marshal.GetLastPInvokeError() : 0;
        return size >= 0 || error is NoData or NotSupported ? (stat.Mode, size >= 0) : null;
    }

    [SupportedOSPlatform("macos")]
    private static (uint Mode, bool AccessList)? MacFolder(string path)
    {
        if (!LocalFileSystemSource.TryStat(path, out var stat))
        {
            return null;
        }

        // macOS keeps an extended access list, and answers no entry where a
        // folder carries none; any other answer is one the helper cannot judge.
        var list = NativeGetExtendedAccessList(path, ExtendedAccessList);
        if (list != 0)
        {
            _ = NativeFreeAccessList(list);
            return (stat.Mode, true);
        }

        return Marshal.GetLastPInvokeError() == NoEntry ? (stat.Mode, false) : null;
    }

    /// <summary>macOS's <c>ACL_TYPE_EXTENDED</c>, the one kind of access list it keeps.</summary>
    private const int ExtendedAccessList = 0x100;

    private const int NoEntry = 2;

    private const int NoData = 61;

    private const int NotSupported = 95;

    [LibraryImport("libc", EntryPoint = "lgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint NativeGetXattr(string path, string name, nint value, nuint size);

    [LibraryImport("libSystem", EntryPoint = "acl_get_link_np", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint NativeGetExtendedAccessList(string path, int type);

    [LibraryImport("libSystem", EntryPoint = "acl_free")]
    private static partial int NativeFreeAccessList(nint list);
}
