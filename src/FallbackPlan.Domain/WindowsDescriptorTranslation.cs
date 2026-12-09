using Bodu;

namespace FallbackPlan.Domain;

/// <summary>
/// Why a Windows security descriptor naming an account the machine does not
/// know, or its audit list alone, is held back rather than translated
/// (ADR-0234 §3).
/// </summary>
public enum DescriptorNotTranslated
{
    /// <summary>Its folder's tree names no Windows account, as one written before format 11 does.</summary>
    NoNames,

    /// <summary>Its folder's names could not be used: the tree would not read, or gives one account two names.</summary>
    NamesUnread,

    /// <summary>It does not read as a descriptor, so nothing vouches for what it would grant.</summary>
    Unread,

    /// <summary>Its folder gives an account it names, which this machine does not know, no name.</summary>
    Unnamed,

    /// <summary>A name its folder gives is no account of its sort on this machine.</summary>
    Unresolved,

    /// <summary>Two of the accounts it names are one account on this machine.</summary>
    Shared,

    /// <summary>With this machine's accounts, one of its lists would be larger than a list may be.</summary>
    TooLarge,
}

/// <summary>
/// A Windows security descriptor translated by its folder's names
/// (<see cref="Value"/>), or why it is held back (<see cref="NotTranslated"/>),
/// and why its audit list alone is (<see cref="AuditNotTranslated"/>), with
/// the accounts each reason names and the words a receipt gives it.
/// </summary>
public sealed record DescriptorTranslation
{
    private DescriptorTranslation(
        byte[]? value,
        DescriptorNotTranslated? notTranslated,
        IReadOnlyList<string> accounts,
        string? why,
        DescriptorNotTranslated? auditNotTranslated = null,
        IReadOnlyList<string>? auditAccounts = null,
        string? auditWhy = null)
    {
        Value = value;
        Read = value is null ? null : WindowsSecurityDescriptor.Read(value);
        NotTranslated = notTranslated;
        Accounts = accounts;
        Why = why;
        AuditNotTranslated = auditNotTranslated;
        AuditAccounts = auditAccounts ?? [];
        AuditWhy = auditWhy;
    }

    /// <summary>
    /// The descriptor to write: as captured where it names no account the
    /// machine does not know, and otherwise with each it does not know that
    /// translates replaced by the one its name has here. Null where it is
    /// held back.
    /// </summary>
    public byte[]? Value { get; }

    /// <summary>What <see cref="Value"/> names (<see cref="WindowsSecurityDescriptor.Read"/>); null where it is held back.</summary>
    public WindowsSecurityDescriptor? Read { get; }

    /// <summary>Why it is held back, its owner, group and DACL with it; null where they are written.</summary>
    public DescriptorNotTranslated? NotTranslated { get; }

    /// <summary>
    /// The accounts the reason names, each as "account ana", "group
    /// CORP\staff", or by its SID where it has no name: the SIDs the folder
    /// does not name, the names this machine does not have, or the accounts
    /// that are one here; the SIDs this machine does not know where the
    /// folder names nobody. Empty for any other reason.
    /// </summary>
    public IReadOnlyList<string> Accounts { get; }

    /// <summary>Why it is held back, as a receipt says it after "security descriptor not applied: "; null where it is written.</summary>
    public string? Why { get; }

    /// <summary>
    /// Why its audit list alone is held back, for an account it audits that
    /// does not translate (ADR-0176 Amendment 3); null where it has none, or
    /// one that translates, or the whole descriptor is held back.
    /// </summary>
    public DescriptorNotTranslated? AuditNotTranslated { get; }

    /// <summary>The accounts <see cref="AuditNotTranslated"/> names, as <see cref="Accounts"/> names them.</summary>
    public IReadOnlyList<string> AuditAccounts { get; }

    /// <summary>Why its audit list is held back, as a receipt says it; null where it is not.</summary>
    public string? AuditWhy { get; }

    internal static DescriptorTranslation Written(
        byte[] value, (DescriptorNotTranslated Reason, IReadOnlyList<string> Accounts, string Why)? audit) =>
        new(value, null, [], null, audit?.Reason, audit?.Accounts, audit?.Why);

    internal static DescriptorTranslation HeldBack(DescriptorNotTranslated reason, IReadOnlyList<string> accounts, string why) =>
        new(null, reason, accounts, why);
}

/// <summary>
/// Translates a Windows security descriptor that names accounts this machine
/// does not know, captured on a machine that knew them, into the accounts
/// their names have here (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3).
/// </summary>
/// <remarks>
/// <para>
/// A SID names the account it meant only where the machine or the domain
/// that issued it is the one asked. Its name, which the folder's tree keeps,
/// is what another machine can find the same account by: an account of the
/// capturing machine by its name among this machine's own, and a domain's
/// by its <c>DOMAIN\name</c>. A name must be one of its own sort here, which
/// <c>resolve</c> holds it to (<see cref="WindowsAccountKinds.Resolved"/>).
/// Only a SID the machine does not know is translated: one it knows means
/// here what it meant there, as on the machine that captured it.
/// </para>
/// <para>
/// The owner, the group and the DACL are all or nothing, as ADR-0176 §2 has
/// them: a DACL written without an account could drop a deny, and one
/// written with an account the machine does not know grants nobody. So
/// where the folder gives one of them no name, a name is no account here, or
/// two of them land on one account here, the descriptor is held back. The
/// audit list's accounts are judged apart (ADR-0176 Amendment 3): an audit
/// grants nothing, so one that does not translate holds back the audit list
/// alone.
/// </para>
/// </remarks>
public static class WindowsDescriptorTranslation
{
    /// <summary>
    /// <paramref name="descriptor"/> with each SID <paramref name="knows"/>
    /// does not know replaced by the one <paramref name="resolve"/> gives the
    /// name <paramref name="names"/> gives it, or why it is not.
    /// </summary>
    /// <param name="descriptor">The descriptor as captured, self-relative.</param>
    /// <param name="names">What its folder's tree names the accounts it names.</param>
    /// <param name="knows">Whether this machine knows a SID, by its string form.</param>
    /// <param name="resolve">
    /// The SID, in its string form, a name of a kind has on this machine
    /// where it is one of that kind's sort, or null.
    /// </param>
    public static DescriptorTranslation Translate(
        ReadOnlySpan<byte> descriptor,
        FolderAccountNames names,
        Func<string, bool> knows,
        Func<AccountNameKind, string, string?> resolve)
    {
        ThrowHelper.ThrowIfNull(names);
        ThrowHelper.ThrowIfNull(knows);
        ThrowHelper.ThrowIfNull(resolve);

        if (WindowsSecurityDescriptor.Read(descriptor) is not { } read)
        {
            return DescriptorTranslation.HeldBack(DescriptorNotTranslated.Unread, [], "it does not read as one");
        }

        List<string> strangers = [.. read.Accounts.Where(account => !knows(account))];
        List<string> unaudited = [.. read.AuditedAccounts.Where(account => !knows(account))];
        if (strangers.Count == 0 && unaudited.Count == 0)
        {
            return DescriptorTranslation.Written(descriptor.ToArray(), audit: null);
        }

        var rest = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Judged(strangers, read.Accounts, audited: null, names, resolve, rest) is { } heldBack)
        {
            return DescriptorTranslation.HeldBack(heldBack.Reason, heldBack.Accounts, heldBack.Why);
        }

        // The audit list is judged with the rest's accounts as they land, so
        // an audited account landing on one the rest names is two in one.
        var whole = new Dictionary<string, string>(rest, StringComparer.Ordinal);
        var audit = read.AuditedAccounts.Count > 0 && (unaudited.Count > 0 || rest.Count > 0)
            ? Judged(unaudited, [.. read.Accounts.Concat(read.AuditedAccounts).Distinct(StringComparer.Ordinal)], read.AuditedAccounts, names, resolve, whole)
            : null;

        var value = Replaced(descriptor, audit is null ? whole : rest);
        if (value is null && audit is null && whole.Count > rest.Count)
        {
            audit = (DescriptorNotTranslated.TooLarge, [], TooLarge);
            value = Replaced(descriptor, rest);
        }

        return value is null
            ? DescriptorTranslation.HeldBack(DescriptorNotTranslated.TooLarge, [], TooLarge)
            : DescriptorTranslation.Written(value, audit);
    }

    private const string TooLarge =
        "it names accounts this machine does not know, and with this machine's accounts one of its lists would be larger than a list may be";

    private static byte[]? Replaced(ReadOnlySpan<byte> descriptor, Dictionary<string, string> sids) =>
        sids.Count == 0 ? descriptor.ToArray() : WindowsSecurityDescriptor.Replaced(descriptor, sids);

    /// <summary>
    /// Translates each of <paramref name="unknown"/> that
    /// <paramref name="map"/> does not already, adding it there, and answers
    /// why one of them, or two of <paramref name="scope"/> that then land on
    /// one account, holds back what they are in; null where nothing does.
    /// Where <paramref name="audited"/> is given, two that land on one hold
    /// back only where one of them is among it.
    /// </summary>
    private static (DescriptorNotTranslated Reason, IReadOnlyList<string> Accounts, string Why)? Judged(
        List<string> unknown,
        IReadOnlyList<string> scope,
        IReadOnlyList<string>? audited,
        FolderAccountNames names,
        Func<AccountNameKind, string, string?> resolve,
        Dictionary<string, string> map)
    {
        List<string> pending = [.. unknown.Where(sid => !map.ContainsKey(sid))];
        if (pending.Count > 0)
        {
            if (names.Unreadable is { } unreadable)
            {
                return (DescriptorNotTranslated.NamesUnread, [],
                    $"it names accounts this machine does not know, and its folder's names for them could not be used: {unreadable}");
            }

            if (!names.NamesAnyWindowsAccount)
            {
                return (DescriptorNotTranslated.NoNames, pending, $"it names {string.Join(", ", pending)}, which this machine does not know");
            }

            List<string> unnamed = [];
            List<string> unresolved = [];
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var sid in pending)
            {
                if (names.NameOf(sid) is not { } named)
                {
                    unnamed.Add(sid);
                }
                else if (resolve(named.Kind, named.Name) is { } here)
                {
                    found[sid] = here;
                }
                else if (Describe(named.Kind, named.Name) is var described && !unresolved.Contains(described, StringComparer.Ordinal))
                {
                    unresolved.Add(described);
                }
            }

            if (unnamed.Count > 0)
            {
                return (DescriptorNotTranslated.Unnamed, unnamed,
                    $"it names {Joined(unnamed)}, which this machine does not know and its folder does not name");
            }

            if (unresolved.Count > 0)
            {
                return (DescriptorNotTranslated.Unresolved, unresolved, $"it names {Joined(unresolved)}, which this machine does not have");
            }

            foreach (var (sid, here) in found)
            {
                map[sid] = here;
            }
        }

        var shared = scope
            .GroupBy(sid => map.GetValueOrDefault(sid, sid), StringComparer.Ordinal)
            .FirstOrDefault(landing => landing.Skip(1).Any() && (audited is null || landing.Any(sid => audited.Contains(sid, StringComparer.Ordinal))));
        return shared is null ? null : OneHere([.. shared], names, map);
    }

    /// <summary>Why accounts that land on one account here hold back what they are in.</summary>
    private static (DescriptorNotTranslated Reason, IReadOnlyList<string> Accounts, string Why) OneHere(
        List<string> landing, FolderAccountNames names, Dictionary<string, string> map)
    {
        // The accounts translated first, then those kept as captured.
        var ordered = landing.Where(map.ContainsKey).Concat(landing.Where(sid => !map.ContainsKey(sid))).ToList();
        var sort = names.NameOf(ordered[0])!.Value.Kind;
        List<string> named =
        [
            .. ordered
                .Select(sid => names.NameOf(sid) is { } name ? Describe(name.Kind, name.Name) : sid)
                .Distinct(StringComparer.Ordinal),
        ];
        var one = sort is AccountNameKind.WindowsMachineGroup or AccountNameKind.WindowsDomainGroup ? "group" : "account";
        return (DescriptorNotTranslated.Shared, named, named.Count == 1
            ? $"it names {named[0]} by {(landing.Count == 2 ? "two" : landing.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))} SIDs, which are one {one} on this machine"
            : $"it names {Joined(named)}, which are one {one} on this machine");
    }

    private static string Describe(AccountNameKind kind, string name) =>
        (kind is AccountNameKind.WindowsMachineGroup or AccountNameKind.WindowsDomainGroup ? "group " : "account ") + name;

    /// <summary>"a", "a and b", "a, b and c".</summary>
    private static string Joined(List<string> parts) =>
        parts.Count == 1 ? parts[0] : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";
}
