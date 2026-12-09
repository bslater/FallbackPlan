namespace FallbackPlan.Domain;

/// <summary>
/// <c>SID_NAME_USE</c>: what <c>LookupAccountSidW</c> and
/// <c>LookupAccountNameW</c> say a SID names.
/// </summary>
public enum SidNameUse
{
    /// <summary>A user's account.</summary>
    User = 1,

    /// <summary>A group.</summary>
    Group = 2,

    /// <summary>A domain itself, which no access list grants as an account.</summary>
    Domain = 3,

    /// <summary>An alias: a group of the machine's, or a domain's local group.</summary>
    Alias = 4,

    /// <summary>A group every machine has.</summary>
    WellKnownGroup = 5,

    /// <summary>An account deleted since.</summary>
    DeletedAccount = 6,

    /// <summary>No SID that names anything.</summary>
    Invalid = 7,

    /// <summary>A SID the machine does not know.</summary>
    Unknown = 8,

    /// <summary>A computer's account.</summary>
    Computer = 9,

    /// <summary>A mandatory integrity label.</summary>
    Label = 10,

    /// <summary>A logon session.</summary>
    LogonSession = 11,
}

/// <summary>
/// The sort of account a SID is, by what a Windows machine says of it, as a
/// format-11 tree's key 6 holds it
/// ([ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1 and §2): a user or a computer is an account and a group, an alias or a
/// well-known group a group; one of the machine's own account domain is the
/// machine's, and any other a domain's. A walk names a SID by it, and a
/// restore holds a name's answer to it (§3).
/// </summary>
/// <remarks>
/// The machine's own is told from a domain's by the SIDs alone: the domain
/// part of a SID, the SID less its last sub-authority, against the account
/// domain the machine's local security authority reports. Names play no
/// part, since a rename moves them.
/// </remarks>
public static class WindowsAccountKinds
{
    /// <summary>
    /// The kind key 6 gives <paramref name="sid"/>, which the machine says
    /// names <paramref name="use"/>, or null where it names no account or
    /// group.
    /// </summary>
    /// <param name="sid">The SID, in binary form.</param>
    /// <param name="use">What the machine says it names.</param>
    /// <param name="machineDomain">The machine's account domain's SID, or empty where it has none.</param>
    public static AccountNameKind? Of(ReadOnlySpan<byte> sid, SidNameUse use, ReadOnlySpan<byte> machineDomain)
    {
        bool? group = use switch
        {
            SidNameUse.User or SidNameUse.Computer => false,
            SidNameUse.Group or SidNameUse.Alias or SidNameUse.WellKnownGroup => true,
            _ => null,
        };

        return group switch
        {
            null => null,
            true => IsOf(sid, machineDomain) ? AccountNameKind.WindowsMachineGroup : AccountNameKind.WindowsDomainGroup,
            false => IsOf(sid, machineDomain) ? AccountNameKind.WindowsMachineAccount : AccountNameKind.WindowsDomainAccount,
        };
    }

    /// <summary>
    /// The SID, in its string form, a name a folder gave as
    /// <paramref name="kind"/> has on this machine, from what the machine's
    /// lookup of it answered: <paramref name="sid"/>, where that is an
    /// account or a group a tree could name (<see cref="AccountName.IsNameableSid"/>)
    /// of the same sort, and, for a name of the capturing machine's own, one
    /// of this machine's own. A domain's name may be this machine's own, as
    /// a domain account is on a domain controller. Null otherwise.
    /// </summary>
    /// <param name="kind">What the folder named it as.</param>
    /// <param name="sid">The SID the lookup answered, in binary form.</param>
    /// <param name="use">What the lookup said it names.</param>
    /// <param name="machineDomain">This machine's account domain's SID, or empty where it has none.</param>
    public static string? Resolved(AccountNameKind kind, ReadOnlySpan<byte> sid, SidNameUse use, ReadOnlySpan<byte> machineDomain)
    {
        if (!AccountName.IsNameableSid(sid) || Of(sid, use, machineDomain) is not { } here)
        {
            return null;
        }

        var fits = kind switch
        {
            AccountNameKind.WindowsMachineAccount => here == AccountNameKind.WindowsMachineAccount,
            AccountNameKind.WindowsMachineGroup => here == AccountNameKind.WindowsMachineGroup,
            AccountNameKind.WindowsDomainAccount => here is AccountNameKind.WindowsMachineAccount or AccountNameKind.WindowsDomainAccount,
            AccountNameKind.WindowsDomainGroup => here is AccountNameKind.WindowsMachineGroup or AccountNameKind.WindowsDomainGroup,
            _ => false,
        };

        return fits ? WindowsSecurityDescriptor.SidText(sid) : null;
    }

    /// <summary>Whether the domain part of <paramref name="sid"/>, the SID less its last sub-authority, is <paramref name="domain"/>.</summary>
    /// <param name="sid">A SID in binary form.</param>
    /// <param name="domain">A domain's SID in binary form.</param>
    public static bool IsOf(ReadOnlySpan<byte> sid, ReadOnlySpan<byte> domain) =>
        domain.Length >= 8
        && sid.Length == domain.Length + 4
        && sid[0] == domain[0]
        && sid[1] == domain[1] + 1
        && sid[2..domain.Length].SequenceEqual(domain[2..]);
}
