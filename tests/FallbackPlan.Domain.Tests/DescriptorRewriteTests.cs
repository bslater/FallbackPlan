using System.Buffers.Binary;
using static FallbackPlan.TestSupport.SecurityDescriptors;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// A captured Windows security descriptor laid out again with some of its
/// SIDs replaced, as a restore that translates one by its folder's names
/// writes it (FR-RST-004;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §3, Amendment 7). Each SID the map names is replaced wherever the reader
/// finds an account: the owner, the group, and every entry of the DACL and
/// the audit list, an object entry past the GUIDs its flags say and a
/// callback entry before its condition. A SID may grow or shrink, so each
/// entry's size and each list's size are counted again, and everything else
/// is kept byte for byte: the control bits, each entry's flags and mask, each
/// list's revision and unused room, an object entry's GUIDs and a callback's
/// condition. A SID the map does not name is kept as it was, and what comes
/// out reads back as a descriptor naming the new SIDs. A descriptor that does
/// not read, a replacement that is no SID, and a list that would grow past
/// what its size can say give nothing.
/// </summary>
/// <remarks>
/// Held to descriptors built byte by byte (<c>TestSupport/SecurityDescriptors</c>):
/// a descriptor replaced is compared with the one the builder lays out with
/// the new SIDs, so every offset and size is checked, not only what reads.
/// Does not establish FR-RST-003: nothing here plans a restore.
/// </remarks>
[TestClass]
public sealed class DescriptorRewriteTests
{
    private const string Ana = "S-1-5-21-1-2-3-1001";
    private const string Ben = "S-1-5-21-1-2-3-1002";
    private const string None = "S-1-5-21-1-2-3-513";
    private const string Staff = "S-1-5-21-7-8-9-1010";
    private const string AnaHere = "S-1-5-21-7-8-9-1004";
    private const string LocalSystem = "S-1-5-18";
    private const string Everyone = "S-1-1-0";

    /// <summary>A SID of six sub-authorities, four bytes longer than <see cref="Ana"/>.</summary>
    private const string Longer = "S-1-5-21-7-8-9-10-1004";

    /// <summary>A SID of three sub-authorities, eight bytes shorter than <see cref="Ana"/>.</summary>
    private const string Shorter = "S-1-5-21-1004";

    private static Dictionary<string, string> Map(params (string From, string To)[] pairs) =>
        pairs.ToDictionary(pair => pair.From, pair => pair.To, StringComparer.Ordinal);

    [TestMethod]
    public void TheOwner_IsReplaced() =>
        CollectionAssert.AreEqual(
            Build(AnaHere, None, Acl(Ace(Allowed, 0, LocalSystem))),
            WindowsSecurityDescriptor.Replaced(Build(Ana, None, Acl(Ace(Allowed, 0, LocalSystem))), Map((Ana, AnaHere))));

    [TestMethod]
    public void TheGroup_IsReplaced() =>
        CollectionAssert.AreEqual(
            Build(LocalSystem, Staff, Acl(Ace(Allowed, 0, LocalSystem))),
            WindowsSecurityDescriptor.Replaced(Build(LocalSystem, None, Acl(Ace(Allowed, 0, LocalSystem))), Map((None, Staff))));

    [TestMethod]
    public void EachEntryOfTheDacl_IsReplaced_ItsFlagsAndMaskKept() =>
        CollectionAssert.AreEqual(
            Build(null, null, Acl(Ace(Allowed, Inherited, AnaHere, 0x1200A9), Ace(Denied, ObjectInherit, Staff, 0x10000), Ace(Allowed, 0, Everyone))),
            WindowsSecurityDescriptor.Replaced(
                Build(null, null, Acl(Ace(Allowed, Inherited, Ana, 0x1200A9), Ace(Denied, ObjectInherit, Ben, 0x10000), Ace(Allowed, 0, Everyone))),
                Map((Ana, AnaHere), (Ben, Staff))));

    [TestMethod]
    public void EachEntryOfTheAuditList_IsReplaced() =>
        CollectionAssert.AreEqual(
            Build(Ana, null, Acl(), AuditProtected, sacl: Acl(Ace(Audit, AuditSuccess, Staff, 0x10000), Ace(Audit, AuditSuccess, Everyone))),
            WindowsSecurityDescriptor.Replaced(
                Build(Ana, null, Acl(), AuditProtected, sacl: Acl(Ace(Audit, AuditSuccess, Ben, 0x10000), Ace(Audit, AuditSuccess, Everyone))),
                Map((Ben, Staff))));

    [TestMethod]
    public void ASidNamedInEveryPart_IsReplacedInEach() =>
        CollectionAssert.AreEqual(
            Build(AnaHere, AnaHere, Acl(Ace(Allowed, 0, AnaHere), Ace(Denied, 0, AnaHere)), sacl: Acl(Ace(Audit, AuditSuccess, AnaHere))),
            WindowsSecurityDescriptor.Replaced(
                Build(Ana, Ana, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ana)), sacl: Acl(Ace(Audit, AuditSuccess, Ana))),
                Map((Ana, AnaHere))));

    [TestMethod]
    public void ALongerSid_GrowsEachEntryAndListThatHoldsIt_AndMovesWhatFollows()
    {
        var captured = Build(Ana, None, Acl(Ace(Allowed, 0, Ana), Ace(Allowed, 0, LocalSystem)), sacl: Acl(Ace(Audit, AuditSuccess, Ana)));

        var replaced = WindowsSecurityDescriptor.Replaced(captured, Map((Ana, Longer)));

        CollectionAssert.AreEqual(
            Build(Longer, None, Acl(Ace(Allowed, 0, Longer), Ace(Allowed, 0, LocalSystem)), sacl: Acl(Ace(Audit, AuditSuccess, Longer))),
            replaced);
        Assert.AreEqual(captured.Length + (3 * 4), replaced!.Length, "four bytes more for each of the three places the SID is named");
    }

    [TestMethod]
    public void AShorterSid_ShrinksEachEntryAndListThatHoldsIt() =>
        CollectionAssert.AreEqual(
            Build(Shorter, None, Acl(Ace(Allowed, 0, LocalSystem), Ace(Denied, 0, Shorter)), sacl: Acl(Ace(Audit, AuditSuccess, Shorter))),
            WindowsSecurityDescriptor.Replaced(
                Build(Ana, None, Acl(Ace(Allowed, 0, LocalSystem), Ace(Denied, 0, Ana)), sacl: Acl(Ace(Audit, AuditSuccess, Ana))),
                Map((Ana, Shorter))));

    [TestMethod]
    public void AnObjectEntry_KeepsTheGuidsItsFlagsSay_AndItsSidIsReplacedPastThem()
    {
        var guids = new byte[4 + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(guids, 3);
        for (var i = 4; i < guids.Length; i++)
        {
            guids[i] = (byte)(0xA0 + i);
        }

        CollectionAssert.AreEqual(
            Build(null, null, Acl(Ace(AllowedObject, ContainerInherit, Sid(Longer), beforeSid: guids, mask: 0x130))),
            WindowsSecurityDescriptor.Replaced(
                Build(null, null, Acl(Ace(AllowedObject, ContainerInherit, Sid(Ana), beforeSid: guids, mask: 0x130))),
                Map((Ana, Longer))));
    }

    [TestMethod]
    public void ACallbackEntry_KeepsItsConditionAfterTheSid() =>
        CollectionAssert.AreEqual(
            Build(null, null, Acl(Ace(AllowedCallback, 0, Sid(Shorter), afterSid: "artx\0\0\0\u0001"u8.ToArray()))),
            WindowsSecurityDescriptor.Replaced(
                Build(null, null, Acl(Ace(AllowedCallback, 0, Sid(Ana), afterSid: "artx\0\0\0\u0001"u8.ToArray()))),
                Map((Ana, Shorter))));

    [TestMethod]
    public void TheControlBits_AListsRevision_AndItsUnusedRoom_AreKept()
    {
        // A DACL of revision 4, as one holding an object entry is, with
        // eight bytes of room after its last entry that its size counts.
        static byte[] Dacl(string sid)
        {
            var acl = Acl(Ace(Allowed, 0, sid));
            var roomy = new byte[acl.Length + 8];
            acl.CopyTo(roomy, 0);
            roomy[0] = 4;
            BinaryPrimitives.WriteUInt16LittleEndian(roomy.AsSpan(2), (ushort)roomy.Length);
            roomy[^1] = 0x5A;
            return roomy;
        }

        CollectionAssert.AreEqual(
            Build(Longer, null, Dacl(Longer), Protected),
            WindowsSecurityDescriptor.Replaced(Build(Ana, null, Dacl(Ana), Protected), Map((Ana, Longer))));
    }

    [TestMethod]
    public void ANullDacl_AndNoDacl_StayAsTheyWere()
    {
        CollectionAssert.AreEqual(
            Build(AnaHere, null, null),
            WindowsSecurityDescriptor.Replaced(Build(Ana, null, null), Map((Ana, AnaHere))),
            "a DACL said present with no list grants everyone everything");
        CollectionAssert.AreEqual(
            Build(AnaHere, null, null, daclPresent: false),
            WindowsSecurityDescriptor.Replaced(Build(Ana, null, null, daclPresent: false), Map((Ana, AnaHere))));
    }

    [TestMethod]
    public void ASidTheMapDoesNotName_IsKept_AndAMapNamingNothingHereChangesNothing()
    {
        var captured = Build(Ana, None, Acl(Ace(Allowed, 0, Ben), Ace(Allowed, 0, Everyone)), sacl: Acl(Ace(Audit, AuditSuccess, Ben)));

        CollectionAssert.AreEqual(captured, WindowsSecurityDescriptor.Replaced(captured, Map((Staff, AnaHere))));
        CollectionAssert.AreEqual(captured, WindowsSecurityDescriptor.Replaced(captured, Map()));
        CollectionAssert.AreEqual(
            Build(Ana, None, Acl(Ace(Allowed, 0, AnaHere), Ace(Allowed, 0, Everyone)), sacl: Acl(Ace(Audit, AuditSuccess, AnaHere))),
            WindowsSecurityDescriptor.Replaced(captured, Map((Ben, AnaHere))),
            "only the SID it names");
    }

    [TestMethod]
    public void WhatComesOut_ReadsBack_NamingTheNewSids()
    {
        var replaced = WindowsSecurityDescriptor.Replaced(
            Build(Ana, None, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ben)), Protected, sacl: Acl(Ace(Audit, AuditSuccess, Ben))),
            Map((Ana, Longer), (Ben, Shorter)));

        var read = WindowsSecurityDescriptor.Read(replaced);

        Assert.IsNotNull(read);
        Assert.AreEqual(Longer, read.Owner);
        Assert.AreEqual(None, read.Group);
        CollectionAssert.AreEqual(new[] { Longer, None, Shorter }, read.Accounts.ToArray());
        CollectionAssert.AreEqual(new[] { Shorter }, read.AuditedAccounts.ToArray());
        Assert.IsTrue(read.DaclProtected);
        Assert.IsTrue(read.SaclPresent);
    }

    [TestMethod]
    public void AListThatWouldGrowPastWhatItsSizeCanSay_GivesNothing()
    {
        // An entry whose condition fills its list to within seven bytes of
        // the most a list's size can say: a SID four bytes longer fits, and
        // one eight bytes longer does not.
        var condition = new byte[ushort.MaxValue - 7 - 8 - 8 - 28];
        var captured = Build(null, null, Acl(Ace(AllowedCallback, 0, Sid(Ana), afterSid: condition)));
        Assert.AreEqual(ushort.MaxValue - 7, BinaryPrimitives.ReadUInt16LittleEndian(captured.AsSpan(20 + 2)), "the premise");

        Assert.IsNotNull(WindowsSecurityDescriptor.Replaced(captured, Map((Ana, Longer))));
        Assert.IsNull(WindowsSecurityDescriptor.Replaced(captured, Map((Ana, "S-1-5-21-7-8-9-10-11-1004"))));
    }

    [TestMethod]
    public void ADescriptorThatDoesNotRead_OrAReplacementThatIsNoSid_GivesNothing()
    {
        Assert.IsNull(WindowsSecurityDescriptor.Replaced([1, 2, 3], Map((Ana, AnaHere))));
        var whole = Build(Ana, None, Acl(Ace(Allowed, 0, Ana)));
        Assert.IsNull(WindowsSecurityDescriptor.Replaced(whole.AsSpan(..^4), Map((Ana, AnaHere))), "cut short");
        Assert.IsNull(WindowsSecurityDescriptor.Replaced(whole, Map((Ana, "not a SID"))));
        Assert.IsNull(WindowsSecurityDescriptor.Replaced(whole, Map((Ana, "S-1-5-21-1-2-3-4-5-6-7-8-9-10-11-12-13-14-15-16"))), "sixteen sub-authorities");
    }

    [TestMethod]
    public void AnAuthorityPastThirtyTwoBits_IsReplacedByItsHexForm()
    {
        var wide = Sid(0x0000_1234_5678_9ABC, 21, 1001);
        var replaced = WindowsSecurityDescriptor.Replaced(
            Build(Ana, null, Acl(Ace(Allowed, 0, wide))), Map(("S-1-0x123456789ABC-21-1001", AnaHere)));

        CollectionAssert.AreEqual(Build(Ana, null, Acl(Ace(Allowed, 0, AnaHere))), replaced);
    }
}
