using System.Runtime.Versioning;
using System.Security.Principal;
using FallbackPlan.Domain;

namespace FallbackPlan.TestSupport;

/// <summary>
/// The account running a case on Windows, as a format-11 tree's key 6 names
/// it (ADR-0234 §1), worked out from what Windows calls it rather than by
/// the code under test.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsAccount
{
    /// <summary>
    /// The account running the case: its SID in binary form, an account of
    /// this machine named alone where its domain is this machine's name, and
    /// a domain's named <c>DOMAIN\name</c> otherwise. Null where it is no
    /// account of a machine or a domain, as LocalSystem is not.
    /// </summary>
    public static AccountName? Current()
    {
        var user = WindowsIdentity.GetCurrent().User;
        if (user?.AccountDomainSid is null)
        {
            return null;
        }

        var sid = new byte[user.BinaryLength];
        user.GetBinaryForm(sid, 0);
        var account = ((NTAccount)user.Translate(typeof(NTAccount))).Value;
        var separator = account.IndexOf('\\', StringComparison.Ordinal);

        // Windows names a machine's own account domain after the machine.
        return string.Equals(account[..separator], Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? AccountName.Windows(AccountNameKind.WindowsMachineAccount, sid, account[(separator + 1)..])
            : AccountName.Windows(AccountNameKind.WindowsDomainAccount, sid, account);
    }
}
