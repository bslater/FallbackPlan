using System.Runtime.Versioning;
using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;
using static FallbackPlan.TestSupport.SecurityDescriptors;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// The local source names a SID a security descriptor names as this machine
/// does, which a format-11 tree keeps beside it (FR-MAN-003;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1 and §2, Amendment 6). Of a SID of the form <c>S-1-5-21-…</c> that
/// resolves to an account, a user or a computer is an account and a group,
/// an alias or a well-known group a group; it is the machine's own where its
/// domain part, the SID less its last sub-authority, is the machine's account
/// domain, named by its name alone, and a domain's otherwise, named
/// <c>DOMAIN\name</c>. A SID that resolves to no account, a built-in or
/// well-known SID, and one of a domain with no name are not named. Off
/// Windows no SID is named.
/// </summary>
/// <remarks>
/// The tests that look a SID up on this machine run on Windows alone; how
/// what the machine says becomes key 6's kind and name runs everywhere.
/// Does not establish FR-RST-004: nothing here restores a descriptor.
/// </remarks>
[TestClass]
public sealed class WindowsAccountNamingTests
{
    private const string Machine = "S-1-5-21-1-2-3";
    private const string Ana = "S-1-5-21-1-2-3-1001";
    private const string Dana = "S-1-5-21-10-20-30-1105";

    // SID_NAME_USE, as LookupAccountSidW gives it.
    private const int SidTypeUser = 1;
    private const int SidTypeGroup = 2;
    private const int SidTypeDomain = 3;
    private const int SidTypeAlias = 4;
    private const int SidTypeWellKnownGroup = 5;
    private const int SidTypeDeletedAccount = 6;
    private const int SidTypeInvalid = 7;
    private const int SidTypeUnknown = 8;
    private const int SidTypeComputer = 9;
    private const int SidTypeLabel = 10;
    private const int SidTypeLogonSession = 11;

    private static AccountName? Named(string sid, int use, string name, string domain, string? machine = Machine) =>
        WindowsAccountNames.Named(Sid(sid), (SidNameUse)use, name, domain, machine is null ? [] : Sid(machine));

    [TestMethod]
    [DataRow(SidTypeUser)]
    [DataRow(SidTypeComputer)]
    public void AnAccountOfTheMachinesOwnDomain_IsTheMachinesAccount_NamedAlone(int use) =>
        Assert.AreEqual(
            AccountName.Windows(AccountNameKind.WindowsMachineAccount, Sid(Ana), "ana"),
            Named(Ana, use, "ana", "PC-1"));

    [TestMethod]
    [DataRow(SidTypeGroup)]
    [DataRow(SidTypeAlias)]
    [DataRow(SidTypeWellKnownGroup)]
    public void AGroupOfTheMachinesOwnDomain_IsTheMachinesGroup_NamedAlone(int use) =>
        Assert.AreEqual(
            AccountName.Windows(AccountNameKind.WindowsMachineGroup, Sid(Ana), "Auditors"),
            Named(Ana, use, "Auditors", "PC-1"));

    [TestMethod]
    [DataRow(SidTypeUser)]
    [DataRow(SidTypeComputer)]
    public void AnAccountOfAnotherDomain_IsADomainsAccount_NamedWithItsDomain(int use) =>
        Assert.AreEqual(
            AccountName.Windows(AccountNameKind.WindowsDomainAccount, Sid(Dana), @"CORP\dana"),
            Named(Dana, use, "dana", "CORP"));

    [TestMethod]
    [DataRow(SidTypeGroup)]
    [DataRow(SidTypeAlias)]
    [DataRow(SidTypeWellKnownGroup)]
    public void AGroupOfAnotherDomain_IsADomainsGroup_NamedWithItsDomain(int use) =>
        Assert.AreEqual(
            AccountName.Windows(AccountNameKind.WindowsDomainGroup, Sid(Dana), @"CORP\Domain Users"),
            Named(Dana, use, "Domain Users", "CORP"));

    [TestMethod]
    [DataRow(SidTypeDomain)]
    [DataRow(SidTypeDeletedAccount)]
    [DataRow(SidTypeInvalid)]
    [DataRow(SidTypeUnknown)]
    [DataRow(SidTypeLabel)]
    [DataRow(SidTypeLogonSession)]
    [DataRow(0)]
    [DataRow(12)]
    public void ASidThatResolvesToNoAccountOrGroup_IsNotNamed(int use)
    {
        Assert.IsNull(Named(Ana, use, "ana", "PC-1"));
        Assert.IsNull(Named(Dana, use, "dana", "CORP"));
    }

    [TestMethod]
    public void TheMachinesOwnDomain_IsTheSidLessItsLastSubAuthority()
    {
        Assert.AreEqual(
            AccountNameKind.WindowsDomainAccount,
            Named("S-1-5-21-1-2-30-1001", SidTypeUser, "ana", "CORP")?.Kind,
            "a domain part that differs in one sub-authority is another domain");
        Assert.AreEqual(
            AccountNameKind.WindowsDomainAccount,
            Named("S-1-5-21-1-2-3-4-1001", SidTypeUser, "ana", "CORP")?.Kind,
            "the machine's domain with a sub-authority more is another domain");
        Assert.AreEqual(
            AccountNameKind.WindowsDomainAccount,
            Named(Ana, SidTypeUser, "ana", "CORP", machine: null)?.Kind,
            "a machine with no account domain owns no SID");
    }

    [TestMethod]
    public void AnAccountWithNoName_OrADomainsWithNoDomainName_IsNotNamed()
    {
        Assert.IsNull(Named(Ana, SidTypeUser, string.Empty, "PC-1"));
        Assert.IsNull(Named(Dana, SidTypeUser, string.Empty, "CORP"));
        Assert.IsNull(Named(Dana, SidTypeUser, "dana", string.Empty));
        Assert.AreEqual(
            AccountName.Windows(AccountNameKind.WindowsMachineAccount, Sid(Ana), "ana"),
            Named(Ana, SidTypeUser, "ana", string.Empty),
            "the machine's own account is named alone, so its domain's name plays no part");
    }

    [TestMethod]
    public void ASidNoAccountHolds_IsNotNamed() =>
        Assert.IsNull(new LocalFileSystemSource().NameAccount(Sid("S-1-5-21-1-2-3-4242")));

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows names an account by a SID")]
    [PlatformTrait(TestPlatforms.Windows)]
    [SupportedOSPlatform("windows")]
    public void OnWindows_TheAccountRunningThisTest_IsNamed_AsTheMachineOrItsDomainNamesIt()
    {
        var expected = WindowsAccount.Current();
        if (expected is null)
        {
            Assert.Inconclusive("This test runs as an account of no machine or domain, as LocalSystem is.");
        }

        Assert.AreEqual(expected, new LocalFileSystemSource().NameAccount(expected.Sid.Span));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "only Windows names an account by a SID")]
    [PlatformTrait(TestPlatforms.Windows)]
    public void OnWindows_ABuiltInOrWellKnownSid_IsNotNamed_ThoughTheMachineNamesIt()
    {
        var source = new LocalFileSystemSource();

        foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544", "S-1-1-0", "S-1-5-11" })
        {
            Assert.IsNull(source.NameAccount(Sid(sid)), sid);
        }
    }
}
