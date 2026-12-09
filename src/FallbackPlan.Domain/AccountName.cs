using Bodu;
using FallbackPlan.Domain.Resources;
using System.Buffers.Binary;

namespace FallbackPlan.Domain;

/// <summary>
/// What sort of account a tree manifest's key 6 names, which says whether
/// its id is a number or a SID (specification 06 §5;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1).
/// </summary>
public enum AccountNameKind : byte
{
    /// <summary>A Linux account, by its uid.</summary>
    LinuxAccount = 1,

    /// <summary>A Linux group, by its gid.</summary>
    LinuxGroup = 2,

    /// <summary>An account of the capturing Windows machine, by its SID, named by the account's name alone.</summary>
    WindowsMachineAccount = 3,

    /// <summary>A group of the capturing Windows machine, by its SID, named by the group's name alone.</summary>
    WindowsMachineGroup = 4,

    /// <summary>An account of a Windows domain, by its SID, named <c>DOMAIN\name</c>.</summary>
    WindowsDomainAccount = 5,

    /// <summary>A group of a Windows domain, by its SID, named <c>DOMAIN\name</c>.</summary>
    WindowsDomainGroup = 6,
}

/// <summary>
/// One account an access list names by number, with the name the capturing
/// machine gave it (specification 06 §5 key 6;
/// [ADR-0234](../../docs/adr/0234-format-11-a-folder-names-the-accounts-its-access-lists-name.md)
/// §1): a Linux account or group by its uid or gid, a Windows one by its SID
/// in binary form.
/// </summary>
/// <remarks>
/// Two are equal when their kind, id and name are, a SID compared by its
/// bytes. <see cref="IdOrder"/> orders them as key 6 lists them, by kind and
/// then by id alone, so two names of one account sort together. Which SIDs a
/// tree may name, and how long a name may be, the format holds at read and
/// at write, not here.
/// </remarks>
public sealed record AccountName
{
    private readonly byte[] _sid;

    private AccountName(AccountNameKind kind, uint number, byte[] sid, string name)
    {
        Kind = kind;
        Number = number;
        _sid = sid;
        Name = name;
    }

    /// <summary>
    /// Orders account names by kind, then by id: a number by its value, a SID
    /// by its raw bytes. The order key 6 lists them in; a name plays no part.
    /// </summary>
    public static IComparer<AccountName> IdOrder { get; } = Comparer<AccountName>.Create(CompareIds);

    /// <summary>What sort of account it is.</summary>
    public AccountNameKind Kind { get; }

    /// <summary>A Linux account's uid or a Linux group's gid; zero for a Windows one.</summary>
    public uint Number { get; }

    /// <summary>A Windows account's or group's SID in binary form; empty for a Linux one.</summary>
    public ReadOnlyMemory<byte> Sid => _sid;

    /// <summary>The name the capturing machine gave it.</summary>
    public string Name { get; }

    /// <summary>
    /// Whether it is a Linux account or group, whose id is <see cref="Number"/>;
    /// otherwise it is a Windows one, whose id is <see cref="Sid"/>.
    /// </summary>
    public bool IsLinux => Kind is AccountNameKind.LinuxAccount or AccountNameKind.LinuxGroup;

    /// <summary>A Linux account or group, by its uid or gid.</summary>
    /// <param name="kind"><see cref="AccountNameKind.LinuxAccount"/> or <see cref="AccountNameKind.LinuxGroup"/>.</param>
    /// <param name="number">The uid or gid.</param>
    /// <param name="name">The name the capturing machine gave it.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> names no account by a number.</exception>
    public static AccountName Posix(AccountNameKind kind, uint number, string name)
    {
        ThrowHelper.ThrowIfNull(name);
        if (kind is not (AccountNameKind.LinuxAccount or AccountNameKind.LinuxGroup))
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind), kind, Strings.FormatAccountName_KindNotNamedByNumber((byte)kind));
        }

        return new AccountName(kind, number, [], name);
    }

    /// <summary>A Windows account or group, by its SID in binary form, which is copied.</summary>
    /// <param name="kind">One of the four Windows kinds.</param>
    /// <param name="sid">The SID in binary form.</param>
    /// <param name="name">The name the capturing machine gave it.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> names no account by a SID.</exception>
    public static AccountName Windows(AccountNameKind kind, ReadOnlySpan<byte> sid, string name)
    {
        ThrowHelper.ThrowIfNull(name);
        if (kind is not (AccountNameKind.WindowsMachineAccount or AccountNameKind.WindowsMachineGroup
            or AccountNameKind.WindowsDomainAccount or AccountNameKind.WindowsDomainGroup))
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind), kind, Strings.FormatAccountName_KindNotNamedBySid((byte)kind));
        }

        return new AccountName(kind, 0, sid.ToArray(), name);
    }

    /// <summary>
    /// Whether a tree's key 6 may name <paramref name="sid"/>: one that reads
    /// as a SID in binary form, of identifier authority 5 and first
    /// sub-authority 21 (<c>S-1-5-21-…</c>), an account or a group a machine
    /// or a domain issued. Every other SID means the same on every machine,
    /// and is not named (ADR-0234 §2).
    /// </summary>
    /// <param name="sid">A SID in binary form: revision 1, its count of sub-authorities, the authority big-endian, then each sub-authority little-endian.</param>
    public static bool IsNameableSid(ReadOnlySpan<byte> sid) =>
        sid.Length >= 12 && sid[0] == 1 && sid[1] <= 15 && sid.Length == 8 + (4 * sid[1])
        && sid[2..8].SequenceEqual(NtAuthority) && BinaryPrimitives.ReadUInt32LittleEndian(sid[8..]) == 21;

    /// <inheritdoc />
    public bool Equals(AccountName? other) =>
        other is not null
        && Kind == other.Kind
        && Number == other.Number
        && _sid.AsSpan().SequenceEqual(other._sid)
        && string.Equals(Name, other.Name, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(Number);
        hash.AddBytes(_sid);
        hash.Add(Name, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    /// <summary>Identifier authority 5, as a SID holds it.</summary>
    private static ReadOnlySpan<byte> NtAuthority => [0, 0, 0, 0, 0, 5];

    private static int CompareIds(AccountName? x, AccountName? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var byKind = x.Kind.CompareTo(y.Kind);
        if (byKind != 0)
        {
            return byKind;
        }

        return x.IsLinux ? x.Number.CompareTo(y.Number) : x._sid.AsSpan().SequenceCompareTo(y._sid);
    }
}
