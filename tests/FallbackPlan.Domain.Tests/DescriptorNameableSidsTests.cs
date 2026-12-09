using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using static FallbackPlan.TestSupport.SecurityDescriptors;

namespace FallbackPlan.Domain.Tests;

/// <summary>
/// Which SIDs an entry's Windows security descriptor names that a format-11
/// tree names in key 6 (FR-MAN-003;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §2): its owner, its group, and each account its DACL allows or denies and
/// its audit list audits, where the SID is of the form <c>S-1-5-21-…</c>,
/// in binary form, each once, sorted by its raw bytes as key 6 sorts them.
/// A built-in or well-known SID, which means the same on every machine, is
/// not among them. A descriptor that does not read as a restore reads it,
/// an ACE of a kind whose account the reader cannot find among them, names
/// nothing, and none of it throws.
/// </summary>
/// <remarks>Does not establish FR-RST-004: nothing here writes a descriptor back.</remarks>
[TestClass]
public sealed class DescriptorNameableSidsTests
{
    private const string Ana = "S-1-5-21-1-2-3-1001";
    private const string None = "S-1-5-21-1-2-3-513";
    private const string Dana = "S-1-5-21-10-20-30-1105";
    private const string Eve = "S-1-5-21-10-20-30-1106";
    private const string Fay = "S-1-5-21-10-20-30-1107";
    private const string DomainUsers = "S-1-5-21-10-20-30-513";

    private static EntryMetadata With(byte[]? descriptor) =>
        new() { ModifiedAt = 1_722_000_000_000, WindowsSecurityDescriptor = descriptor };

    private static string[] NamedIn(byte[]? descriptor) =>
        [.. MetadataRules.NameableSidsOf(With(descriptor)).Select(Text)];

    /// <summary>A SID's string form, read back from its bytes, so a failure names it.</summary>
    private static string Text(byte[] sid)
    {
        ulong authority = 0;
        for (var i = 2; i < 8; i++)
        {
            authority = (authority << 8) | sid[i];
        }

        var text = new StringBuilder("S-1-").Append(authority.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < sid[1]; i++)
        {
            text.Append('-').Append(BinaryPrimitives.ReadUInt32LittleEndian(sid.AsSpan(8 + (4 * i))).ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    [TestMethod]
    public void TheOwner_IsNamed() =>
        CollectionAssert.AreEqual(new[] { Ana }, NamedIn(Build(Ana, null, Acl())));

    [TestMethod]
    public void TheGroup_IsNamed() =>
        CollectionAssert.AreEqual(new[] { None }, NamedIn(Build(null, None, Acl())));

    [TestMethod]
    public void EachAccountTheDaclAllowsOrDenies_IsNamed() =>
        CollectionAssert.AreEqual(
            new[] { Dana, Eve },
            NamedIn(Build(null, null, Acl(Ace(Allowed, 0, Dana), Ace(Denied, Inherited, Eve)))));

    [TestMethod]
    public void EachAccountTheAuditListAudits_IsNamed() =>
        CollectionAssert.AreEqual(
            new[] { Fay },
            NamedIn(Build(null, null, Acl(), sacl: Acl(Ace(Audit, AuditSuccess, Fay)))));

    [TestMethod]
    public void AnObjectAceAndACallbackAce_NameTheAccountPastWhatTheyCarry()
    {
        var guids = new byte[4 + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(guids, 3);
        Array.Fill(guids, (byte)0xEE, 4, 32);

        CollectionAssert.AreEqual(
            new[] { Dana, Eve },
            NamedIn(Build(null, null, Acl(
                Ace(AllowedObject, 0, Sid(Dana), beforeSid: guids),
                Ace(AllowedCallback, 0, Sid(Eve), afterSid: "artx"u8.ToArray())))));
    }

    [TestMethod]
    public void EveryPart_IsNamedTogether_SortedByTheSidsRawBytes()
    {
        var descriptor = Build(
            Ana, None,
            Acl(Ace(Allowed, 0, Dana), Ace(Denied, 0, Eve), Ace(Allowed, Inherited, DomainUsers)),
            sacl: Acl(Ace(Audit, AuditSuccess, Fay)));

        // 513 is 01 02 00 00 as a SID holds it and 1001 is E9 03 00 00, so
        // the machine's group sorts before its account, and the machine's
        // sub-authorities 1-2-3 before the domain's 10-20-30.
        CollectionAssert.AreEqual(new[] { None, Ana, DomainUsers, Dana, Eve, Fay }, NamedIn(descriptor));
    }

    [TestMethod]
    public void TheRawByteOrder_IsNeitherTheNumbersNorTheText()
    {
        // 1280 is 00 05 00 00, so it sorts before 1001 (E9 03 00 00), whose
        // number and text are both lower; a SID of fewer sub-authorities sorts
        // before one of more, its count being its second byte.
        const string Higher = "S-1-5-21-1-2-3-1280";
        const string Shorter = "S-1-5-21-7-8-9";

        CollectionAssert.AreEqual(
            new[] { Shorter, Higher, Ana },
            NamedIn(Build(Ana, null, Acl(Ace(Allowed, 0, Higher), Ace(Allowed, 0, Shorter)))));
    }

    [TestMethod]
    public void AnAccountNamedInEveryPart_IsNamedOnce() =>
        CollectionAssert.AreEqual(
            new[] { Ana },
            NamedIn(Build(
                Ana, Ana, Acl(Ace(Allowed, 0, Ana), Ace(Denied, 0, Ana), Ace(Allowed, Inherited, Ana)),
                sacl: Acl(Ace(Audit, AuditSuccess, Ana)))));

    [TestMethod]
    public void ABuiltInOrWellKnownSid_IsNotNamed()
    {
        // LocalSystem, Administrators, Everyone, an app container, a service,
        // Authenticated Users and Creator Owner mean the same on every machine.
        var descriptor = Build(
            "S-1-5-32-544", "S-1-5-18",
            Acl(
                Ace(Allowed, 0, "S-1-1-0"),
                Ace(Allowed, 0, "S-1-15-2-1"),
                Ace(Allowed, 0, "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"),
                Ace(Allowed, 0, "S-1-5-11"),
                Ace(Allowed, Inherited, "S-1-3-0"),
                Ace(Allowed, 0, Dana),
                Ace(Allowed, 0, "S-1-5-32-545")),
            sacl: Acl(Ace(Audit, AuditSuccess, "S-1-1-0")));

        CollectionAssert.AreEqual(new[] { Dana }, NamedIn(descriptor));
    }

    [TestMethod]
    public void AnAuthorityOtherThanFive_WithATwentyOne_IsNotNamed() =>
        Assert.IsEmpty(NamedIn(Build(null, null, Acl(Ace(Allowed, 0, Sid(16, 21, 1, 2, 3, 1001))))));

    [TestMethod]
    public void NoDescriptor_NamesNothing()
    {
        Assert.IsEmpty(NamedIn(null));
        Assert.IsEmpty(NamedIn([]));
    }

    [TestMethod]
    public void ADescriptorThatDoesNotRead_NamesNothing_AndNothingThrows()
    {
        var whole = Build(Ana, None, Acl(Ace(Allowed, 0, Dana)), sacl: Acl(Ace(Audit, AuditSuccess, Fay)));
        var dacl = (int)BinaryPrimitives.ReadUInt32LittleEndian(whole.AsSpan(16));
        var sacl = (int)BinaryPrimitives.ReadUInt32LittleEndian(whole.AsSpan(12));

        foreach (var (what, bytes) in new (string, byte[])[]
        {
            ("a header cut short", whole[..19]),
            ("a descriptor that is not self-relative", Changed(whole, 3, 0x00)),
            ("cut short in its audit list", whole[..^4]),
            ("a DACL entry of a kind whose account the reader cannot find", Changed(whole, dacl + 8, 0x03)),
            ("an audit entry of a kind whose account the reader cannot find", Changed(whole, sacl + 8, 0x14)),
            ("an owner that claims more sub-authorities than the descriptor holds", Changed(Build(Ana, null, null, daclPresent: false), 21, 15)),
        })
        {
            Assert.IsEmpty(NamedIn(bytes), what);
        }

        static byte[] Changed(byte[] bytes, int at, byte value)
        {
            var changed = (byte[])bytes.Clone();
            changed[at] = value;
            return changed;
        }
    }

    [TestMethod]
    public void KeySixsRule_ForASid_IsAuthorityFiveAndATwentyOneFirst()
    {
        Assert.IsTrue(AccountName.IsNameableSid(Sid(Ana)));
        Assert.IsTrue(AccountName.IsNameableSid(Sid("S-1-5-21-7-8-9")));
        Assert.IsFalse(AccountName.IsNameableSid(Sid("S-1-5-18")));
        Assert.IsFalse(AccountName.IsNameableSid(Sid("S-1-5-32-544")));
        Assert.IsFalse(AccountName.IsNameableSid(Sid("S-1-1-0")));
        Assert.IsFalse(AccountName.IsNameableSid(Sid(16, 21, 1)));
        Assert.IsFalse(AccountName.IsNameableSid(Sid(Ana).AsSpan(..^1)), "a SID cut short does not read");
        Assert.IsFalse(AccountName.IsNameableSid([]));
    }
}
