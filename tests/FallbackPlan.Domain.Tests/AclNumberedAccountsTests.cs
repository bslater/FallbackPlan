using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Which accounts and groups an entry's Linux POSIX ACLs name by number,
/// which a format-11 tree names in key 6 (FR-MAN-003;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §2): each uid a named-user entry gives and each gid a named-group entry
/// gives, in an access ACL or a folder's default ACL, sorted as key 6 lists
/// them and each once. The owner, owning-group, mask and other entries name
/// nobody, an attribute that is not an ACL names nobody, and an ACL that does
/// not parse names nobody here.
/// </summary>
/// <remarks>Does not establish FR-RST-003: nothing here plans a restore.</remarks>
[TestClass]
public sealed class AclNumberedAccountsTests
{
    private static ExtendedAttributeEntry Attribute(string name, byte[] value) =>
        new(System.Text.Encoding.UTF8.GetBytes(name), value);

    private static EntryMetadata With(params ExtendedAttributeEntry[] attributes) =>
        new() { ModifiedAt = 1_722_000_000_000, ExtendedAttributes = attributes };

    [TestMethod]
    public void AnAccessAcl_NamesItsNamedUsersAndGroups_AndNotItsOwnerGroupMaskOrOther()
    {
        var metadata = With(Attribute("system.posix_acl_access", Xattr.Acl(
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            (Xattr.AclUser, 4, 1001),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            (Xattr.AclGroup, 4, 2001),
            (Xattr.AclMask, 4, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId))));

        CollectionAssert.AreEqual(
            new (AccountNameKind, uint)[] { (AccountNameKind.LinuxAccount, 1001), (AccountNameKind.LinuxGroup, 2001) },
            MetadataRules.NumberedAccountsOf(metadata).ToArray());
    }

    [TestMethod]
    public void AFoldersAccessAndDefaultAcls_AreNamedTogether_SortedByKindThenNumber_EachOnce()
    {
        var metadata = With(
            Attribute("system.posix_acl_default", Xattr.Acl(
                (Xattr.AclUserObject, 7, Xattr.AclUndefinedId),
                (Xattr.AclUser, 7, 1005),
                (Xattr.AclGroup, 5, 2001),
                (Xattr.AclUser, 5, 1001),
                (Xattr.AclGroupObject, 5, Xattr.AclUndefinedId),
                (Xattr.AclMask, 7, Xattr.AclUndefinedId),
                (Xattr.AclOther, 0, Xattr.AclUndefinedId))),
            Attribute("system.posix_acl_access", Xattr.Acl(
                (Xattr.AclUserObject, 7, Xattr.AclUndefinedId),
                (Xattr.AclUser, 5, 1001),
                (Xattr.AclGroup, 5, 2000),
                (Xattr.AclGroupObject, 5, Xattr.AclUndefinedId),
                (Xattr.AclMask, 7, Xattr.AclUndefinedId),
                (Xattr.AclOther, 0, Xattr.AclUndefinedId))));

        CollectionAssert.AreEqual(
            new (AccountNameKind, uint)[]
            {
                (AccountNameKind.LinuxAccount, 1001),
                (AccountNameKind.LinuxAccount, 1005),
                (AccountNameKind.LinuxGroup, 2000),
                (AccountNameKind.LinuxGroup, 2001),
            },
            MetadataRules.NumberedAccountsOf(metadata).ToArray());
    }

    [TestMethod]
    public void AUidAndAGidOfOneNumber_AreTwoAccounts()
    {
        var metadata = With(Attribute("system.posix_acl_access", Xattr.Acl(
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            (Xattr.AclGroup, 4, 1000),
            (Xattr.AclUser, 4, 1000),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            (Xattr.AclMask, 4, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId))));

        CollectionAssert.AreEqual(
            new (AccountNameKind, uint)[] { (AccountNameKind.LinuxAccount, 1000), (AccountNameKind.LinuxGroup, 1000) },
            MetadataRules.NumberedAccountsOf(metadata).ToArray());
    }

    [TestMethod]
    public void AnAclThatNamesNoAccount_NamesNobody()
    {
        var metadata = With(Attribute("system.posix_acl_access", Xattr.Acl(
            (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
            (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
            (Xattr.AclOther, 0, Xattr.AclUndefinedId))));

        Assert.IsEmpty(MetadataRules.NumberedAccountsOf(metadata));
    }

    [TestMethod]
    public void AnAclThatDoesNotParse_NamesNobody()
    {
        // A tag no ACL has, after a named user: the whole value is refused,
        // and the user it seemed to name with it.
        var unknownTag = Xattr.Acl((Xattr.AclUser, 4, 1001), (0x40, 4, 1002));
        byte[] truncated = [2, 0, 0, 0, 2, 0, 4, 0, 0xE9, 0x03];
        var wrongVersion = Xattr.Acl((Xattr.AclUser, 4, 1001));
        wrongVersion[0] = 3;

        foreach (var value in new[] { unknownTag, truncated, wrongVersion })
        {
            Assert.IsEmpty(MetadataRules.NumberedAccountsOf(With(Attribute("system.posix_acl_access", value))));
        }
    }

    [TestMethod]
    public void AnAttributeThatIsNotAnAcl_NamesNobody_WhateverItHolds()
    {
        var acl = Xattr.Acl((Xattr.AclUserObject, 6, Xattr.AclUndefinedId), (Xattr.AclUser, 4, 1001));

        Assert.IsEmpty(MetadataRules.NumberedAccountsOf(With(
            Attribute("user.posix_acl_access", acl), Attribute("trusted.posix_acl_default", acl))));
        Assert.IsEmpty(MetadataRules.NumberedAccountsOf(EntryMetadata.Empty));
    }
}
