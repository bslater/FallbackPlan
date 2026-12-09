using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FallbackPlan.Domain;

/// <summary>
/// What a captured Windows security descriptor names, read from its
/// self-relative form (specification 06 §4.1 key 7): the accounts a restore
/// has to know before it writes the descriptor back, whether its DACL takes
/// nothing from its folder (ADR-0176), and whether it carries an audit list
/// (ADR-0176 Amendment 3).
/// </summary>
/// <remarks>
/// A descriptor that does not read is none: every offset and length a write
/// would hand the platform is held inside the bytes, and an ACE of a kind
/// whose account this cannot find leaves the whole descriptor unread rather
/// than one of its accounts unjudged.
/// </remarks>
public sealed record WindowsSecurityDescriptor
{
    private const int HeaderLength = 20;
    private const ushort DaclPresentBit = 0x0004;
    private const ushort SaclPresentBit = 0x0010;
    private const ushort DaclProtectedBit = 0x1000;
    private const ushort SaclProtectedBit = 0x2000;
    private const ushort SelfRelativeBit = 0x8000;
    private const byte AccessAllowed = 0x00;
    private const byte AccessDenied = 0x01;

    /// <summary>SIDs in binary form, by their raw bytes, the order a tree's key 6 lists them in.</summary>
    private static readonly IComparer<byte[]> RawOrder = Comparer<byte[]>.Create(static (x, y) => x.AsSpan().SequenceCompareTo(y));

    /// <summary>The owner's SID, as <c>S-1-5-21-…</c>, or null where none was captured.</summary>
    public string? Owner { get; init; }

    /// <summary>The primary group's SID, or null where none was captured.</summary>
    public string? Group { get; init; }

    /// <summary>
    /// Whether the descriptor carries a DACL. One carried with no ACL at all
    /// is a null DACL, which grants everyone everything.
    /// </summary>
    public bool DaclPresent { get; init; }

    /// <summary>Whether the DACL takes nothing from the folder it is in.</summary>
    public bool DaclProtected { get; init; }

    /// <summary>
    /// Whether the descriptor carries an audit list (SACL) with an entry in
    /// it, which only an account holding SeSecurityPrivilege reads or writes.
    /// One with no entries is none: Windows hands one back for a file it
    /// audits nothing of.
    /// </summary>
    public bool SaclPresent { get; init; }

    /// <summary>Whether the audit list takes nothing from the folder it is in.</summary>
    public bool SaclProtected { get; init; }

    /// <summary>
    /// Every account the descriptor names, once each: its owner, its group,
    /// and then each its DACL grants or denies, in the DACL's order.
    /// </summary>
    public IReadOnlyList<string> Accounts { get; init; } = [];

    /// <summary>
    /// Every account its audit list audits, once each, in the list's order.
    /// An audit grants nothing, so these are kept apart from
    /// <see cref="Accounts"/>: one the machine does not know holds back the
    /// audit list alone (ADR-0176 Amendment 3).
    /// </summary>
    public IReadOnlyList<string> AuditedAccounts { get; init; } = [];

    /// <summary>
    /// Whether the DACL is carried with no ACL at all, which grants everyone
    /// everything.
    /// </summary>
    public bool NullDacl { get; init; }

    /// <summary>
    /// The DACL's entries that allow or deny one account, in the DACL's order,
    /// with their masks and flags as captured (ADR-0178). An entry that
    /// allows only on an object type or where a condition holds is not one.
    /// </summary>
    public IReadOnlyList<AccessEntry> Entries { get; init; } = [];

    /// <summary>
    /// What <paramref name="selfRelative"/> names, or null where it does not
    /// read as a self-relative descriptor.
    /// </summary>
    /// <param name="selfRelative">The descriptor as capture recorded it.</param>
    public static WindowsSecurityDescriptor? Read(ReadOnlySpan<byte> selfRelative) => Parse(selfRelative, nameable: null);

    /// <summary>
    /// The SIDs <paramref name="selfRelative"/> names as its owner, its group,
    /// or in an entry of its DACL or its audit list that a tree's key 6 may
    /// name (<see cref="AccountName.IsNameableSid"/>; ADR-0234 §2), in binary
    /// form, each once, sorted by their raw bytes as key 6 sorts them.
    /// </summary>
    /// <remarks>
    /// A descriptor that does not read as <see cref="Read"/> reads it names
    /// none: a restore writes no part of it back, whatever its accounts are
    /// called.
    /// </remarks>
    /// <param name="selfRelative">The descriptor as capture recorded it.</param>
    public static IReadOnlyList<byte[]> NameableSidsOf(ReadOnlySpan<byte> selfRelative)
    {
        var nameable = new SortedSet<byte[]>(RawOrder);
        return Parse(selfRelative, nameable) is null ? [] : [.. nameable];
    }

    /// <summary>
    /// What <paramref name="selfRelative"/> names, each SID key 6 may name
    /// added to <paramref name="nameable"/> where it is given.
    /// </summary>
    private static WindowsSecurityDescriptor? Parse(ReadOnlySpan<byte> selfRelative, ISet<byte[]>? nameable)
    {
        if (selfRelative.Length < HeaderLength || selfRelative[0] != 1)
        {
            return null;
        }

        var control = BinaryPrimitives.ReadUInt16LittleEndian(selfRelative[2..]);
        if ((control & SelfRelativeBit) == 0)
        {
            return null;
        }

        var accounts = new List<string>();
        var entries = new List<AccessEntry>();
        if (!TrySidAt(selfRelative, BinaryPrimitives.ReadUInt32LittleEndian(selfRelative[4..]), out var owner, nameable)
            || !TrySidAt(selfRelative, BinaryPrimitives.ReadUInt32LittleEndian(selfRelative[8..]), out var group, nameable))
        {
            return null;
        }

        Add(owner);
        Add(group);
        var present = (control & DaclPresentBit) != 0;
        var daclOffset = BinaryPrimitives.ReadUInt32LittleEndian(selfRelative[16..]);
        if (present && daclOffset != 0 && !TryAclAt(selfRelative, daclOffset, accounts, entries, nameable))
        {
            return null;
        }

        var audited = (control & SaclPresentBit) != 0;
        var saclOffset = BinaryPrimitives.ReadUInt32LittleEndian(selfRelative[12..]);
        var auditedAccounts = new List<string>();
        if (audited && saclOffset != 0 && !TryAclAt(selfRelative, saclOffset, auditedAccounts, entries: null, nameable))
        {
            return null;
        }

        return new WindowsSecurityDescriptor
        {
            Owner = owner,
            Group = group,
            DaclPresent = present,
            DaclProtected = (control & DaclProtectedBit) != 0,
            SaclPresent = audited && saclOffset != 0 && BinaryPrimitives.ReadUInt16LittleEndian(selfRelative[(int)(saclOffset + 4)..]) > 0,
            SaclProtected = (control & SaclProtectedBit) != 0,
            Accounts = accounts,
            AuditedAccounts = auditedAccounts,
            NullDacl = present && daclOffset == 0,
            Entries = entries,
        };

        void Add(string? account)
        {
            if (account is not null && !accounts.Contains(account, StringComparer.Ordinal))
            {
                accounts.Add(account);
            }
        }
    }

    /// <summary>The SID at <paramref name="offset"/>, or none where the offset is zero.</summary>
    private static bool TrySidAt(ReadOnlySpan<byte> descriptor, uint offset, out string? sid, ISet<byte[]>? nameable)
    {
        sid = null;
        return offset == 0
            || (offset >= HeaderLength && offset < descriptor.Length && TrySid(descriptor[(int)offset..], out sid, nameable));
    }

    /// <summary>
    /// Each account the ACL at <paramref name="offset"/> names, added to
    /// <paramref name="accounts"/> once, and each of its entries that allows or
    /// denies one account, added to <paramref name="entries"/> where they are
    /// kept: a DACL's are, an audit list's grant nothing.
    /// </summary>
    private static bool TryAclAt(
        ReadOnlySpan<byte> descriptor, uint offset, List<string> accounts, List<AccessEntry>? entries, ISet<byte[]>? nameable)
    {
        if (offset < HeaderLength || offset > descriptor.Length - 8)
        {
            return false;
        }

        var acl = descriptor[(int)offset..];
        var size = BinaryPrimitives.ReadUInt16LittleEndian(acl[2..]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(acl[4..]);
        if (acl[0] is not (2 or 4) || size < 8 || size > acl.Length)
        {
            return false;
        }

        acl = acl[..size];
        var at = 8;
        for (var i = 0; i < count; i++)
        {
            if (at > acl.Length - 8)
            {
                return false;
            }

            var aceSize = BinaryPrimitives.ReadUInt16LittleEndian(acl[(at + 2)..]);
            if (aceSize < 8 || aceSize > acl.Length - at
                || SidOffset(acl.Slice(at, aceSize)) is not { } sidAt
                || sidAt > aceSize
                || !TrySid(acl.Slice(at + sidAt, aceSize - sidAt), out var sid, nameable))
            {
                return false;
            }

            if (!accounts.Contains(sid!, StringComparer.Ordinal))
            {
                accounts.Add(sid!);
            }

            if (entries is not null && acl[at] is AccessAllowed or AccessDenied)
            {
                entries.Add(new AccessEntry(
                    sid!, acl[at] == AccessAllowed, BinaryPrimitives.ReadUInt32LittleEndian(acl[(at + 4)..]), acl[at + 1]));
            }

            at += aceSize;
        }

        return true;
    }

    /// <summary>
    /// Where the SID of <paramref name="ace"/> begins, by its kind: after the
    /// mask for an ACE that names one account, and after the flags and the
    /// GUIDs they say it carries for an object ACE. Null for a kind this does
    /// not read.
    /// </summary>
    private static int? SidOffset(ReadOnlySpan<byte> ace)
    {
        switch (ace[0])
        {
            // Allowed, denied, audit, and their callback forms; a mandatory
            // label, a resource attribute and a scoped policy are laid out alike.
            case 0x00 or 0x01 or 0x02 or 0x09 or 0x0A or 0x0D or 0x11 or 0x12 or 0x13:
                return 8;

            // The object forms of allowed, denied and audit, and their callback forms.
            case 0x05 or 0x06 or 0x07 or 0x0B or 0x0C or 0x0F:
                if (ace.Length < 12)
                {
                    return null;
                }

                var flags = BinaryPrimitives.ReadUInt32LittleEndian(ace[8..]);
                return 12 + ((flags & 1) != 0 ? 16 : 0) + ((flags & 2) != 0 ? 16 : 0);

            default:
                return null;
        }
    }

    /// <summary>
    /// The SID at the start of <paramref name="bytes"/>, in its string form,
    /// added in its binary form to <paramref name="nameable"/> where that is
    /// given and key 6 may name it.
    /// </summary>
    private static bool TrySid(ReadOnlySpan<byte> bytes, out string? sid, ISet<byte[]>? nameable)
    {
        sid = null;
        if (bytes.Length < 8 || bytes[0] != 1 || bytes[1] > 15 || bytes.Length < 8 + (4 * bytes[1]))
        {
            return false;
        }

        ulong authority = 0;
        for (var i = 2; i < 8; i++)
        {
            authority = (authority << 8) | bytes[i];
        }

        var text = new StringBuilder("S-1-");
        text.Append(authority <= uint.MaxValue
            ? authority.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"0x{authority:X12}"));
        for (var i = 0; i < bytes[1]; i++)
        {
            text.Append('-').Append(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(8 + (4 * i))..]).ToString(CultureInfo.InvariantCulture));
        }

        sid = text.ToString();
        var binary = bytes[..(8 + (4 * bytes[1]))];
        if (nameable is not null && AccountName.IsNameableSid(binary))
        {
            nameable.Add(binary.ToArray());
        }

        return true;
    }
}
