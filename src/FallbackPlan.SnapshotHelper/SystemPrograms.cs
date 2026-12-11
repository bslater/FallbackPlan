using System.Runtime.Versioning;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// Finds a program the helper runs as root on Linux where the system keeps
/// it (ADR-0072 Amendment 18): in <see cref="Places"/>, in order, the first
/// that is a regular file root owns and only root may write, reached through
/// folders root owns and only root may write. Every link on the way is
/// followed, and the folder each sits in is held to the same rule, since
/// whoever may write that folder may point the link at another of root's
/// programs.
/// </summary>
/// <remarks>
/// The program is run by the path it was found at, not where its links end:
/// a program that serves several names reads which it is from the name it is
/// run by. <c>mkfs.ext4</c> is <c>mke2fs</c>, which run as itself makes ext2,
/// and a busybox system's <c>mount</c> is busybox. No account but root may
/// change a link the walk judged, so none can point it elsewhere before the
/// run.
/// </remarks>
/// <param name="places">The folders looked in, in order.</param>
/// <param name="stat">What a path is, its links not followed; null where nothing is there.</param>
/// <param name="linkOf">Where a link points, as it is written.</param>
[UnsupportedOSPlatform("windows")]
internal sealed class SystemPrograms(
    IReadOnlyList<string> places, Func<string, StatResult?> stat, Func<string, string?> linkOf)
{
    /// <summary>The most links one path is followed through, as the kernel's own limit.</summary>
    internal const int MaxLinks = 40;

    // Group or others write.
    private const uint OthersWrite = 0x12;

    /// <summary>The system's own folders of programs, those a merged system links included.</summary>
    public static IReadOnlyList<string> Places { get; } = ["/usr/sbin", "/sbin", "/usr/bin", "/bin"];

    /// <summary>The finder over this machine's files.</summary>
    public static SystemPrograms Standard { get; } = new(
        Places,
        path => LocalFileSystemSource.TryStat(path, out var found) ? found : null,
        path => new FileInfo(path).LinkTarget);

    /// <summary>What a path is, as this finder reads it.</summary>
    public Func<string, StatResult?> Stat => stat;

    /// <summary>Where a link points, as this finder reads it.</summary>
    public Func<string, string?> LinkOf => linkOf;

    /// <summary>The program of this name the helper may run.</summary>
    /// <param name="name">A bare name, no folder in it.</param>
    /// <returns>The path it was found at: a place and the name.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a bare name.</exception>
    /// <exception cref="IOException">None of the places holds one the helper may run; the message says why of each.</exception>
    public string Find(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('/', StringComparison.Ordinal) || name is "." or "..")
        {
            throw new ArgumentException(Strings.FormatSystemPrograms_NotAName(name), nameof(name));
        }

        var passedOver = new List<string>(places.Count);
        foreach (var place in places)
        {
            var program = $"{place.TrimEnd('/')}/{name}";
            if (Refusal(program) is not { } refusal)
            {
                return program;
            }

            passedOver.Add(refusal);
        }

        throw new IOException(Strings.FormatSystemPrograms_NoneFound(name, string.Join("; ", passedOver)));
    }

    /// <summary>Why <paramref name="path"/> is not a program the helper may run; null where it is.</summary>
    private string? Refusal(string path)
    {
        if (Held("/", folder: true) is { } top)
        {
            return top;
        }

        var pending = new Stack<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var resolved = "/";
        var links = 0;
        while (pending.TryPop(out var part))
        {
            if (part is ".")
            {
                continue;
            }

            if (part is "..")
            {
                resolved = ParentOf(resolved);
                continue;
            }

            var next = resolved == "/" ? "/" + part : resolved + "/" + part;
            if (stat(next) is not { } entry)
            {
                return Strings.FormatSystemPrograms_Absent(next);
            }

            if (entry.IsSymlink)
            {
                if (++links > MaxLinks || linkOf(next) is not { Length: > 0 } target)
                {
                    return Strings.FormatSystemPrograms_Links(path, MaxLinks);
                }

                if (target.StartsWith('/'))
                {
                    resolved = "/";
                }

                foreach (var piece in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
                {
                    pending.Push(piece);
                }

                continue;
            }

            if (Held(next, folder: pending.Count > 0, entry) is { } refusal)
            {
                return refusal;
            }

            resolved = next;
        }

        return null;
    }

    /// <summary>The folder holding a POSIX path, by its slashes whatever platform reads it; <c>/</c> for <c>/</c>.</summary>
    internal static string ParentOf(string path)
    {
        var last = path.LastIndexOf('/');
        return last <= 0 ? "/" : path[..last];
    }

    private string? Held(string path, bool folder, StatResult? known = null)
    {
        if ((known ?? stat(path)) is not { } entry)
        {
            return Strings.FormatSystemPrograms_Absent(path);
        }

        if (folder ? !entry.IsDirectory : !entry.IsRegularFile)
        {
            return folder ? Strings.FormatSystemPrograms_NotAFolder(path) : Strings.FormatSystemPrograms_NotAFile(path);
        }

        if (entry.Uid != 0)
        {
            return Strings.FormatSystemPrograms_NotRoots(path);
        }

        return (entry.PermissionBits & OthersWrite) != 0 ? Strings.FormatSystemPrograms_OthersWrite(path) : null;
    }
}
