using System.Buffers.Binary;
using System.Text;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// One record of a Windows change journal, as <c>USN_RECORD_V2</c> or
/// <c>USN_RECORD_V3</c> carries it (ADR-0187): its number, the file's and its
/// folder's identities, why it was written, the entry's attributes, and its
/// name. An NTFS identity is 64 bits and a ReFS one 128 (Amendment 1); each
/// is held at 128.
/// </summary>
internal readonly record struct UsnRecord(long Usn, UInt128 FileId, UInt128 ParentId, uint Reason, uint Attributes, string Name)
{
    private const uint DirectoryAttribute = 0x10;
    private const uint FileDeleteReason = 0x200;
    private const uint HardLinkChangeReason = 0x1_0000;

    /// <summary>Whether the entry is a folder.</summary>
    public bool IsDirectory => (Attributes & DirectoryAttribute) != 0;

    /// <summary>Whether the entry was deleted.</summary>
    public bool IsDeleted => (Reason & FileDeleteReason) != 0;

    /// <summary>
    /// Whether the entry is a folder whose name was removed. A folder has
    /// only the one, so a change to its links is that: how ReFS records a
    /// folder deleted while another handle holds it open, with no deletion
    /// recorded after (ADR-0187 Amendment 4).
    /// </summary>
    public bool IsUnnamed => IsDirectory && (Reason & HardLinkChangeReason) != 0;
}

/// <summary>
/// Takes apart what a read of a Windows change journal returns: the number
/// to read from next, then records of version 2 or 3, each as long as it
/// says. Version 3 is version 2 with each identity widened to 128 bits and
/// what follows moved on to make room (ADR-0187 Amendment 1).
/// </summary>
/// <remarks>
/// It is a layout, not a platform call, so it is read the same everywhere
/// and tested everywhere.
/// </remarks>
internal static class UsnRecords
{
    /// <summary>A <c>USN_RECORD_V2</c> up to its name.</summary>
    private const int Version2HeaderLength = 60;

    /// <summary>A <c>USN_RECORD_V3</c> up to its name.</summary>
    private const int Version3HeaderLength = 76;

    /// <summary>What every version begins with: its length and its major and minor versions.</summary>
    private const int CommonHeaderLength = 8;

    /// <summary>
    /// The number to read from next and every record in
    /// <paramref name="buffer"/>, or null where a record is of another
    /// version or does not fit, which the reader cannot vouch for.
    /// </summary>
    public static (long NextUsn, IReadOnlyList<UsnRecord> Records)? Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < sizeof(long))
        {
            return null;
        }

        var next = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        var records = new List<UsnRecord>();
        for (var at = sizeof(long); at < buffer.Length;)
        {
            var rest = buffer[at..];
            if (rest.Length < CommonHeaderLength)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadUInt32LittleEndian(rest);
            var version = BinaryPrimitives.ReadUInt16LittleEndian(rest[4..]);
            var headerLength = version switch
            {
                2 => Version2HeaderLength,
                3 => Version3HeaderLength,
                _ => 0,
            };
            if (headerLength == 0 || length < headerLength || length > rest.Length)
            {
                return null;
            }

            var record = rest[..(int)length];

            // Version 3 widens each identity by eight bytes, and everything
            // after the two of them moves on by sixteen.
            var wide = version == 3;
            var shift = wide ? 16 : 0;
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(record[(56 + shift)..]);
            var nameOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[(58 + shift)..]);
            if (nameOffset < headerLength || nameOffset + nameLength > record.Length || nameLength % 2 != 0)
            {
                return null;
            }

            records.Add(new UsnRecord(
                BinaryPrimitives.ReadInt64LittleEndian(record[(24 + shift)..]),
                wide ? BinaryPrimitives.ReadUInt128LittleEndian(record[8..]) : BinaryPrimitives.ReadUInt64LittleEndian(record[8..]),
                wide ? BinaryPrimitives.ReadUInt128LittleEndian(record[24..]) : BinaryPrimitives.ReadUInt64LittleEndian(record[16..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[(40 + shift)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(record[(52 + shift)..]),
                Encoding.Unicode.GetString(record.Slice(nameOffset, nameLength))));
            at += (int)length;
        }

        return (next, records);
    }
}

/// <summary>
/// What a run of change journal records names (ADR-0187): the folders whose
/// listing or own metadata changed, the files changed, whose other names
/// are in folders the records do not name, and the entries deleted, which
/// will not be found and need not be.
/// </summary>
internal sealed class JournalChanges
{
    private readonly HashSet<UInt128> _folders = [];
    private readonly Dictionary<UInt128, HashSet<UInt128>> _files = [];
    private readonly HashSet<UInt128> _gone = [];
    private readonly HashSet<UInt128> _unnamed = [];

    /// <summary>The folders whose listing or own metadata changed, by identity.</summary>
    public IReadOnlySet<UInt128> Folders => _folders;

    /// <summary>The files changed, by identity.</summary>
    public IReadOnlyCollection<UInt128> Files => _files.Keys;

    /// <summary>
    /// The files changed through a name in a folder <paramref name="inTheSet"/>
    /// holds. Only those are opened to find their other names, so a file
    /// another program is writing elsewhere on the volume is never held open
    /// under it.
    /// </summary>
    public IEnumerable<UInt128> FilesIn(Func<UInt128, bool> inTheSet)
    {
        ArgumentNullException.ThrowIfNull(inTheSet);
        return _files.Where(file => file.Value.Any(inTheSet)).Select(static file => file.Key);
    }

    /// <summary>The entries deleted, folders and files, by identity.</summary>
    public IReadOnlySet<UInt128> Gone => _gone;

    /// <summary>
    /// The folders whose name was removed, by identity: deleted, where one
    /// will not open, though no deletion of it may ever be recorded.
    /// </summary>
    public IReadOnlySet<UInt128> Unnamed => _unnamed;

    /// <summary>Takes in one record.</summary>
    public void Add(UsnRecord record)
    {
        // Whatever changed, the folder holding the entry lists it, and its
        // tree names the entry's version.
        _folders.Add(record.ParentId);
        if (record.IsDirectory)
        {
            _folders.Add(record.FileId);
        }
        else if (_files.TryGetValue(record.FileId, out var holding))
        {
            holding.Add(record.ParentId);
        }
        else
        {
            _files[record.FileId] = [record.ParentId];
        }

        if (record.IsDeleted)
        {
            _gone.Add(record.FileId);
        }

        if (record.IsUnnamed)
        {
            _unnamed.Add(record.FileId);
        }
    }
}

/// <summary>Whether a change journal answers a place in it (ADR-0187).</summary>
internal static class JournalCoverage
{
    /// <summary>
    /// Whether the journal answers <paramref name="since"/>: it is the same
    /// journal, it still holds every record from there, and it has come that
    /// far. A place older than the journal holds is not moved up to what it
    /// holds, since the records between are gone.
    /// </summary>
    public static bool Covers(JournalPosition since, ulong journalId, long lowestValid, long next) =>
        since.JournalId == journalId && since.Usn >= lowestValid && since.Usn <= next;
}

/// <summary>
/// Takes apart <c>FILE_LINKS_INFORMATION</c> (ADR-0187): how many bytes it
/// needs, how many entries it holds, then each entry, eight-byte aligned,
/// giving the offset to the next, the identity of the folder holding the
/// name, and the name.
/// </summary>
/// <remarks>A layout, read the same everywhere and tested everywhere.</remarks>
internal static class HardLinks
{
    /// <summary>An entry up to its name: the next entry's offset, padding, the folder's identity, the name's length.</summary>
    private const int EntryHeaderLength = 20;

    /// <summary>A full-identity entry up to its name: the next entry's offset, the folder's sixteen-byte identity, the name's length.</summary>
    private const int FullIdEntryHeaderLength = 24;

    /// <summary>The folder holding each name, or null where an entry does not fit.</summary>
    public static IReadOnlyList<ulong>? ParentsOf(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 8)
        {
            return null;
        }

        var entries = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        var parents = new List<ulong>();
        var at = 8;
        for (var entry = 0u; entry < entries; entry++)
        {
            if (at < 0 || at + EntryHeaderLength > buffer.Length)
            {
                return null;
            }

            var next = BinaryPrimitives.ReadUInt32LittleEndian(buffer[at..]);
            parents.Add(BinaryPrimitives.ReadUInt64LittleEndian(buffer[(at + 8)..]));
            if (next == 0)
            {
                return entry + 1 == entries ? parents : null;
            }

            at += (int)next;
        }

        return parents;
    }

    /// <summary>
    /// The folder holding each name, by its 128-bit identity, from a
    /// <c>FILE_LINKS_FULL_ID_INFORMATION</c>, or null where an entry does
    /// not fit (ADR-0187 Amendment 1). Each entry gives the offset to the
    /// next, the folder's sixteen-byte identity straight after it, the name's
    /// length and the name.
    /// </summary>
    public static IReadOnlyList<UInt128>? ParentsOfFullIds(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 8)
        {
            return null;
        }

        var entries = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        var parents = new List<UInt128>();
        var at = 8;
        for (var entry = 0u; entry < entries; entry++)
        {
            if (at < 0 || at + FullIdEntryHeaderLength > buffer.Length)
            {
                return null;
            }

            var next = BinaryPrimitives.ReadUInt32LittleEndian(buffer[at..]);
            parents.Add(BinaryPrimitives.ReadUInt128LittleEndian(buffer[(at + 4)..]));
            if (next == 0)
            {
                return entry + 1 == entries ? parents : null;
            }

            at += (int)next;
        }

        return parents;
    }
}
