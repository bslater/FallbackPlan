namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The registry key the VSS mechanism records each shadow copy it holds in,
/// and whom it trusts with it (ADR-0072 Amendment 10; FR-SNP-017): by default
/// one beneath <c>HKEY_LOCAL_MACHINE\SOFTWARE</c>, and any key the helper is
/// started naming beneath the machine's root or the user's, and no other. A
/// record names a shadow copy the helper will delete, so the key is used only
/// where its owner is the system's account or the administrators and no other
/// account is granted a right that changes it or what it holds: the shape a
/// key beneath <c>HKEY_LOCAL_MACHINE\SOFTWARE</c> is given by default, and the
/// one the helper gives a key it creates, are trusted; a key Users or Everyone
/// may change, or another account owns, is not, and the account is named.
/// Pure, so it runs on every platform; the registry's own answers are
/// <see cref="RegistryShadowCopyRecordsTests"/>'.
/// </summary>
[TestClass]
public sealed class ShadowCopyRecordKeyTests
{
    private const string System = "S-1-5-18";
    private const string Administrators = "S-1-5-32-544";
    private const string Users = "S-1-5-32-545";
    private const string Everyone = "S-1-1-0";
    private const string AuthenticatedUsers = "S-1-5-11";
    private const string AllApplicationPackages = "S-1-15-2-1";
    private const string CreatorOwner = "S-1-3-0";
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const string APerson = "S-1-5-21-1000000000-2000000000-3000000000-1001";

    private const int FullControl = 0xF003F;
    private const int ReadKey = 0x20019;
    private const int GenericAll = 0x10000000;

    [TestMethod]
    public void TheDefault_IsAKeyBeneathTheMachinesSoftware()
    {
        Assert.AreEqual(@"HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies", ShadowCopyRecordKey.Default);
        Assert.AreEqual(
            ("HKEY_LOCAL_MACHINE", @"SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies"), ShadowCopyRecordKey.Split(ShadowCopyRecordKey.Default));
    }

    [TestMethod]
    [DataRow(@"HKEY_LOCAL_MACHINE\SOFTWARE\FallbackPlan\SnapshotHelper\Tests\0f", "HKEY_LOCAL_MACHINE", @"SOFTWARE\FallbackPlan\SnapshotHelper\Tests\0f")]
    [DataRow(@"hkey_local_machine\Software\X", "HKEY_LOCAL_MACHINE", @"Software\X")]
    [DataRow(@"HKEY_CURRENT_USER\Software\FallbackPlan\Tests\0f\", "HKEY_CURRENT_USER", @"Software\FallbackPlan\Tests\0f")]
    public void AKeyBeneathTheMachinesRootOrTheUsers_IsSplitIntoItsRootAndItsPath(string key, string root, string path)
    {
        Assert.AreEqual((root, path), ShadowCopyRecordKey.Split(key));
    }

    [TestMethod]
    [DataRow(@"HKEY_USERS\S-1-5-18\Software\X")]
    [DataRow(@"HKEY_CLASSES_ROOT\X")]
    [DataRow(@"HKLM\SOFTWARE\X")]
    [DataRow(@"SOFTWARE\FallbackPlan\SnapshotHelper\ShadowCopies")]
    [DataRow(@"HKEY_LOCAL_MACHINE")]
    [DataRow(@"HKEY_LOCAL_MACHINE\")]
    [DataRow(@"HKEY_LOCAL_MACHINE\\\")]
    [DataRow(@"C:\ProgramData\FallbackPlan")]
    [DataRow("")]
    public void AnythingElse_IsNotAKeyItRecordsIn(string key)
    {
        Assert.IsNull(ShadowCopyRecordKey.Split(key));
    }

    [TestMethod]
    public void TheShapeAKeyBeneathTheMachinesSoftwareIsGivenByDefault_IsTrusted()
    {
        // Owned by the administrators who made it; the system and the
        // administrators in full, Users and app packages to read, and the
        // creator's own rule, which applies only to what is made beneath it.
        var rules = new[]
        {
            Allow(CreatorOwner, GenericAll),
            Allow(System, FullControl),
            Allow(Administrators, FullControl),
            Allow(Users, ReadKey),
            Allow(AllApplicationPackages, ReadKey),
        };

        Assert.IsNull(ShadowCopyRecordKey.Judge(Administrators, rules));
    }

    [TestMethod]
    [DataRow(System)]
    [DataRow(Administrators)]
    public void TheShapeTheHelperGivesAKeyItCreates_IsTrusted_OwnedByTheSystemOrTheAdministrators(string owner)
    {
        Assert.IsNull(ShadowCopyRecordKey.Judge(owner, [Allow(System, FullControl), Allow(Administrators, FullControl)]));
    }

    [TestMethod]
    public void TheInstallersFullControl_IsTrusted()
    {
        Assert.IsNull(ShadowCopyRecordKey.Judge(System, [Allow(System, FullControl), Allow(TrustedInstaller, FullControl)]));
    }

    [TestMethod]
    [DataRow(0x0000_0002, "KEY_SET_VALUE")]
    [DataRow(0x0000_0004, "KEY_CREATE_SUB_KEY")]
    [DataRow(0x0001_0000, "DELETE")]
    [DataRow(0x0004_0000, "WRITE_DAC")]
    [DataRow(0x0008_0000, "WRITE_OWNER")]
    [DataRow(0x4000_0000, "GENERIC_WRITE")]
    [DataRow(0x1000_0000, "GENERIC_ALL")]
    [DataRow(0x0002_0006, "KEY_WRITE")]
    [DataRow(0x000F_003F, "KEY_ALL_ACCESS")]
    public void AKeyUsersMayChange_IsNotTrusted_NamingUsers(int rights, string named)
    {
        var untrusted = ShadowCopyRecordKey.Judge(Administrators, [Allow(System, FullControl), Allow(Administrators, FullControl), Allow(Users, rights)]);

        Assert.AreEqual(new UntrustedAccount(Users, Owns: false), untrusted, named);
    }

    [TestMethod]
    [DataRow(Everyone)]
    [DataRow(AuthenticatedUsers)]
    [DataRow(APerson)]
    [DataRow(Administrators + "0")]
    public void AKeyAnyOtherAccountMaySetValuesIn_IsNotTrusted_NamingIt(string account)
    {
        Assert.AreEqual(
            new UntrustedAccount(account, Owns: false),
            ShadowCopyRecordKey.Judge(System, [Allow(System, FullControl), Allow(account, 0x2)]));
    }

    [TestMethod]
    [DataRow(0x0000_0001, "KEY_QUERY_VALUE")]
    [DataRow(0x0000_0008, "KEY_ENUMERATE_SUB_KEYS")]
    [DataRow(0x0000_0010, "KEY_NOTIFY")]
    [DataRow(0x0002_0000, "READ_CONTROL")]
    [DataRow(0x0002_0019, "KEY_READ")]
    [DataRow(unchecked((int)0x8000_0000), "GENERIC_READ")]
    public void ARuleThatOnlyReads_LeavesTheKeyTrusted(int rights, string named)
    {
        Assert.IsNull(ShadowCopyRecordKey.Judge(Administrators, [Allow(System, FullControl), Allow(Everyone, rights)]), named);
    }

    [TestMethod]
    public void ARuleThatDenies_GrantsNothing_AndLeavesTheKeyTrusted()
    {
        Assert.IsNull(ShadowCopyRecordKey.Judge(Administrators, [new KeyAccessRule(Users, FullControl, Allows: false), Allow(System, FullControl)]));
    }

    [TestMethod]
    [DataRow(Users)]
    [DataRow(APerson)]
    [DataRow(TrustedInstaller)]
    [DataRow(CreatorOwner)]
    public void AKeyAnotherAccountOwns_IsNotTrusted_NamingItsOwner(string owner)
    {
        Assert.AreEqual(
            new UntrustedAccount(owner, Owns: true),
            ShadowCopyRecordKey.Judge(owner, [Allow(System, FullControl), Allow(Administrators, FullControl)]));
    }

    [TestMethod]
    public void AKeyWithNoOwner_IsNotTrusted()
    {
        Assert.AreEqual(new UntrustedAccount(string.Empty, Owns: true), ShadowCopyRecordKey.Judge(null, [Allow(System, FullControl)]));
    }

    [TestMethod]
    public void AKeyAPersonOwns_ThatUsersMaySetValuesIn_IsNotTrusted_NamingUsersBeforeItsOwner()
    {
        // As a key an ordinary account made beneath its own hive and opened
        // to Users is: its rules are judged before its owner.
        Assert.AreEqual(
            new UntrustedAccount(Users, Owns: false),
            ShadowCopyRecordKey.Judge(APerson, [Allow(Users, 0x2), Allow(System, FullControl)]));
    }

    private static KeyAccessRule Allow(string account, int rights) => new(account, rights, Allows: true);
}
