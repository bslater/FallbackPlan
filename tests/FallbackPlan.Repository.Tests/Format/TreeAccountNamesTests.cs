using System.Buffers.Binary;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// A tree manifest's key 6, <c>account_names</c> (specification 06 §5 and
/// §9; FR-MAN-003;
/// [ADR-0234](../../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1 and §5). Establishes the wire of tree key 6: each account an access
/// list names by number, as <c>[kind, id, name]</c>, a Linux account or
/// group by its uid or gid and a Windows one by its binary SID. Every kind
/// round-trips, on a chain's head and on a continuation. The key is the
/// tree's last, and absent where it would name nobody, so a tree that names
/// none is byte for byte the one format 10 wrote. A reader and a writer
/// alike refuse an empty array, entries out of order or named twice, an
/// unassigned kind, an id of the wrong type or past a u32, a SID that does
/// not read or is not <c>S-1-5-21-…</c>, an entry of other than three
/// elements, and a name that is empty or longer than 512 bytes. A chain's
/// names merge in order, once each, and a chain that gives one account two
/// names is a damage finding.
/// </summary>
[TestClass]
public sealed class TreeAccountNamesTests
{
    // S-1-5-21-1004336348-1177238915-682003330-1001 and -1003: an account and
    // a group of the capturing machine.
    private static readonly byte[] MachineAccountSid = Sid(5, 21, 1004336348, 1177238915, 682003330, 1001);
    private static readonly byte[] MachineGroupSid = Sid(5, 21, 1004336348, 1177238915, 682003330, 1003);

    // S-1-5-21-3623811015-3361044348-30300820-1013 and -513: an account of a
    // domain and its Domain Users group.
    private static readonly byte[] DomainAccountSid = Sid(5, 21, 3623811015, 3361044348, 30300820, 1013);
    private static readonly byte[] DomainGroupSid = Sid(5, 21, 3623811015, 3361044348, 30300820, 513);

    /// <summary>A binary SID: revision 1, the count, the 48-bit authority big-endian, then each sub-authority little-endian.</summary>
    private static byte[] Sid(ulong authority, params uint[] subAuthorities)
    {
        var bytes = new byte[8 + (4 * subAuthorities.Length)];
        bytes[0] = 1;
        bytes[1] = (byte)subAuthorities.Length;
        for (var i = 0; i < 6; i++)
        {
            bytes[2 + i] = (byte)(authority >> (8 * (5 - i)));
        }

        for (var i = 0; i < subAuthorities.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + (4 * i)), subAuthorities[i]);
        }

        return bytes;
    }

    private static ObjectId Id(byte seed)
    {
        var bytes = new byte[32];
        Array.Fill(bytes, seed);
        return ObjectId.FromBytes(bytes);
    }

    private static AccountName User(uint uid, string name) => AccountName.Posix(AccountNameKind.LinuxAccount, uid, name);

    private static AccountName Group(uint gid, string name) => AccountName.Posix(AccountNameKind.LinuxGroup, gid, name);

    private static IReadOnlyList<AccountName> EveryKind() =>
    [
        User(1000, "ben"),
        User(1001, "amy"),
        Group(100, "users"),
        AccountName.Windows(AccountNameKind.WindowsMachineAccount, MachineAccountSid, "ben"),
        AccountName.Windows(AccountNameKind.WindowsMachineGroup, MachineGroupSid, "Family"),
        AccountName.Windows(AccountNameKind.WindowsDomainAccount, DomainAccountSid, "CORP\\ben"),
        AccountName.Windows(AccountNameKind.WindowsDomainGroup, DomainGroupSid, "CORP\\Domain Users"),
    ];

    private static TreeManifest Head(IReadOnlyList<AccountName>? names = null) => new()
    {
        Entries = [new TreeEntry("a.txt"u8.ToArray(), Id(4), EntryKind.File)],
        Name = "docs"u8.ToArray(),
        NameNormalisation = NameNormalisation.Nfc,
        AccountNames = names,
    };

    private static TreeManifest Tail(IReadOnlyList<AccountName>? names = null) => new()
    {
        Entries = [new TreeEntry("z.txt"u8.ToArray(), Id(5), EntryKind.File)],
        AccountNames = names,
    };

    private static void WriteEntries(CanonicalCborWriter writer)
    {
        writer.WriteStartArray(1);
        writer.WriteStartArray(3);
        writer.WriteByteString("a.txt"u8);
        writer.WriteByteString(Id(4).ToArray());
        writer.WriteUnsignedInteger((ushort)EntryKind.File);
        writer.WriteEndArray();
        writer.WriteEndArray();
    }

    /// <summary>
    /// The head of <see cref="Head"/>, hand-built with <paramref name="entries"/>
    /// in key 6, each element written as its type is: a number as an unsigned
    /// integer, bytes as a byte string, text as a text string.
    /// </summary>
    private static byte[] TreeNaming(params object[][] entries)
    {
        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(4);
        writer.WriteKey(1);
        WriteEntries(writer);
        writer.WriteKey(3);
        writer.WriteByteString("docs"u8);
        writer.WriteKey(4);
        writer.WriteUnsignedInteger((byte)NameNormalisation.Nfc);
        writer.WriteKey(6);
        writer.WriteStartArray(entries.Length);
        foreach (var entry in entries)
        {
            writer.WriteStartArray(entry.Length);
            foreach (var element in entry)
            {
                switch (element)
                {
                    case byte[] bytes:
                        writer.WriteByteString(bytes);
                        break;
                    case string text:
                        writer.WriteTextString(text);
                        break;
                    case int small:
                        writer.WriteUnsignedInteger((ulong)small);
                        break;
                    case ulong large:
                        writer.WriteUnsignedInteger(large);
                        break;
                    default:
                        throw new ArgumentException($"no CBOR form for {element.GetType()}", nameof(entries));
                }
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndMap();
        return writer.Encode();
    }

    private static ManifestValidationException RefusedOnRead(byte[] encoded) =>
        Assert.ThrowsExactly<ManifestValidationException>(() => TreeManifestCodec.Decode(encoded));

    private static ManifestValidationException RefusedOnWrite(IReadOnlyList<AccountName> names) =>
        Assert.ThrowsExactly<ManifestValidationException>(() => TreeManifestCodec.Encode(Head(names)));

    [TestMethod]
    public void TreeManifest_EveryKindOfAccount_RoundTripsInKeySix()
    {
        var encoded = TreeManifestCodec.Encode(Head(EveryKind()));
        var decoded = TreeManifestCodec.Decode(encoded);

        Assert.IsNotNull(decoded.AccountNames);
        SequenceAssert.AreEqual(EveryKind(), decoded.AccountNames);
        SequenceAssert.AreEqual(encoded, TreeManifestCodec.Encode(decoded));

        var uid = decoded.AccountNames[0];
        Assert.IsTrue(uid.IsLinux);
        Assert.AreEqual(1000u, uid.Number);
        Assert.AreEqual("ben", uid.Name);

        var domain = decoded.AccountNames[5];
        Assert.IsFalse(domain.IsLinux);
        Assert.AreEqual(AccountNameKind.WindowsDomainAccount, domain.Kind);
        SequenceAssert.AreEqual(DomainAccountSid, domain.Sid.ToArray());
        Assert.AreEqual("CORP\\ben", domain.Name);
    }

    [TestMethod]
    public void TreeManifest_KeySix_IsTheLastKey_AndATreeThatNamesNobodyIsTheTreeFormatTenWrote()
    {
        var plain = TreeManifestCodec.Encode(Head() with { Continuation = Id(9) });
        Assert.IsNull(TreeManifestCodec.Decode(plain).AccountNames);

        // Keys 1, 3, 4 and 5, and nothing else: what a writer before format
        // 11 wrote for the same folder.
        var writer = new CanonicalCborWriter();
        writer.WriteStartMap(4);
        writer.WriteKey(1);
        WriteEntries(writer);
        writer.WriteKey(3);
        writer.WriteByteString("docs"u8);
        writer.WriteKey(4);
        writer.WriteUnsignedInteger((byte)NameNormalisation.Nfc);
        writer.WriteKey(5);
        writer.WriteByteString(Id(9).ToArray());
        writer.WriteEndMap();
        SequenceAssert.AreEqual(writer.Encode(), plain);

        // A tree that names an account is that map with one more key, and
        // key 6 comes after key 5: [[1, 1000, "ben"]].
        var named = TreeManifestCodec.Encode(Head([User(1000, "ben")]) with { Continuation = Id(9) });
        Assert.AreEqual((byte)0xA4, plain[0]);
        Assert.AreEqual((byte)0xA5, named[0]);
        SequenceAssert.AreEqual(plain[1..], named[1..plain.Length]);
        SequenceAssert.AreEqual(
            new byte[] { 0x06, 0x81, 0x83, 0x01, 0x19, 0x03, 0xE8, 0x63, (byte)'b', (byte)'e', (byte)'n' },
            named[plain.Length..]);
    }

    [TestMethod]
    public void TreeManifest_AContinuation_NamesTheAccountsOfItsOwnEntries()
    {
        // Each manifest of a chain names its own entries' accounts, so a
        // continuation carries key 6 as a head does (ADR-0234 §1).
        var decoded = TreeManifestCodec.Decode(TreeManifestCodec.Encode(Tail([Group(100, "users")])));

        Assert.IsNull(decoded.Name);
        Assert.IsNull(decoded.Metadata);
        var only = Assert.ContainsSingle(decoded.AccountNames!);
        Assert.AreEqual(Group(100, "users"), only);

        Assert.HasCount(2, TreeChain.ValidateAndFlatten([Head() with { Continuation = Id(9) }, decoded]));
    }

    [TestMethod]
    public void TreeManifest_AnEmptyKeySix_IsRefused()
    {
        // Leaving the key out is the only encoding of a tree that names
        // nobody; an empty array would be a second.
        var refused = RefusedOnRead(TreeNaming());
        Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);

        refused = RefusedOnWrite([]);
        Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TreeManifest_AccountNamesOutOfOrderOrNamedTwice_AreRefused()
    {
        // In order: by kind, then by number.
        _ = TreeManifestCodec.Decode(TreeNaming([1, 2000, "ben"], [2, 100, "users"]));

        // A number by its value, and a kind before any number.
        Assert.Contains(
            "key 6", RefusedOnRead(TreeNaming([1, 1001, "amy"], [1, 1000, "ben"])).Message, StringComparison.Ordinal);
        Assert.Contains(
            "key 6", RefusedOnRead(TreeNaming([2, 100, "users"], [1, 2000, "ben"])).Message, StringComparison.Ordinal);

        // A (kind, id) once, whether or not the names agree.
        Assert.Contains(
            "key 6", RefusedOnRead(TreeNaming([1, 1000, "ben"], [1, 1000, "ben"])).Message, StringComparison.Ordinal);
        Assert.Contains(
            "key 6", RefusedOnRead(TreeNaming([1, 1000, "ben"], [1, 1000, "amy"])).Message, StringComparison.Ordinal);

        // A writer is held to the same order.
        RefusedOnWrite([User(1001, "amy"), User(1000, "ben")]);
        RefusedOnWrite([Group(100, "users"), User(2000, "ben")]);
        RefusedOnWrite([User(1000, "ben"), User(1000, "ben")]);
        RefusedOnWrite([User(1000, "ben"), User(1000, "amy")]);
    }

    [TestMethod]
    public void TreeManifest_SidsSortByTheirRawBytes_NotByTheirRelativeIds()
    {
        // RID 512 ends 00 02 00 00 and RID 257 ends 01 01 00 00, so 512 comes
        // first although it is the larger number.
        var rid512 = Sid(5, 21, 1004336348, 1177238915, 682003330, 512);
        var rid257 = Sid(5, 21, 1004336348, 1177238915, 682003330, 257);

        var decoded = TreeManifestCodec.Decode(TreeNaming([3, rid512, "Administrator"], [3, rid257, "ben"]));
        Assert.HasCount(2, decoded.AccountNames!);
        RefusedOnRead(TreeNaming([3, rid257, "ben"], [3, rid512, "Administrator"]));

        RefusedOnWrite(
        [
            AccountName.Windows(AccountNameKind.WindowsMachineAccount, rid257, "ben"),
            AccountName.Windows(AccountNameKind.WindowsMachineAccount, rid512, "Administrator"),
        ]);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(7)]
    [DataRow(255)]
    public void TreeManifest_AnUnassignedKind_IsRefused(int kind)
    {
        var refused = RefusedOnRead(TreeNaming([kind, 1000, "ben"]));
        Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AccountName_AKindOfTheOtherSort_OrNone_IsRefusedByTheFactory()
    {
        // A number names a Linux account or group, and a SID a Windows one,
        // so no account name a writer holds carries an unassigned kind or an
        // id of the wrong type.
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => AccountName.Posix(AccountNameKind.WindowsMachineAccount, 1000, "ben"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => AccountName.Posix((AccountNameKind)0, 1000, "ben"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => AccountName.Windows(AccountNameKind.LinuxAccount, MachineAccountSid, "ben"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => AccountName.Windows((AccountNameKind)7, MachineAccountSid, "ben"));
    }

    [TestMethod]
    public void TreeManifest_AnIdOfTheWrongTypeForItsKind_IsRefused()
    {
        _ = TreeManifestCodec.Decode(TreeNaming([3, MachineAccountSid, "ben"]));

        RefusedOnRead(TreeNaming([1, MachineAccountSid, "ben"]));
        RefusedOnRead(TreeNaming([2, MachineAccountSid, "users"]));
        RefusedOnRead(TreeNaming([3, 1000, "ben"]));
        RefusedOnRead(TreeNaming([6, "CORP\\Domain Users", "CORP\\Domain Users"]));
    }

    [TestMethod]
    public void TreeManifest_ANumberPastAU32_IsRefused()
    {
        var largest = TreeManifestCodec.Decode(TreeNaming([1, (ulong)uint.MaxValue, "nobody"]));
        Assert.AreEqual(uint.MaxValue, Assert.ContainsSingle(largest.AccountNames!).Number);

        var refused = RefusedOnRead(TreeNaming([1, (ulong)uint.MaxValue + 1, "nobody"]));
        Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TreeManifest_ASidThatDoesNotRead_IsRefused()
    {
        var revisionTwo = MachineAccountSid.ToArray();
        revisionTwo[0] = 2;
        var noSubAuthority = Sid(5);
        var sixteen = Sid(5, [21, .. Enumerable.Repeat(1u, 15)]);
        var countSaysSix = MachineAccountSid.ToArray();
        countSaysSix[1] = 6;
        byte[] oneByteOver = [.. MachineAccountSid, 0];
        var tooShortForItsAuthority = MachineAccountSid[..7];

        foreach (var sid in new[] { revisionTwo, noSubAuthority, sixteen, countSaysSix, oneByteOver, tooShortForItsAuthority })
        {
            var refused = RefusedOnRead(TreeNaming([3, sid, "ben"]));
            Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);

            refused = RefusedOnWrite([AccountName.Windows(AccountNameKind.WindowsMachineAccount, sid, "ben")]);
            Assert.Contains("key 6", refused.Message, StringComparison.Ordinal);
        }

        // Fifteen sub-authorities is the most a SID holds.
        var fifteen = Sid(5, [21, .. Enumerable.Repeat(1u, 14)]);
        _ = TreeManifestCodec.Decode(TreeNaming([3, fifteen, "ben"]));
    }

    [TestMethod]
    public void TreeManifest_ASidNotOfTheFormS_1_5_21_IsRefused()
    {
        // A built-in, a service or a world SID means the same on every
        // machine, so a tree never names one (ADR-0234 §2).
        var builtinAdministrators = Sid(5, 32, 544);
        var localSystem = Sid(5, 18);
        var everyone = Sid(1, 0);
        var otherAuthorityTwentyOne = Sid(16, 21, 1004336348, 1177238915, 682003330, 1001);

        foreach (var sid in new[] { builtinAdministrators, localSystem, everyone, otherAuthorityTwentyOne })
        {
            var refused = RefusedOnRead(TreeNaming([4, sid, "Administrators"]));
            Assert.Contains("S-1-5-21", refused.Message, StringComparison.Ordinal);

            refused = RefusedOnWrite([AccountName.Windows(AccountNameKind.WindowsMachineGroup, sid, "Administrators")]);
            Assert.Contains("S-1-5-21", refused.Message, StringComparison.Ordinal);
        }

        // The machine's own SID, with no relative id, is still of the form.
        _ = TreeManifestCodec.Decode(TreeNaming([3, Sid(5, 21, 1004336348, 1177238915, 682003330), "MACHINE"]));
    }

    [TestMethod]
    public void TreeManifest_ANameEmptyOrLongerThan512Bytes_IsRefused()
    {
        // 512 bytes is the limit, counted in UTF-8: 256 two-byte letters fit
        // and 257 do not.
        var longest = new string('\u00E9', 256);
        var decoded = TreeManifestCodec.Decode(TreeNaming([1, 1000, longest]));
        Assert.AreEqual(longest, Assert.ContainsSingle(decoded.AccountNames!).Name);
        _ = TreeManifestCodec.Encode(Head([User(1000, longest)]));

        var empty = RefusedOnRead(TreeNaming([1, 1000, ""]));
        Assert.Contains("key 6", empty.Message, StringComparison.Ordinal);
        RefusedOnRead(TreeNaming([1, 1000, new string('\u00E9', 257)]));
        RefusedOnRead(TreeNaming([1, 1000, new string('a', 513)]));

        Assert.Contains("key 6", RefusedOnWrite([User(1000, "")]).Message, StringComparison.Ordinal);
        Assert.Contains(
            "key 6", RefusedOnWrite([User(1000, new string('\u00E9', 257))]).Message, StringComparison.Ordinal);
        Assert.Contains(
            "key 6", RefusedOnWrite([User(1000, new string('a', 513))]).Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TreeManifest_AnAccountNameOfOtherThanThreeElements_IsRefused()
    {
        var two = RefusedOnRead(TreeNaming([1, 1000]));
        Assert.Contains("key 6", two.Message, StringComparison.Ordinal);

        // A fourth position is where something the format does not name
        // would ride.
        RefusedOnRead(TreeNaming([1, 1000, "ben", "/home/ben"]));
    }

    [TestMethod]
    public void AccountName_ComparesItsSidByValue_AndOrdersByKindThenId()
    {
        var one = AccountName.Windows(AccountNameKind.WindowsDomainAccount, DomainAccountSid.ToArray(), "CORP\\ben");
        var other = AccountName.Windows(AccountNameKind.WindowsDomainAccount, DomainAccountSid.ToArray(), "CORP\\ben");
        Assert.AreEqual(one, other);
        Assert.AreEqual(one.GetHashCode(), other.GetHashCode());
        Assert.AreNotEqual(one, AccountName.Windows(AccountNameKind.WindowsDomainAccount, DomainGroupSid, "CORP\\ben"));
        Assert.AreNotEqual(one, AccountName.Windows(AccountNameKind.WindowsDomainAccount, DomainAccountSid, "CORP\\benjamin"));
        Assert.AreNotEqual(User(1000, "ben"), Group(1000, "ben"));

        List<AccountName> shuffled = [.. EveryKind().Reverse()];
        shuffled.Sort(AccountName.IdOrder);
        SequenceAssert.AreEqual(EveryKind(), shuffled);

        // The order is of the id alone: two names of one account sort as one.
        Assert.AreEqual(0, AccountName.IdOrder.Compare(User(1000, "ben"), User(1000, "amy")));
    }

    [TestMethod]
    public void TreeChain_AccountNamesOf_MergesTheChainsNamesInOrder_OnceEach()
    {
        var head = Head([User(1000, "ben"), AccountName.Windows(AccountNameKind.WindowsMachineAccount, MachineAccountSid, "ben")])
            with { Continuation = Id(9) };
        var tail = Tail([User(1000, "ben"), Group(100, "users")]);

        var merged = TreeChain.AccountNamesOf([head, tail]);

        SequenceAssert.AreEqual(
            [User(1000, "ben"), Group(100, "users"), AccountName.Windows(AccountNameKind.WindowsMachineAccount, MachineAccountSid, "ben")],
            merged);
        Assert.HasCount(2, TreeChain.ValidateAndFlatten([head, tail]));
    }

    [TestMethod]
    public void TreeChain_AccountNamesOf_AChainThatNamesNobody_IsEmpty()
    {
        Assert.IsEmpty(TreeChain.AccountNamesOf([Head()]));
        Assert.IsEmpty(TreeChain.AccountNamesOf([Head() with { Continuation = Id(9) }, Tail()]));
    }

    [TestMethod]
    public void TreeChain_AChainGivingOneAccountTwoNames_IsADamageFinding()
    {
        var head = Head([User(1000, "ben")]) with { Continuation = Id(9) };
        var renamed = Tail([User(1000, "benjamin")]);

        var refused = Assert.ThrowsExactly<ManifestValidationException>(() => TreeChain.ValidateAndFlatten([head, renamed]));
        Assert.Contains("two names", refused.Message, StringComparison.Ordinal);
        Assert.ThrowsExactly<ManifestValidationException>(() => TreeChain.AccountNamesOf([head, renamed]));

        // One account named alike twice is one account, and a group that
        // shares an account's number is another.
        var alike = Tail([User(1000, "ben"), Group(1000, "ben-group")]);
        Assert.HasCount(2, TreeChain.ValidateAndFlatten([head, alike]));
        Assert.HasCount(2, TreeChain.AccountNamesOf([head, alike]));
    }
}
