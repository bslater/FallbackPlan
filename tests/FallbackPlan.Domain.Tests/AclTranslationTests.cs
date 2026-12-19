using System.Runtime.Versioning;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// A Linux POSIX ACL that names accounts by number, translated by the names
/// its folder's tree gives them for a restore on an installation that did
/// not capture it (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3). Each named-user and named-group entry takes the number its name has
/// on the target, its permissions with it, and the entries are put back in
/// the order Linux keeps them: the owner, the named accounts by number, the
/// owning group, the named groups by number, the mask and everyone else. The
/// owner, owning-group, mask and other entries are kept as they were. An
/// account and a group of one number are apart, as Linux keeps them. The ACL
/// is held back, and the reason names the account, where the folder gives a
/// number no name, a name does not resolve here, or two names resolve to one
/// number; where the folder names nobody, or its names could not be read; and
/// where the ACL does not parse. The writer writes a translated ACL and lists
/// nothing, and given no names holds the ACL back as it always did.
/// </summary>
/// <remarks>Does not establish FR-RST-003: nothing here plans a restore.</remarks>
[TestClass]
public sealed class AclTranslationTests : IDisposable
{
    /// <summary>What a restore says of an ACL naming accounts by number where it has no names for them, as before format 11.</summary>
    private const string Today = "names accounts by number, and this installation did not capture the snapshot";

    /// <summary><c>rw-rw----</c>: what a file whose ACL masks its group to reading and writing shows.</summary>
    private const int RwRwNone = 0x1B0;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-acl-translation-tests", Guid.NewGuid().ToString("n"))).FullName;

    private static AccountName User(uint uid, string name) => AccountName.Posix(AccountNameKind.LinuxAccount, uid, name);

    private static AccountName Group(uint gid, string name) => AccountName.Posix(AccountNameKind.LinuxGroup, gid, name);

    private static FolderAccountNames Names(params AccountName[] names) => FolderAccountNames.Of(names);

    /// <summary>A target whose accounts and groups are those given, by name.</summary>
    private static Func<AccountNameKind, string, uint?> Here(
        IReadOnlyDictionary<string, uint>? accounts = null, IReadOnlyDictionary<string, uint>? groups = null) =>
        (kind, name) => (kind == AccountNameKind.LinuxAccount ? accounts : groups)?.TryGetValue(name, out var number) is true
            ? number
            : null;

    private static (ushort Tag, ushort Permissions, uint Id) Owner(ushort permissions) =>
        (Xattr.AclUserObject, permissions, Xattr.AclUndefinedId);

    private static (ushort Tag, ushort Permissions, uint Id) OwningGroup(ushort permissions) =>
        (Xattr.AclGroupObject, permissions, Xattr.AclUndefinedId);

    private static (ushort Tag, ushort Permissions, uint Id) Mask(ushort permissions) =>
        (Xattr.AclMask, permissions, Xattr.AclUndefinedId);

    private static (ushort Tag, ushort Permissions, uint Id) Other(ushort permissions) =>
        (Xattr.AclOther, permissions, Xattr.AclUndefinedId);

    private static (ushort Tag, ushort Permissions, uint Id) U(uint uid, ushort permissions = 4) => (Xattr.AclUser, permissions, uid);

    private static (ushort Tag, ushort Permissions, uint Id) G(uint gid, ushort permissions = 4) => (Xattr.AclGroup, permissions, gid);

    [TestMethod]
    public void NamesThatAreTheSameNumbersHere_LeaveTheAclAsItWas()
    {
        var acl = Xattr.Acl(Owner(6), U(1000, 6), OwningGroup(4), G(2000), Mask(6), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), Group(2000, "staff")),
            Here(new Dictionary<string, uint> { ["alice"] = 1000 }, new Dictionary<string, uint> { ["staff"] = 2000 }));

        Assert.IsNull(translated.NotTranslated);
        Assert.IsNull(translated.Why);
        CollectionAssert.AreEqual(acl, translated.Value);
    }

    [TestMethod]
    public void EachNamedEntry_TakesTheNumberItsNameHasHere_WithItsPermissions_AndTheEntriesAreSortedAgain()
    {
        // alice was 1000 and is 2002 here, bob 1001 and 2001: their entries
        // swap places, each keeping what it was given. staff and wheel do too.
        var acl = Xattr.Acl(Owner(6), U(1000, 6), U(1001, 4), OwningGroup(4), G(2000, 5), G(2001, 1), Mask(7), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), User(1001, "bob"), Group(2000, "staff"), Group(2001, "wheel")),
            Here(
                new Dictionary<string, uint> { ["alice"] = 2002, ["bob"] = 2001 },
                new Dictionary<string, uint> { ["staff"] = 3005, ["wheel"] = 3001 }));

        Assert.IsNull(translated.NotTranslated, translated.Why);
        CollectionAssert.AreEqual(
            Xattr.Acl(Owner(6), U(2001, 4), U(2002, 6), OwningGroup(4), G(3001, 1), G(3005, 5), Mask(7), Other(0)),
            translated.Value);
    }

    [TestMethod]
    public void AnAccountAndAGroupOfOneNumber_AreTranslatedApart()
    {
        // 1000 names alice as an account and the group alice: Linux keeps
        // the two apart, and so does a name, which resolves by its kind.
        var acl = Xattr.Acl(Owner(6), U(1000, 6), OwningGroup(4), G(1000, 4), Mask(6), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), Group(1000, "alice")),
            Here(new Dictionary<string, uint> { ["alice"] = 3000 }, new Dictionary<string, uint> { ["alice"] = 4000 }));

        Assert.IsNull(translated.NotTranslated, translated.Why);
        CollectionAssert.AreEqual(
            Xattr.Acl(Owner(6), U(3000, 6), OwningGroup(4), G(4000, 4), Mask(6), Other(0)),
            translated.Value);
    }

    [TestMethod]
    public void TheOwnerOwningGroupMaskAndOtherEntries_AreKeptAsTheyWere()
    {
        var acl = Xattr.Acl(Owner(7), U(1000, 2), OwningGroup(5), Mask(3), Other(1));

        var translated = PosixAclTranslation.Translate(
            acl, Names(User(1000, "alice")), Here(new Dictionary<string, uint> { ["alice"] = 1234 }));

        CollectionAssert.AreEqual(Xattr.Acl(Owner(7), U(1234, 2), OwningGroup(5), Mask(3), Other(1)), translated.Value);
    }

    [TestMethod]
    public void ANumberTheFolderDoesNotName_HoldsTheAclBack_AndTheReasonNamesTheNumber()
    {
        var acl = Xattr.Acl(Owner(6), U(1000), U(54321), OwningGroup(4), G(54322), Mask(4), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl, Names(User(1000, "alice")), Here(new Dictionary<string, uint> { ["alice"] = 1000 }));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(AclNotTranslated.Unnamed, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "account 54321", "group 54322" }, translated.Accounts.ToArray());
        Assert.AreEqual("names account 54321, group 54322 by number, which its folder does not name", translated.Why);
    }

    [TestMethod]
    public void ANameThisMachineDoesNotHave_HoldsTheAclBack_AndTheReasonNamesTheName()
    {
        var acl = Xattr.Acl(Owner(6), U(1000), U(1001), OwningGroup(4), Mask(4), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), User(1001, "no-such-account")),
            Here(new Dictionary<string, uint> { ["alice"] = 1000 }));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(AclNotTranslated.Unresolved, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "account no-such-account" }, translated.Accounts.ToArray());
        Assert.AreEqual("names account no-such-account, which this machine does not have", translated.Why);
    }

    [TestMethod]
    public void TwoNamesThatAreOneAccountHere_HoldTheAclBack_AndTheReasonNamesBoth()
    {
        var acl = Xattr.Acl(Owner(6), U(1000), U(1001, 6), OwningGroup(4), Mask(6), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), User(1001, "bob")),
            Here(new Dictionary<string, uint> { ["alice"] = 2000, ["bob"] = 2000 }));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(AclNotTranslated.Shared, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "account alice", "account bob" }, translated.Accounts.ToArray());
        Assert.AreEqual("names account alice, account bob, which are one account on this machine", translated.Why);
    }

    [TestMethod]
    public void TwoNamesThatAreOneGroupHere_HoldTheAclBack_ThoughAnAccountHasThatNumberToo()
    {
        var acl = Xattr.Acl(Owner(6), U(1000), OwningGroup(4), G(2000), G(2001), Mask(4), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl,
            Names(User(1000, "alice"), Group(2000, "staff"), Group(2001, "wheel")),
            Here(new Dictionary<string, uint> { ["alice"] = 3000 }, new Dictionary<string, uint> { ["staff"] = 3000, ["wheel"] = 3000 }));

        Assert.AreEqual(AclNotTranslated.Shared, translated.NotTranslated);
        Assert.AreEqual("names group staff, group wheel, which are one group on this machine", translated.Why);
    }

    [TestMethod]
    public void TwoNumbersTheFolderGivesOneName_HoldTheAclBack_AndSaySo()
    {
        var account = PosixAclTranslation.Translate(
            Xattr.Acl(Owner(6), U(1000), U(1001, 6), OwningGroup(4), Mask(6), Other(0)),
            Names(User(1000, "alice"), User(1001, "alice")),
            Here(new Dictionary<string, uint> { ["alice"] = 2000 }));
        var group = PosixAclTranslation.Translate(
            Xattr.Acl(Owner(6), OwningGroup(4), G(2000), G(2001), Mask(4), Other(0)),
            Names(Group(2000, "staff"), Group(2001, "staff")),
            Here(groups: new Dictionary<string, uint> { ["staff"] = 3000 }));

        Assert.AreEqual(AclNotTranslated.Shared, account.NotTranslated);
        Assert.AreEqual("account alice", Assert.ContainsSingle(account.Accounts));
        Assert.AreEqual("names account alice by two numbers, which are one account on this machine", account.Why);
        Assert.AreEqual("names group staff by two numbers, which are one group on this machine", group.Why);
    }

    [TestMethod]
    public void AnAclThatDoesNotParse_IsNeverTranslated_AndIsHeldBackAsBefore()
    {
        // A named user, then a tag no ACL has.
        var unreadable = Xattr.Acl(U(1000), (0x40, 4, 1001));

        foreach (var acl in new[] { unreadable, [2, 0, 0, 0, 1, 0], Xattr.Acl(U(1000)).Skip(4).ToArray() })
        {
            var translated = PosixAclTranslation.Translate(
                acl, Names(User(1000, "alice"), User(1001, "bob")), Here(new Dictionary<string, uint> { ["alice"] = 1000, ["bob"] = 1001 }));

            Assert.IsNull(translated.Value);
            Assert.AreEqual(AclNotTranslated.Unparsed, translated.NotTranslated);
            Assert.AreEqual(Today, translated.Why);
        }
    }

    [TestMethod]
    public void AFolderThatNamesNobody_HoldsTheAclBack_AsBefore()
    {
        var acl = Xattr.Acl(Owner(6), U(54321), OwningGroup(4), Mask(4), Other(0));

        foreach (var names in new[] { FolderAccountNames.None, Names() })
        {
            var translated = PosixAclTranslation.Translate(acl, names, Here(new Dictionary<string, uint> { ["alice"] = 1000 }));

            Assert.IsNull(translated.Value);
            Assert.AreEqual(AclNotTranslated.NoNames, translated.NotTranslated);
            Assert.AreEqual(Today, translated.Why);
        }
    }

    [TestMethod]
    public void AFolderWhoseNamesCouldNotBeRead_HoldsTheAclBack_AndSaysWhy()
    {
        var acl = Xattr.Acl(Owner(6), U(1000), OwningGroup(4), Mask(4), Other(0));

        var translated = PosixAclTranslation.Translate(
            acl, FolderAccountNames.Unread("its tree gives one account two names"), Here(new Dictionary<string, uint> { ["alice"] = 1000 }));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(AclNotTranslated.NamesUnread, translated.NotTranslated);
        Assert.AreEqual(
            "names accounts by number, and its folder's names for them could not be used: its tree gives one account two names",
            translated.Why);
    }

    [TestMethod]
    public void AnAclThatNamesNobody_IsLeftAsItWas_WhateverTheFolderNames()
    {
        var acl = Xattr.Acl(Owner(6), OwningGroup(4), Mask(4), Other(0));

        var translated = PosixAclTranslation.Translate(acl, FolderAccountNames.None, Here());

        Assert.IsNull(translated.NotTranslated);
        CollectionAssert.AreEqual(acl, translated.Value);
    }

    [TestMethod]
    public void AFoldersNames_AreLookedUpByKindAndNumber()
    {
        var names = Names(User(1000, "alice"), Group(1000, "staff"));

        Assert.AreEqual("alice", names.NameOf(AccountNameKind.LinuxAccount, 1000));
        Assert.AreEqual("staff", names.NameOf(AccountNameKind.LinuxGroup, 1000));
        Assert.IsNull(names.NameOf(AccountNameKind.LinuxAccount, 1001));
        Assert.IsTrue(names.NamesAny);
        Assert.IsNull(names.Unreadable);
        Assert.IsFalse(FolderAccountNames.None.NamesAny);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void Writer_GivenItsFoldersNames_WritesTheAclTranslated_AndListsNothing()
    {
        var path = AclFile("translated.bin");
        var (metadata, names) = NamingThisAccount();

        var written = new MetadataWriter(Elsewhere()).Write(path, metadata, EntryKind.File, names);

        Assert.IsNull(written.Detail);
        Assert.IsTrue(written.Applied.HasFlag(CapturedMetadata.ExtendedAttributes));
        Assert.IsTrue(written.Applied.HasFlag(CapturedMetadata.PosixMode), "the group keeps the mask an ACL that came back gives it");
        CollectionAssert.AreEqual(
            Xattr.Acl(Owner(6), U(PosixAccount.UserId, 6), OwningGroup(4), G(PosixAccount.GroupId, 4), Mask(6), Other(0)),
            Xattr.Get(path, "system.posix_acl_access"));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void Writer_GivenNoNames_HoldsTheAclBack_AsItAlwaysDid()
    {
        var path = AclFile("held.bin");
        var (metadata, _) = NamingThisAccount();

        var written = new MetadataWriter(Elsewhere()).Write(path, metadata, EntryKind.File);

        Assert.IsNull(Xattr.Get(path, "system.posix_acl_access"));
        Assert.IsFalse(written.Applied.HasFlag(CapturedMetadata.ExtendedAttributes));
        Assert.AreEqual($"extended attribute(s) not applied: system.posix_acl_access ({Today})", written.Detail);
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Linux, "a POSIX ACL is an extended attribute on Linux")]
    [PlatformTrait(TestPlatforms.Linux)]
    [UnsupportedOSPlatform("windows")]
    public void Writer_GivenANameThisMachineDoesNotHave_HoldsTheAclBack_AndNamesIt()
    {
        var path = AclFile("unresolved.bin");
        var (metadata, _) = NamingThisAccount();
        var stranger = "no-such-account-" + Guid.NewGuid().ToString("n")[..12];

        var written = new MetadataWriter(Elsewhere()).Write(
            path, metadata, EntryKind.File, Names(User(54321, stranger), Group(54322, PosixAccount.GroupName(PosixAccount.GroupId)!)));

        Assert.IsNull(Xattr.Get(path, "system.posix_acl_access"));
        Assert.AreEqual(
            $"extended attribute(s) not applied: system.posix_acl_access (names account {stranger}, which this machine does not have)",
            written.Detail);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>This installation's local target, which did not capture what it restores.</summary>
    private static MetadataTarget Elsewhere() => MetadataTarget.ForLocalPlatform() with { CapturedHere = false };

    /// <summary>
    /// A file's metadata whose ACL grants uid 54321 and gid 54322, and a
    /// folder that names them as the account and group running the test.
    /// </summary>
    private static (EntryMetadata Metadata, FolderAccountNames Names) NamingThisAccount()
    {
        var user = PosixAccount.UserName(PosixAccount.UserId);
        var group = PosixAccount.GroupName(PosixAccount.GroupId);
        if (user is null || group is null)
        {
            Assert.Inconclusive("The account running the tests has no name here to translate by.");
        }

        var metadata = new EntryMetadata
        {
            ModifiedAt = 1_722_000_000_000,
            PosixMode = RwRwNone,
            ExtendedAttributes =
            [
                new ExtendedAttributeEntry(
                    "system.posix_acl_access"u8.ToArray(),
                    Xattr.Acl(Owner(6), U(54321, 6), OwningGroup(4), G(54322, 4), Mask(6), Other(0))),
            ],
        };

        return (metadata, Names(User(54321, user), Group(54322, group)));
    }

    /// <summary>A file to write an ACL onto, where the volume keeps them.</summary>
    [UnsupportedOSPlatform("windows")]
    private string AclFile(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        var probe = Path.Combine(_root, "probe-" + name);
        File.WriteAllBytes(probe, []);
        if (!ExtendedAttributes.TrySet(probe, "system.posix_acl_access", Xattr.Acl(Owner(6), OwningGroup(4), Mask(4), Other(0))))
        {
            Assert.Inconclusive("This volume keeps no POSIX ACL.");
        }

        return path;
    }
}
