using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallbackPlan.Domain;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// How this machine names a SID a security descriptor names, as a format-11
/// tree's key 6 keeps it (ADR-0234 §1 and §2): an account of the machine's
/// own account domain, or a group of it, by its name alone, and a domain's
/// as <c>DOMAIN\name</c>.
/// </summary>
/// <remarks>
/// <para>
/// The machine's own is told from a domain's by the SIDs themselves: a SID
/// whose domain part, the SID less its last sub-authority, is the account
/// domain the machine's local security authority reports
/// (<see cref="WindowsAccounts.AccountDomain"/>) is the machine's own, by the
/// rule a restore holds a name's answer to (<see cref="WindowsAccountKinds"/>).
/// That is the record's rule as it states it, and it needs no account the
/// walk runs as, which for the service is LocalSystem and has no domain
/// part, and no name, which a rename moves. On a domain controller that
/// account domain is the domain's, so a domain account is named there as the
/// machine's own.
/// </para>
/// <para>
/// Each SID is looked up afresh, as a Linux number is named: the walk that
/// asks keeps the answer to its end.
/// </para>
/// </remarks>
internal static partial class WindowsAccountNames
{
    private const int InsufficientBuffer = 122;

    /// <summary>
    /// The account key 6 names <paramref name="sid"/> as on this machine, or
    /// null where it is not of the form <c>S-1-5-21-…</c>, does not resolve
    /// to an account or a group, or the machine's account domain cannot be
    /// read, without which the machine's own cannot be told from a domain's.
    /// </summary>
    /// <param name="sid">A SID in binary form.</param>
    [SupportedOSPlatform("windows")]
    public static AccountName? Name(ReadOnlySpan<byte> sid) =>
        AccountName.IsNameableSid(sid) && Lookup(sid) is { } found && WindowsAccounts.AccountDomain() is { } machine
            ? Named(sid, found.Use, found.Name, found.Domain, machine.Sid.Span)
            : null;

    /// <summary>
    /// The account key 6 names <paramref name="sid"/> as, from what the
    /// machine said of it: a user or a computer is an account and a group, an
    /// alias or a well-known group a group; one of
    /// <paramref name="machineDomain"/> is named by
    /// <paramref name="name"/> alone, and any other
    /// <c><paramref name="domain"/>\<paramref name="name"/></c>. Null for any
    /// other use, for an account with no name, and for a domain's whose domain
    /// has none.
    /// </summary>
    /// <param name="sid">The SID looked up, in binary form.</param>
    /// <param name="use">What the machine says it names.</param>
    /// <param name="name">Its name, as the machine gives it.</param>
    /// <param name="domain">The name of the domain the machine says issued it.</param>
    /// <param name="machineDomain">The machine's account domain's SID, or empty where it has none.</param>
    internal static AccountName? Named(
        ReadOnlySpan<byte> sid, SidNameUse use, string name, string domain, ReadOnlySpan<byte> machineDomain)
    {
        if (WindowsAccountKinds.Of(sid, use, machineDomain) is not { } kind || name.Length == 0)
        {
            return null;
        }

        if (kind is AccountNameKind.WindowsMachineAccount or AccountNameKind.WindowsMachineGroup)
        {
            return AccountName.Windows(kind, sid, name);
        }

        return domain.Length == 0 ? null : AccountName.Windows(kind, sid, $"{domain}\\{name}");
    }

    /// <summary>What the machine says <paramref name="sid"/> names, or null where it names nothing it can say.</summary>
    [SupportedOSPlatform("windows")]
    private static unsafe (string Name, string Domain, SidNameUse Use)? Lookup(ReadOnlySpan<byte> sid)
    {
        fixed (byte* at = sid)
        {
            uint nameLength = 0;
            uint domainLength = 0;
            if (LookupAccountSid(null, at, null, ref nameLength, null, ref domainLength, out _)
                || Marshal.GetLastPInvokeError() != InsufficientBuffer)
            {
                return null;
            }

            var name = new char[Math.Max(nameLength, 1)];
            var domain = new char[Math.Max(domainLength, 1)];
            nameLength = (uint)name.Length;
            domainLength = (uint)domain.Length;
            fixed (char* nameAt = name, domainAt = domain)
            {
                return LookupAccountSid(null, at, nameAt, ref nameLength, domainAt, ref domainLength, out var use)
                    ? (new string(nameAt, 0, (int)nameLength), new string(domainAt, 0, (int)domainLength), use)
                    : null;
            }
        }
    }

    [LibraryImport("advapi32", EntryPoint = "LookupAccountSidW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool LookupAccountSid(
        char* systemName, byte* sid, char* name, ref uint nameLength, char* domain, ref uint domainLength, out SidNameUse use);
}
