using System.Runtime.InteropServices;

namespace FallbackPlan.TestSupport;

/// <summary>
/// Who this process is on a POSIX host: its effective user and group, and
/// every group it belongs to. The oracle a restore's sense of its own
/// account is checked against, and how a test finds a group the account may
/// give a file to.
/// </summary>
public static unsafe partial class PosixAccount
{
    /// <summary>The effective user id.</summary>
    public static uint UserId => GetEffectiveUserId();

    /// <summary>The effective group id, which a new file takes on Linux.</summary>
    public static uint GroupId => GetEffectiveGroupId();

    /// <summary>Every group the process is in: its supplementary groups and its effective group.</summary>
    public static IReadOnlySet<uint> Groups
    {
        get
        {
            var count = GetGroups(0, null);
            if (count < 0)
            {
                throw new IOException($"getgroups failed with errno {Marshal.GetLastPInvokeError()}.");
            }

            var groups = new uint[count];
            fixed (uint* list = groups)
            {
                count = GetGroups(groups.Length, list);
            }

            if (count < 0)
            {
                throw new IOException($"getgroups failed with errno {Marshal.GetLastPInvokeError()}.");
            }

            return new HashSet<uint>(groups.Take(count)) { GroupId };
        }
    }

    /// <summary>The name <c>getpwuid</c> gives <paramref name="uid"/>, or null where it gives none.</summary>
    /// <param name="uid">The account's number.</param>
    public static string? UserName(uint uid) => FirstField(GetPasswordEntry(uid));

    /// <summary>The name <c>getgrgid</c> gives <paramref name="gid"/>, or null where it gives none.</summary>
    /// <param name="gid">The group's number.</param>
    public static string? GroupName(uint gid) => FirstField(GetGroupEntry(gid));

    /// <summary>
    /// The accounts <c>/etc/passwd</c> lists whose number <c>getpwuid</c>
    /// names as the file does, by number, each number once: accounts this
    /// machine has by name, which a test may grant an ACL entry to and a
    /// restore find again by that name. Empty where the file is not there.
    /// </summary>
    public static IReadOnlyList<(string Name, uint Id)> NamedUsers() => Named("/etc/passwd", UserName);

    /// <summary>The groups <c>/etc/group</c> lists whose number <c>getgrgid</c> names as the file does, by number, each number once.</summary>
    public static IReadOnlyList<(string Name, uint Id)> NamedGroups() => Named("/etc/group", GroupName);

    // Each line is name:password:number:…, and a number the system names
    // otherwise, as a directory service may, is left out.
    private static List<(string Name, uint Id)> Named(string database, Func<uint, string?> nameOf)
    {
        var named = new SortedDictionary<uint, string>();
        if (File.Exists(database))
        {
            foreach (var fields in File.ReadLines(database).Select(line => line.Split(':')))
            {
                if (fields.Length >= 3
                    && uint.TryParse(fields[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
                    && !named.ContainsKey(id)
                    && string.Equals(nameOf(id), fields[0], StringComparison.Ordinal))
                {
                    named[id] = fields[0];
                }
            }
        }

        return [.. named.Select(entry => (entry.Value, entry.Key))];
    }

    // Both entries begin with a pointer to the name.
    private static string? FirstField(nint entry) =>
        entry == 0 ? null : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(entry));

    [LibraryImport("libc", EntryPoint = "getpwuid")]
    private static partial nint GetPasswordEntry(uint uid);

    [LibraryImport("libc", EntryPoint = "getgrgid")]
    private static partial nint GetGroupEntry(uint gid);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();

    [LibraryImport("libc", EntryPoint = "getegid")]
    private static partial uint GetEffectiveGroupId();

    [LibraryImport("libc", EntryPoint = "getgroups", SetLastError = true)]
    private static partial int GetGroups(int size, uint* list);
}
