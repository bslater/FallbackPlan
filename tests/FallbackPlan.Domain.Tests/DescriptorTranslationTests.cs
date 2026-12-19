using static FallbackPlan.TestSupport.SecurityDescriptors;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// A Windows security descriptor naming accounts this machine does not know,
/// translated by the names its folder's tree gives them (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3, Amendment 7). Only a SID the machine does not know is translated: an
/// account of the capturing machine becomes this machine's account of that
/// name, and a domain's the account of that <c>DOMAIN\name</c>, each where
/// the name is one of its own sort here, a user or a computer for an account
/// and a group, an alias or a well-known group for a group, and a machine's
/// is this machine's own. A SID the machine knows is kept as captured,
/// whatever its folder calls it. The owner, the group and the DACL are all or
/// nothing: one that does not translate holds the descriptor back, and the
/// reason names it, where the folder names nobody, as a tree before format
/// 11 does, in the words a restore used before; where its names could not be
/// read; where it gives a SID no name; where a name is no account of its sort
/// here; and where two SIDs land on one account here. The audit list's
/// accounts are judged apart: one that does not translate holds back the
/// audit list alone and is named, and the rest is written translated. A
/// descriptor that names nothing the machine does not know is left as it
/// was, and no name is asked for.
/// </summary>
/// <remarks>
/// The machine's answers are stated: <see cref="Here"/> is what
/// <c>LookupAccountNameW</c> would say of each name on a machine whose
/// account domain is <see cref="NewMachine"/>, judged by the rule a restore
/// judges the platform's answer by (<see cref="WindowsAccountKinds.Resolved"/>).
/// Does not establish FR-RST-003: nothing here plans a restore.
/// </remarks>
[TestClass]
public sealed class DescriptorTranslationTests
{
    /// <summary>The capturing machine's account domain.</summary>
    private const string OldMachine = "S-1-5-21-1-2-3";

    /// <summary>This machine's account domain, which it calls <c>PC-NEW</c>.</summary>
    private const string NewMachine = "S-1-5-21-7-8-9";

    /// <summary>The domain CORP as it was captured.</summary>
    private const string OldCorp = "S-1-5-21-10-20-30";

    /// <summary>The domain CORP as this machine finds it, built again since.</summary>
    private const string NewCorp = "S-1-5-21-40-50-60";

    private const string Ana = OldMachine + "-1001";
    private const string Ben = OldMachine + "-1002";
    private const string Auditors = OldMachine + "-1010";
    private const string OldNone = OldMachine + "-513";
    private const string Dana = OldCorp + "-1105";
    private const string Staff = OldCorp + "-1200";

    private const string AnaHere = NewMachine + "-1004";
    private const string BenHere = NewMachine + "-1005";
    private const string AuditorsHere = NewMachine + "-1011";
    private const string NoneHere = NewMachine + "-513";
    private const string DanaHere = NewCorp + "-1105";
    private const string StaffHere = NewCorp + "-1200";

    private const string LocalSystem = "S-1-5-18";
    private const string Everyone = "S-1-1-0";
    private const uint FullControl = 0x1F01FF;
    private const uint Read = 0x120089;

    /// <summary>What this machine's lookup says of each name it is asked, by the name asked.</summary>
    private static readonly Dictionary<string, (string Sid, SidNameUse Use)> Directory = new(StringComparer.Ordinal)
    {
        [@"PC-NEW\ana"] = (AnaHere, SidNameUse.User),
        [@"PC-NEW\ben"] = (BenHere, SidNameUse.User),
        [@"PC-NEW\Auditors"] = (AuditorsHere, SidNameUse.Alias),
        [@"PC-NEW\None"] = (NoneHere, SidNameUse.Group),
        [@"CORP\dana"] = (DanaHere, SidNameUse.User),
        [@"CORP\staff"] = (StaffHere, SidNameUse.Group),
    };

    /// <summary>What the capturing machine's folder called each SID.</summary>
    private static readonly FolderAccountNames Named = Names(
        (AccountNameKind.WindowsMachineAccount, Ana, "ana"),
        (AccountNameKind.WindowsMachineAccount, Ben, "ben"),
        (AccountNameKind.WindowsMachineGroup, Auditors, "Auditors"),
        (AccountNameKind.WindowsMachineGroup, OldNone, "None"),
        (AccountNameKind.WindowsDomainAccount, Dana, @"CORP\dana"),
        (AccountNameKind.WindowsDomainGroup, Staff, @"CORP\staff"));

    /// <summary>Whether this machine knows a SID: its own, the new domain's and the built-in ones.</summary>
    private static bool Knows(string sid) =>
        sid.StartsWith(NewMachine + "-", StringComparison.Ordinal)
        || sid.StartsWith(NewCorp + "-", StringComparison.Ordinal)
        || (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && sid != "S-1-5-32-999");

    private static FolderAccountNames Names(params (AccountNameKind Kind, string Sid, string Name)[] names) =>
        FolderAccountNames.Of(names.Select(name => AccountName.Windows(name.Kind, Sid(name.Sid), name.Name)));

    /// <summary>
    /// The SID a name has on this machine as a restore asks it: an account of
    /// the capturing machine as one of this machine's account domain, a
    /// domain's by its <c>DOMAIN\name</c>, and the answer held to the sort
    /// the folder named.
    /// </summary>
    private static Func<AccountNameKind, string, string?> Here(IReadOnlyDictionary<string, (string Sid, SidNameUse Use)>? directory = null) =>
        (kind, name) => (directory ?? Directory).TryGetValue(
            kind is AccountNameKind.WindowsMachineAccount or AccountNameKind.WindowsMachineGroup ? @"PC-NEW\" + name : name, out var found)
            ? WindowsAccountKinds.Resolved(kind, Sid(found.Sid), found.Use, Sid(NewMachine))
            : null;

    private static DescriptorTranslation Translate(byte[] descriptor, FolderAccountNames? names = null, Func<AccountNameKind, string, string?>? resolve = null) =>
        WindowsDescriptorTranslation.Translate(descriptor, names ?? Named, Knows, resolve ?? Here());

    [TestMethod]
    public void ADescriptorNamingOnlyAccountsThisMachineKnows_IsLeftAsItWas_AndNoNameIsAsked()
    {
        var descriptor = Build(AnaHere, NoneHere, Acl(Ace(Allowed, 0, AnaHere, FullControl), Ace(Allowed, 0, LocalSystem)), sacl: Acl(Ace(Audit, AuditSuccess, Everyone)));

        var translated = WindowsDescriptorTranslation.Translate(
            descriptor, Named, Knows, (_, name) => throw new AssertFailedException($"asked for {name}"));

        Assert.IsNull(translated.NotTranslated);
        Assert.IsNull(translated.AuditNotTranslated);
        Assert.IsNull(translated.Why);
        CollectionAssert.AreEqual(descriptor, translated.Value);
        Assert.AreEqual(AnaHere, translated.Read?.Owner);
    }

    [TestMethod]
    public void EachAccountThisMachineDoesNotKnow_BecomesTheAccountItsNameHasHere_InEveryPart()
    {
        var descriptor = Build(
            Ana, OldNone,
            Acl(
                Ace(Allowed, 0, Ana, FullControl),
                Ace(Denied, Inherited, Ben, 0x10000),
                Ace(Allowed, 0, Dana, Read),
                Ace(Allowed, ObjectInherit, Staff, Read),
                Ace(Allowed, 0, LocalSystem, FullControl)),
            Protected,
            sacl: Acl(Ace(Audit, AuditSuccess, Auditors)));

        var translated = Translate(descriptor);

        Assert.IsNull(translated.NotTranslated, translated.Why);
        Assert.IsNull(translated.AuditNotTranslated, translated.AuditWhy);
        CollectionAssert.AreEqual(
            Build(
                AnaHere, NoneHere,
                Acl(
                    Ace(Allowed, 0, AnaHere, FullControl),
                    Ace(Denied, Inherited, BenHere, 0x10000),
                    Ace(Allowed, 0, DanaHere, Read),
                    Ace(Allowed, ObjectInherit, StaffHere, Read),
                    Ace(Allowed, 0, LocalSystem, FullControl)),
                Protected,
                sacl: Acl(Ace(Audit, AuditSuccess, AuditorsHere))),
            translated.Value);
        Assert.AreEqual(AnaHere, translated.Read?.Owner);
        CollectionAssert.AreEqual(new[] { AuditorsHere }, translated.Read?.AuditedAccounts.ToArray());
    }

    [TestMethod]
    public void AnAccountThisMachineKnows_IsKeptAsCaptured_ThoughItsFolderNamesIt()
    {
        // The folder names DanaHere "ben", whose name is another account here.
        var descriptor = Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Allowed, 0, DanaHere)));
        var names = Names((AccountNameKind.WindowsMachineAccount, Ana, "ana"), (AccountNameKind.WindowsDomainAccount, DanaHere, "ben"));

        var translated = Translate(descriptor, names);

        Assert.IsNull(translated.NotTranslated, translated.Why);
        CollectionAssert.AreEqual(Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere), Ace(Allowed, 0, DanaHere))), translated.Value);
    }

    [TestMethod]
    public void AFolderThatNamesNoWindowsAccount_HoldsTheDescriptorBack_InTheWordsARestoreUsedBefore()
    {
        var descriptor = Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Allowed, 0, LocalSystem), Ace(Allowed, 0, Ben)));
        var linuxOnly = FolderAccountNames.Of([AccountName.Posix(AccountNameKind.LinuxAccount, 1000, "ana")]);

        foreach (var names in new[] { FolderAccountNames.None, linuxOnly })
        {
            var translated = Translate(descriptor, names);

            Assert.IsNull(translated.Value);
            Assert.AreEqual(DescriptorNotTranslated.NoNames, translated.NotTranslated);
            CollectionAssert.AreEqual(new[] { Ana, Ben }, translated.Accounts.ToArray());
            Assert.AreEqual($"it names {Ana}, {Ben}, which this machine does not know", translated.Why);
        }
    }

    [TestMethod]
    public void AFolderWhoseNamesCouldNotBeRead_HoldsItBack_AndSaysWhy()
    {
        var translated = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana))), FolderAccountNames.Unread("its tree would not read"));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.NamesUnread, translated.NotTranslated);
        Assert.AreEqual(
            "it names accounts this machine does not know, and its folder's names for them could not be used: its tree would not read",
            translated.Why);
    }

    [TestMethod]
    public void AnAccountItsFolderDoesNotName_HoldsItBack_NamedByItsSid()
    {
        // S-1-5-32-999 is no SID a folder names, and this machine does not
        // know it either.
        var descriptor = Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Allowed, 0, "S-1-5-32-999"), Ace(Denied, 0, Ben)));

        var translated = Translate(descriptor, Names((AccountNameKind.WindowsMachineAccount, Ana, "ana")));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Unnamed, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "S-1-5-32-999", Ben }, translated.Accounts.ToArray());
        Assert.AreEqual($"it names S-1-5-32-999, {Ben}, which this machine does not know and its folder does not name", translated.Why);
    }

    [TestMethod]
    public void ANameThisMachineDoesNotHave_HoldsItBack_AndNamesIt()
    {
        var descriptor = Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Allowed, 0, Ben), Ace(Allowed, 0, Staff)));
        var names = Names(
            (AccountNameKind.WindowsMachineAccount, Ana, "ana"),
            (AccountNameKind.WindowsMachineAccount, Ben, "ben-gone"),
            (AccountNameKind.WindowsDomainGroup, Staff, @"CORP\gone"));

        var translated = Translate(descriptor, names);

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Unresolved, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "account ben-gone", @"group CORP\gone" }, translated.Accounts.ToArray());
        Assert.AreEqual(@"it names account ben-gone, group CORP\gone, which this machine does not have", translated.Why);
    }

    [TestMethod]
    public void ANameOfAnotherSortHere_DoesNotResolve()
    {
        // The capturing machine's account "Auditors" is a group here, and its
        // group "ana" an account.
        foreach (var (kind, sid, name, described) in new[]
        {
            (AccountNameKind.WindowsMachineAccount, Ben, "Auditors", "account Auditors"),
            (AccountNameKind.WindowsMachineGroup, Auditors, "ana", "group ana"),
            (AccountNameKind.WindowsDomainGroup, Staff, @"CORP\dana", @"group CORP\dana"),
            (AccountNameKind.WindowsDomainAccount, Dana, @"CORP\staff", @"account CORP\staff"),
        })
        {
            var translated = Translate(Build(null, null, Acl(Ace(Allowed, 0, sid))), Names((kind, sid, name)));

            Assert.AreEqual(DescriptorNotTranslated.Unresolved, translated.NotTranslated, described);
            Assert.AreEqual(described, Assert.ContainsSingle(translated.Accounts));
        }
    }

    [TestMethod]
    public void AMachinesAccount_ResolvesOnlyToOneOfThisMachinesOwn_AndADomainsToOneOfAnyDomain()
    {
        var directory = new Dictionary<string, (string Sid, SidNameUse Use)>(Directory, StringComparer.Ordinal)
        {
            // A lookup that answered with a domain's account for a name of
            // this machine's, and a domain's account that is this machine's
            // own, as one on a domain controller is.
            [@"PC-NEW\carl"] = (NewCorp + "-1300", SidNameUse.User),
            [@"CORP\dc-ana"] = (NewMachine + "-1020", SidNameUse.User),
        };
        var names = Names(
            (AccountNameKind.WindowsMachineAccount, Ana, "carl"),
            (AccountNameKind.WindowsDomainAccount, Dana, @"CORP\dc-ana"));

        Assert.AreEqual(
            DescriptorNotTranslated.Unresolved,
            Translate(Build(null, null, Acl(Ace(Allowed, 0, Ana))), names, Here(directory)).NotTranslated);
        CollectionAssert.AreEqual(
            Build(null, null, Acl(Ace(Allowed, 0, NewMachine + "-1020"))),
            Translate(Build(null, null, Acl(Ace(Allowed, 0, Dana))), names, Here(directory)).Value);
    }

    [TestMethod]
    public void TwoAccountsWhoseNamesAreOneAccountHere_HoldItBack_AndNameBoth()
    {
        // ben is another name of ana's account here.
        var directory = new Dictionary<string, (string Sid, SidNameUse Use)>(Directory, StringComparer.Ordinal)
        {
            [@"PC-NEW\ben"] = (AnaHere, SidNameUse.User),
        };

        var translated = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ben))), resolve: Here(directory));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.NotTranslated);
        CollectionAssert.AreEqual(new[] { "account ana", "account ben" }, translated.Accounts.ToArray());
        Assert.AreEqual("it names account ana, account ben, which are one account on this machine", translated.Why);
    }

    [TestMethod]
    public void TwoAccountsTheFolderGivesOneName_HoldItBack()
    {
        var names = Names((AccountNameKind.WindowsMachineAccount, Ana, "ana"), (AccountNameKind.WindowsMachineAccount, Ben, "ana"));

        var translated = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ben))), names);

        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.NotTranslated);
        Assert.AreEqual("account ana", Assert.ContainsSingle(translated.Accounts));
        Assert.AreEqual("it names account ana by two SIDs, which are one account on this machine", translated.Why);
    }

    [TestMethod]
    public void ThreeSidsTheFolderGivesOneName_SayHowMany()
    {
        const string Third = OldMachine + "-1003";
        const string ThirdGroup = OldMachine + "-1011";
        var accounts = Names(
            (AccountNameKind.WindowsMachineAccount, Ana, "ana"),
            (AccountNameKind.WindowsMachineAccount, Ben, "ana"),
            (AccountNameKind.WindowsMachineAccount, Third, "ana"));
        var groups = Names(
            (AccountNameKind.WindowsMachineGroup, Auditors, "Auditors"),
            (AccountNameKind.WindowsMachineGroup, OldNone, "Auditors"),
            (AccountNameKind.WindowsMachineGroup, ThirdGroup, "Auditors"));

        var account = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ben), Ace(Allowed, 0, Third))), accounts);
        var group = Translate(Build(null, OldNone, Acl(Ace(Allowed, 0, Auditors), Ace(Allowed, 0, ThirdGroup))), groups);

        Assert.AreEqual("it names account ana by 3 SIDs, which are one account on this machine", account.Why);
        Assert.AreEqual("it names group Auditors by 3 SIDs, which are one group on this machine", group.Why);
    }

    [TestMethod]
    public void AnAccountWhoseNameIsOneTheDescriptorAlreadyGrants_HoldsItBack()
    {
        // The DACL grants AnaHere, which this machine knows, and Ana, whose
        // name is AnaHere's: the two would be one entry's account.
        var translated = Translate(Build(null, null, Acl(Ace(Allowed, 0, Ana, Read), Ace(Denied, 0, AnaHere, 0x10000))));

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.NotTranslated);
        Assert.AreEqual($"it names account ana, {AnaHere}, which are one account on this machine", translated.Why);
    }

    [TestMethod]
    public void TwoGroupsWhoseNamesAreOneGroupHere_SaySo()
    {
        var names = Names((AccountNameKind.WindowsMachineGroup, Auditors, "Auditors"), (AccountNameKind.WindowsMachineGroup, OldNone, "Auditors"));

        var translated = Translate(Build(null, OldNone, Acl(Ace(Allowed, 0, Auditors))), names);

        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.NotTranslated);
        Assert.AreEqual("it names group Auditors by two SIDs, which are one group on this machine", translated.Why);
    }

    [TestMethod]
    public void TwoGroupsWhoseNamesAreOneGroupHere_HoldItBack_AndNameBoth()
    {
        // None is another name of the Auditors group here.
        var directory = new Dictionary<string, (string Sid, SidNameUse Use)>(Directory, StringComparer.Ordinal)
        {
            [@"PC-NEW\None"] = (AuditorsHere, SidNameUse.Alias),
        };

        var translated = Translate(Build(null, OldNone, Acl(Ace(Allowed, 0, Auditors))), resolve: Here(directory));

        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.NotTranslated);
        Assert.AreEqual("it names group None, group Auditors, which are one group on this machine", translated.Why);
    }

    [TestMethod]
    public void AnAuditedAccountThatDoesNotTranslate_HoldsBackTheAuditListAlone_AndTheRestIsTranslated()
    {
        var names = Names((AccountNameKind.WindowsMachineAccount, Ana, "ana"), (AccountNameKind.WindowsMachineAccount, Ben, "ben-gone"));
        var descriptor = Build(Ana, null, Acl(Ace(Allowed, 0, Ana)), sacl: Acl(Ace(Audit, AuditSuccess, Ben)));

        var translated = Translate(descriptor, names);

        Assert.IsNull(translated.NotTranslated, translated.Why);
        Assert.AreEqual(DescriptorNotTranslated.Unresolved, translated.AuditNotTranslated);
        Assert.AreEqual("account ben-gone", Assert.ContainsSingle(translated.AuditAccounts));
        Assert.AreEqual("it names account ben-gone, which this machine does not have", translated.AuditWhy);
        CollectionAssert.AreEqual(Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, Ben))), translated.Value);
        Assert.AreEqual(AnaHere, translated.Read?.Owner);
    }

    [TestMethod]
    public void AnAuditedAccount_GivenNoNames_HoldsBackTheAuditListAlone_InTheWordsARestoreUsedBefore()
    {
        var descriptor = Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, Ben)));

        var translated = Translate(descriptor, FolderAccountNames.None);

        Assert.IsNull(translated.NotTranslated, translated.Why);
        Assert.AreEqual(DescriptorNotTranslated.NoNames, translated.AuditNotTranslated);
        Assert.AreEqual($"it names {Ben}, which this machine does not know", translated.AuditWhy);
        CollectionAssert.AreEqual(descriptor, translated.Value);
    }

    [TestMethod]
    public void AnAuditedAccountLandingOnAnAccountTheRestNames_HoldsBackTheAuditListAlone()
    {
        // Ben's name is AnaHere's here, and the DACL already grants AnaHere.
        var names = Names((AccountNameKind.WindowsMachineAccount, Ben, "ana"));

        var translated = Translate(Build(null, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, Ben))), names);

        Assert.IsNull(translated.NotTranslated, translated.Why);
        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.AuditNotTranslated);
        Assert.AreEqual($"it names account ana, {AnaHere}, which are one account on this machine", translated.AuditWhy);
    }

    [TestMethod]
    public void AnAccountTheRestTranslates_LandingOnOneTheAuditListAudits_HoldsBackTheAuditListAlone()
    {
        // Ana becomes AnaHere, which the audit list already audits.
        var translated = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana)), sacl: Acl(Ace(Audit, AuditSuccess, AnaHere))));

        Assert.IsNull(translated.NotTranslated, translated.Why);
        Assert.AreEqual(DescriptorNotTranslated.Shared, translated.AuditNotTranslated);
        Assert.AreEqual($"it names account ana, {AnaHere}, which are one account on this machine", translated.AuditWhy);
        CollectionAssert.AreEqual(Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, AnaHere))), translated.Value);
    }

    [TestMethod]
    public void AListThatWouldGrowTooLargeWithThisMachinesAccounts_HoldsBackWhatItIsIn()
    {
        // CORP's accounts here carry two sub-authorities more than they did, and
        // a condition fills the list to within seven bytes of the most a
        // list's size can say.
        var directory = new Dictionary<string, (string Sid, SidNameUse Use)>(Directory, StringComparer.Ordinal)
        {
            [@"CORP\dana"] = (NewCorp + "-70-80-1105", SidNameUse.User),
        };
        var condition = new byte[ushort.MaxValue - 7 - 8 - 8 - 28];
        var full = Acl(Ace(AllowedCallback, 0, Sid(Dana), afterSid: condition));

        var rest = Translate(Build(null, null, full), resolve: Here(directory));
        Assert.IsNull(rest.Value);
        Assert.AreEqual(DescriptorNotTranslated.TooLarge, rest.NotTranslated);
        Assert.Contains("larger than a list may be", rest.Why!, StringComparison.Ordinal);

        var audited = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana)), sacl: full), resolve: Here(directory));
        Assert.IsNull(audited.NotTranslated, audited.Why);
        Assert.AreEqual(DescriptorNotTranslated.TooLarge, audited.AuditNotTranslated);
        Assert.AreEqual(AnaHere, audited.Read?.Owner, "the rest is written translated");
    }

    [TestMethod]
    public void TheRestHeldBack_HoldsBackTheWholeDescriptor_ThoughItsAuditListWouldTranslate()
    {
        var names = Names((AccountNameKind.WindowsMachineAccount, Ana, "ana-gone"), (AccountNameKind.WindowsMachineGroup, Auditors, "Auditors"));

        var translated = Translate(Build(Ana, null, Acl(Ace(Allowed, 0, Ana)), sacl: Acl(Ace(Audit, AuditSuccess, Auditors))), names);

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Unresolved, translated.NotTranslated);
        Assert.AreEqual("it names account ana-gone, which this machine does not have", translated.Why);
    }

    [TestMethod]
    public void AnAuditedAccount_Translates_WhereTheRestNeedsNothing()
    {
        var translated = Translate(Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, Auditors))));

        Assert.IsNull(translated.NotTranslated);
        Assert.IsNull(translated.AuditNotTranslated, translated.AuditWhy);
        CollectionAssert.AreEqual(Build(AnaHere, null, Acl(Ace(Allowed, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, AuditorsHere))), translated.Value);
    }

    [TestMethod]
    public void ADescriptorThatDoesNotRead_IsHeldBack_AndSaysSo()
    {
        var translated = Translate([1, 2, 3]);

        Assert.IsNull(translated.Value);
        Assert.AreEqual(DescriptorNotTranslated.Unread, translated.NotTranslated);
        Assert.AreEqual("it does not read as one", translated.Why);
    }

    [TestMethod]
    [DataRow(SidNameUse.User, AccountNameKind.WindowsMachineAccount)]
    [DataRow(SidNameUse.Computer, AccountNameKind.WindowsMachineAccount)]
    [DataRow(SidNameUse.Group, AccountNameKind.WindowsMachineGroup)]
    [DataRow(SidNameUse.Alias, AccountNameKind.WindowsMachineGroup)]
    [DataRow(SidNameUse.WellKnownGroup, AccountNameKind.WindowsMachineGroup)]
    public void ALookupsAnswer_ResolvesOnlyANameOfItsOwnSort(SidNameUse use, AccountNameKind sort)
    {
        var other = sort == AccountNameKind.WindowsMachineAccount ? AccountNameKind.WindowsMachineGroup : AccountNameKind.WindowsMachineAccount;
        var domains = sort == AccountNameKind.WindowsMachineAccount ? AccountNameKind.WindowsDomainAccount : AccountNameKind.WindowsDomainGroup;
        var domainsOther = sort == AccountNameKind.WindowsMachineAccount ? AccountNameKind.WindowsDomainGroup : AccountNameKind.WindowsDomainAccount;

        Assert.AreEqual(AnaHere, WindowsAccountKinds.Resolved(sort, Sid(AnaHere), use, Sid(NewMachine)));
        Assert.AreEqual(DanaHere, WindowsAccountKinds.Resolved(domains, Sid(DanaHere), use, Sid(NewMachine)));
        Assert.AreEqual(AnaHere, WindowsAccountKinds.Resolved(domains, Sid(AnaHere), use, Sid(NewMachine)), "a domain's name may be this machine's own");
        Assert.IsNull(WindowsAccountKinds.Resolved(other, Sid(AnaHere), use, Sid(NewMachine)));
        Assert.IsNull(WindowsAccountKinds.Resolved(domainsOther, Sid(DanaHere), use, Sid(NewMachine)));
        Assert.IsNull(WindowsAccountKinds.Resolved(sort, Sid(DanaHere), use, Sid(NewMachine)), "a machine's name is this machine's own");
        Assert.IsNull(WindowsAccountKinds.Resolved(sort, Sid(AnaHere), use, []), "a machine with no account domain owns no SID");
    }

    [TestMethod]
    [DataRow(SidNameUse.Domain)]
    [DataRow(SidNameUse.DeletedAccount)]
    [DataRow(SidNameUse.Invalid)]
    [DataRow(SidNameUse.Unknown)]
    [DataRow(SidNameUse.Label)]
    [DataRow(SidNameUse.LogonSession)]
    public void ALookupsAnswerOfNoAccountOrGroup_ResolvesNothing(SidNameUse use)
    {
        foreach (var kind in new[]
        {
            AccountNameKind.WindowsMachineAccount, AccountNameKind.WindowsMachineGroup,
            AccountNameKind.WindowsDomainAccount, AccountNameKind.WindowsDomainGroup,
        })
        {
            Assert.IsNull(WindowsAccountKinds.Resolved(kind, Sid(AnaHere), use, Sid(NewMachine)), kind.ToString());
        }
    }

    [TestMethod]
    public void ALookupsAnswer_ThatNoFolderWouldName_OrForALinuxName_ResolvesNothing()
    {
        Assert.IsNull(WindowsAccountKinds.Resolved(AccountNameKind.WindowsDomainGroup, Sid("S-1-5-32-544"), SidNameUse.Alias, Sid(NewMachine)));
        Assert.IsNull(WindowsAccountKinds.Resolved(AccountNameKind.WindowsDomainGroup, Sid("S-1-1-0"), SidNameUse.WellKnownGroup, Sid(NewMachine)));
        Assert.IsNull(WindowsAccountKinds.Resolved(AccountNameKind.LinuxAccount, Sid(AnaHere), SidNameUse.User, Sid(NewMachine)));
    }

    [TestMethod]
    public void AFoldersWindowsNames_AreLookedUpBySid_AndItsLinuxNamesAsBefore()
    {
        var names = FolderAccountNames.Of(
        [
            AccountName.Posix(AccountNameKind.LinuxAccount, 1000, "alice"),
            AccountName.Windows(AccountNameKind.WindowsMachineAccount, Sid(Ana), "ana"),
            AccountName.Windows(AccountNameKind.WindowsDomainGroup, Sid(Staff), @"CORP\staff"),
        ]);

        Assert.AreEqual((AccountNameKind.WindowsMachineAccount, "ana"), names.NameOf(Ana));
        Assert.AreEqual((AccountNameKind.WindowsDomainGroup, @"CORP\staff"), names.NameOf(Staff));
        Assert.IsNull(names.NameOf(Ben));
        Assert.AreEqual("alice", names.NameOf(AccountNameKind.LinuxAccount, 1000));
        Assert.IsTrue(names.NamesAny);
        Assert.IsTrue(names.NamesAnyWindowsAccount);

        var windowsOnly = FolderAccountNames.Of([AccountName.Windows(AccountNameKind.WindowsMachineAccount, Sid(Ana), "ana")]);
        Assert.IsFalse(windowsOnly.NamesAny, "it names no Linux account");
        Assert.IsTrue(windowsOnly.NamesAnyWindowsAccount);
        Assert.IsFalse(FolderAccountNames.None.NamesAnyWindowsAccount);
        Assert.IsFalse(FolderAccountNames.Unread("its tree would not read").NamesAnyWindowsAccount);
    }

    [TestMethod]
    public void ALinuxAcl_WhoseFolderNamesOnlyWindowsAccounts_IsHeldBackAsBefore()
    {
        var acl = TestSupport.Xattr.Acl(
            (TestSupport.Xattr.AclUserObject, 6, TestSupport.Xattr.AclUndefinedId),
            (TestSupport.Xattr.AclUser, 6, 54321),
            (TestSupport.Xattr.AclGroupObject, 4, TestSupport.Xattr.AclUndefinedId),
            (TestSupport.Xattr.AclMask, 6, TestSupport.Xattr.AclUndefinedId),
            (TestSupport.Xattr.AclOther, 0, TestSupport.Xattr.AclUndefinedId));

        var translated = PosixAclTranslation.Translate(
            acl, FolderAccountNames.Of([AccountName.Windows(AccountNameKind.WindowsMachineAccount, Sid(Ana), "ana")]), (_, _) => 1000);

        Assert.AreEqual(AclNotTranslated.NoNames, translated.NotTranslated);
    }

    [TestMethod]
    public void OffWindows_NoNameResolves()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.IsNull(WindowsAccounts.Resolve(AccountNameKind.WindowsMachineAccount, "no-such-account-" + Guid.NewGuid().ToString("n")[..12]));
            return;
        }

        Assert.IsNull(WindowsAccounts.Resolve(AccountNameKind.WindowsMachineAccount, "root"));
        Assert.IsNull(WindowsAccounts.Resolve(AccountNameKind.WindowsDomainGroup, @"CORP\staff"));
        Assert.IsNull(MetadataTarget.ForLocalPlatform().ResolveAccount(AccountNameKind.WindowsMachineGroup, "root"));
    }
}
