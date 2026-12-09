using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// What a folder's tree says the accounts and groups its access lists name
/// by number were called on the machine that captured them (specification
/// 06 §5.1;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3), as a restore that translates a Linux ACL or a Windows security
/// descriptor reads them: the names its chain gives, merged, or why it gives
/// none a restore may use.
/// </summary>
/// <remarks>
/// A tree written before format 11 names nobody, and so does one a folder
/// taken unwalked keeps from then; an access list its entries carry is held
/// back as it was before any tree named anyone. A Linux account or group is
/// looked up by its kind and number, and a Windows one by its SID, which
/// names an account and a group alike.
/// </remarks>
public sealed class FolderAccountNames
{
    private readonly Dictionary<(AccountNameKind Kind, uint Number), string> _names;
    private readonly Dictionary<string, (AccountNameKind Kind, string Name)> _sids;

    private FolderAccountNames(
        Dictionary<(AccountNameKind Kind, uint Number), string> names,
        Dictionary<string, (AccountNameKind Kind, string Name)> sids,
        string? unreadable)
    {
        _names = names;
        _sids = sids;
        Unreadable = unreadable;
    }

    /// <summary>A tree that names nobody.</summary>
    public static FolderAccountNames None { get; } = new([], new(StringComparer.Ordinal), unreadable: null);

    /// <summary>
    /// Why the folder's names could not be used: its tree would not read, or
    /// its chain gives one account two names, which is damage (specification
    /// 06 §9). Null where they were read.
    /// </summary>
    public string? Unreadable { get; }

    /// <summary>Whether the tree names any Linux account or group.</summary>
    public bool NamesAny => _names.Count > 0;

    /// <summary>Whether the tree names any Windows account or group.</summary>
    public bool NamesAnyWindowsAccount => _sids.Count > 0;

    /// <summary>
    /// The names a chain gives, as <c>TreeChain.AccountNamesOf</c> merges
    /// them: each account once, with the one name every manifest gives it.
    /// </summary>
    /// <param name="names">The chain's names.</param>
    public static FolderAccountNames Of(IEnumerable<AccountName> names)
    {
        ThrowHelper.ThrowIfNull(names);

        var linux = new Dictionary<(AccountNameKind Kind, uint Number), string>();
        var windows = new Dictionary<string, (AccountNameKind Kind, string Name)>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (name.IsLinux)
            {
                linux[(name.Kind, name.Number)] = name.Name;
            }
            else if (AccountName.IsNameableSid(name.Sid.Span))
            {
                windows[WindowsSecurityDescriptor.SidText(name.Sid.Span)] = (name.Kind, name.Name);
            }
        }

        return linux.Count == 0 && windows.Count == 0 ? None : new FolderAccountNames(linux, windows, unreadable: null);
    }

    /// <summary>A folder whose names could not be used, and why.</summary>
    /// <param name="why">Why, as a clause the receipt can follow on with: "its tree would not read".</param>
    public static FolderAccountNames Unread(string why)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(why);
        return new FolderAccountNames([], new(StringComparer.Ordinal), why);
    }

    /// <summary>The name the capturing machine gave a Linux account or group, or null where the tree gives it none.</summary>
    /// <param name="kind"><see cref="AccountNameKind.LinuxAccount"/> or <see cref="AccountNameKind.LinuxGroup"/>.</param>
    /// <param name="number">Its uid or gid there.</param>
    public string? NameOf(AccountNameKind kind, uint number) => _names.GetValueOrDefault((kind, number));

    /// <summary>
    /// What the capturing machine called a Windows account or group, and
    /// which of key 6's sorts it was, or null where the tree gives it no name.
    /// </summary>
    /// <param name="sid">Its SID, in its string form, as a descriptor names it (<see cref="WindowsSecurityDescriptor.Accounts"/>).</param>
    public (AccountNameKind Kind, string Name)? NameOf(string sid)
    {
        ThrowHelper.ThrowIfNull(sid);
        return _sids.TryGetValue(sid, out var named) ? named : null;
    }
}
