using FallbackPlan.Domain;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Filesystem.Tests;

/// <summary>
/// The local source names the accounts and groups an access list names by
/// number as this machine does, which a format-11 tree keeps beside them
/// (FR-MAN-003;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §2): a uid by the name <c>getpwuid</c> gives it and a gid by the name
/// <c>getgrgid</c> gives it. A number this machine does not name has no
/// name, and neither has one whose name is not UTF-8, which a tree could not
/// hold as the machine gave it.
/// </summary>
/// <remarks>Does not establish FR-RST-003: nothing here restores an ACL.</remarks>
[TestClass]
public sealed class LocalAccountNamingTests
{
    // An id no account uses on any machine these tests run on.
    private const uint Unused = 3_999_999_999;

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "the names come from getpwuid and getgrgid, which Windows does not have")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void NameAccount_NamesAUidAndAGid_AsGetpwuidAndGetgrgidDo()
    {
        var source = new LocalFileSystemSource();
        var uid = PosixAccount.UserId;

        Assert.AreEqual(PosixAccount.UserName(uid), source.NameAccount(AccountNameKind.LinuxAccount, uid));
        Assert.AreEqual(PosixAccount.UserName(0), source.NameAccount(AccountNameKind.LinuxAccount, 0));
        Assert.AreEqual(PosixAccount.GroupName(0), source.NameAccount(AccountNameKind.LinuxGroup, 0));
        Assert.IsNotNull(source.NameAccount(AccountNameKind.LinuxAccount, 0), "uid 0 is named on every POSIX system this runs on");
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "the names come from getpwuid and getgrgid, which Windows does not have")]
    [PlatformTrait(TestPlatforms.Posix)]
    public void NameAccount_ANumberThisMachineDoesNotName_HasNoName()
    {
        var source = new LocalFileSystemSource();

        Assert.IsNull(source.NameAccount(AccountNameKind.LinuxAccount, Unused));
        Assert.IsNull(source.NameAccount(AccountNameKind.LinuxGroup, Unused));
    }

    [TestMethod]
    public void NameAccount_AKindNotNamedByNumber_HasNoName() =>
        Assert.IsNull(new LocalFileSystemSource().NameAccount(AccountNameKind.WindowsMachineAccount, 0));

    [TestMethod]
    public void AName_IsKeptOnlyWhereItIsUtf8()
    {
        Assert.AreEqual("jos\u00e9", PosixNames.NameIfUtf8("jos\u00e9"u8));
        Assert.IsNull(PosixNames.NameIfUtf8([0x6A, 0x6F, 0x73, 0xE9]), "Latin-1 bytes are not UTF-8");
        Assert.IsNull(PosixNames.NameIfUtf8([0xC0, 0xAF]), "an overlong form is not UTF-8");
    }
}
