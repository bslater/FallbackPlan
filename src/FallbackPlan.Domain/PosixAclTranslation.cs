using System.Buffers.Binary;
using System.Globalization;
using Bodu;
using FallbackPlan.Domain.Resources;

namespace FallbackPlan.Domain;

/// <summary>Why a Linux POSIX ACL that names accounts by number is held back rather than translated (ADR-0234 §3).</summary>
public enum AclNotTranslated
{
    /// <summary>Its folder's tree names nobody, as one written before format 11 does.</summary>
    NoNames,

    /// <summary>Its folder's names could not be used: the tree would not read, or gives one account two names.</summary>
    NamesUnread,

    /// <summary>Its value does not parse as an ACL, so nothing vouches for what it would grant.</summary>
    Unparsed,

    /// <summary>Its folder gives one of its numbers no name.</summary>
    Unnamed,

    /// <summary>A name its folder gives does not resolve on the target.</summary>
    Unresolved,

    /// <summary>Two of its names resolve to one number on the target.</summary>
    Shared,
}

/// <summary>
/// A Linux POSIX ACL translated by its folder's names (<see cref="Value"/>),
/// or why it is held back (<see cref="NotTranslated"/>), with the accounts
/// that reason names and the words a receipt gives it.
/// </summary>
public sealed record AclTranslation
{
    private AclTranslation(byte[]? value, AclNotTranslated? notTranslated, IReadOnlyList<string> accounts, string? why)
    {
        Value = value;
        NotTranslated = notTranslated;
        Accounts = accounts;
        Why = why;
    }

    /// <summary>The ACL to write, each named entry's number the one its name has on the target; null where it is held back.</summary>
    public byte[]? Value { get; }

    /// <summary>Why it is held back; null where it is translated.</summary>
    public AclNotTranslated? NotTranslated { get; }

    /// <summary>
    /// The accounts and groups the reason names, each as "account 54321" or
    /// "group staff": the numbers the folder does not name, the names the
    /// target does not have, or the names that are one account there. Empty
    /// for any other reason.
    /// </summary>
    public IReadOnlyList<string> Accounts { get; }

    /// <summary>Why it is held back, as a receipt says it; null where it is translated.</summary>
    public string? Why { get; }

    internal static AclTranslation Translated(byte[] value) => new(value, null, [], null);

    internal static AclTranslation HeldBack(AclNotTranslated reason, string why, IReadOnlyList<string>? accounts = null) =>
        new(null, reason, accounts ?? [], why);
}

/// <summary>
/// Translates a Linux POSIX ACL that names accounts and groups by number,
/// captured on another installation, into the numbers their names have on
/// the target (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3).
/// </summary>
/// <remarks>
/// <para>
/// A uid names the account it meant only on the machine that captured it.
/// Its name, which the folder's tree keeps, is what another machine can find
/// the same account by. Each named-user entry takes the uid its name has on
/// the target and each named-group entry the gid, keeping its permissions,
/// and the entries are put back in the order Linux keeps them: the owner,
/// the named accounts by number, the owning group, the named groups by
/// number, the mask and everyone else. An account and a group are apart, as
/// Linux keeps them, so a uid and a gid of one number are two names.
/// </para>
/// <para>
/// Where the folder gives a number no name, a name does not resolve on the
/// target, or two names resolve to one number, there is no ACL that grants
/// what the captured one did, and it is held back. So is one whose value
/// does not parse, and one whose folder names nobody, as before any tree
/// named anyone.
/// </para>
/// </remarks>
public static class PosixAclTranslation
{
    /// <summary>What a restore says of an ACL naming accounts by number that it has no names for.</summary>
    internal static string NotCapturedHere => Strings.PosixAcl_NotCapturedHere;

    /// <summary>
    /// <paramref name="acl"/> translated by <paramref name="names"/> into the
    /// numbers <paramref name="resolve"/> gives their names, or why it is not.
    /// </summary>
    /// <param name="acl">The captured value of <c>system.posix_acl_access</c> or <c>system.posix_acl_default</c>.</param>
    /// <param name="names">What its folder's tree names the numbers it grants.</param>
    /// <param name="resolve">The number a name has on the target, by its kind, or null where it has none.</param>
    public static AclTranslation Translate(
        ReadOnlySpan<byte> acl, FolderAccountNames names, Func<AccountNameKind, string, uint?> resolve)
    {
        ThrowHelper.ThrowIfNull(names);
        ThrowHelper.ThrowIfNull(resolve);

        if (!MetadataRules.TryReadAcl(acl, out var read))
        {
            return AclTranslation.HeldBack(AclNotTranslated.Unparsed, NotCapturedHere);
        }

        if (!read.NamesAccounts)
        {
            return AclTranslation.Translated(acl.ToArray());
        }

        if (names.Unreadable is { } unreadable)
        {
            return AclTranslation.HeldBack(
                AclNotTranslated.NamesUnread, Strings.FormatPosixAcl_NamesUnread(unreadable));
        }

        if (!names.NamesAny)
        {
            return AclTranslation.HeldBack(AclNotTranslated.NoNames, NotCapturedHere);
        }

        var entries = new List<Entry>((acl.Length - 4) / 8);
        var unnamed = new SortedSet<(AccountNameKind Kind, uint Number)>();
        var unresolved = new SortedSet<(AccountNameKind Kind, string Name)>(Comparer<(AccountNameKind Kind, string Name)>.Create(
            (x, y) => x.Kind != y.Kind ? x.Kind.CompareTo(y.Kind) : string.CompareOrdinal(x.Name, y.Name)));
        for (var at = 4; at < acl.Length; at += 8)
        {
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(acl[at..]);
            var permissions = BinaryPrimitives.ReadUInt16LittleEndian(acl[(at + 2)..]);
            var id = BinaryPrimitives.ReadUInt32LittleEndian(acl[(at + 4)..]);
            if (KindOf(tag) is not { } kind)
            {
                entries.Add(new Entry(tag, permissions, id, Name: null));
                continue;
            }

            if (names.NameOf(kind, id) is not { } name)
            {
                unnamed.Add((kind, id));
                continue;
            }

            if (resolve(kind, name) is not { } here)
            {
                unresolved.Add((kind, name));
                continue;
            }

            entries.Add(new Entry(tag, permissions, here, name));
        }

        if (unnamed.Count > 0)
        {
            List<string> numbers = [.. unnamed.Select(account => Describe(account.Kind, account.Number.ToString(CultureInfo.InvariantCulture)))];
            return AclTranslation.HeldBack(AclNotTranslated.Unnamed, Strings.FormatPosixAcl_Unnamed(Joined(numbers)), numbers);
        }

        if (unresolved.Count > 0)
        {
            List<string> missing = [.. unresolved.Select(account => Describe(account.Kind, account.Name))];
            return AclTranslation.HeldBack(AclNotTranslated.Unresolved, Strings.FormatPosixAcl_Unresolved(Joined(missing)), missing);
        }

        // Stable, so an entry the kernel would refuse for its place keeps it
        // and is refused as captured.
        List<Entry> sorted = [.. entries.OrderBy(entry => entry.Tag).ThenBy(entry => entry.Name is null ? 0 : entry.Id)];
        for (var at = 1; at < sorted.Count; at++)
        {
            if (sorted[at].Name is not null && sorted[at - 1].Name is not null
                && sorted[at].Tag == sorted[at - 1].Tag && sorted[at].Id == sorted[at - 1].Id)
            {
                return OneHere(sorted, sorted[at]);
            }
        }

        var translated = new byte[acl.Length];
        acl[..4].CopyTo(translated);
        for (var index = 0; index < sorted.Count; index++)
        {
            var at = 4 + (index * 8);
            BinaryPrimitives.WriteUInt16LittleEndian(translated.AsSpan(at), sorted[index].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(translated.AsSpan(at + 2), sorted[index].Permissions);
            BinaryPrimitives.WriteUInt32LittleEndian(translated.AsSpan(at + 4), sorted[index].Id);
        }

        return AclTranslation.Translated(translated);
    }

    /// <summary>Why an ACL whose names <paramref name="shared"/>'s number takes more than one of is held back.</summary>
    private static AclTranslation OneHere(List<Entry> sorted, Entry shared)
    {
        var kind = KindOf(shared.Tag)!.Value;
        List<string> named =
        [
            .. sorted
                .Where(entry => entry.Tag == shared.Tag && entry.Id == shared.Id)
                .Select(entry => entry.Name!)
                .Distinct(StringComparer.Ordinal)
                .Select(name => Describe(kind, name)),
        ];
        var account = kind == AccountNameKind.LinuxAccount;
        return AclTranslation.HeldBack(
            AclNotTranslated.Shared,
            named.Count == 1
                ? account ? Strings.FormatPosixAcl_OneAccountByTwoNumbers(named[0]) : Strings.FormatPosixAcl_OneGroupByTwoNumbers(named[0])
                : account ? Strings.FormatPosixAcl_OneAccount(Joined(named)) : Strings.FormatPosixAcl_OneGroup(Joined(named)),
            named);
    }

    /// <summary>The kind of account an entry's tag names by number, or null for an entry that names nobody.</summary>
    private static AccountNameKind? KindOf(ushort tag) => tag switch
    {
        MetadataRules.AclUser => AccountNameKind.LinuxAccount,
        MetadataRules.AclGroup => AccountNameKind.LinuxGroup,
        _ => null,
    };

    private static string Describe(AccountNameKind kind, string named) =>
        kind == AccountNameKind.LinuxAccount ? Strings.FormatAccountName_Account(named) : Strings.FormatAccountName_Group(named);

    /// <summary>"a", "a and b", "a, b and c".</summary>
    // Names are parted by punctuation alone: a conjunction is a language's.
    private static string Joined(List<string> parts) => string.Join(", ", parts);

    /// <summary>One entry of an ACL, its id the target's where it names an account.</summary>
    /// <param name="Tag">What it grants to.</param>
    /// <param name="Permissions">What it grants, as captured.</param>
    /// <param name="Id">The account's or group's number, or the captured id of an entry that names nobody.</param>
    /// <param name="Name">The name it was translated by; null for an entry that names nobody.</param>
    private readonly record struct Entry(ushort Tag, ushort Permissions, uint Id, string? Name);
}
