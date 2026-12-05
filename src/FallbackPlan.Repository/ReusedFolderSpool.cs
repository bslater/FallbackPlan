using System.Buffers.Binary;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using Microsoft.Win32.SafeHandles;

namespace FallbackPlan.Repository;

/// <summary>
/// The folders a run told what changed takes as the snapshot before held
/// them, written as the catalogue reads them at the run's decision and read
/// back when the walk takes them, so the run holds none of them in memory in
/// between (ADR-0186; ADR-0201 Amendment 8).
/// </summary>
/// <remarks>
/// <para>
/// A file in the run's spool, opened exclusively and deleted when it closes;
/// the first a run makes removes any no live run holds, which is what a
/// crashed one leaves. Each reused folder is written once, as one stretch:
/// how many folders it is, then each folder's tree, the access time it
/// states, and its entries. A stretch the catalogue abandons part-way, at a
/// folder that was written as a chain, is let go and written over.
/// </para>
/// <para>
/// One writer and one reader, the run's, never at once. A folder's entries
/// are kept in memory only while that folder is written or read.
/// </para>
/// </remarks>
internal sealed class ReusedFolderSpool : IDisposable
{
    private const string Prefix = "reused-folders-";
    private const string Extension = ".spool";

    // A folder's tree, whether it states an access time and the time, how
    // many entries it has and their bytes, little-endian.
    private const int FolderHeaderBytes = ObjectId.Size + 1 + 8 + 4 + 8;

    // An entry's kind, its object and its name's length, before the name.
    private const int EntryHeaderBytes = sizeof(ushort) + ObjectId.Size + sizeof(ushort);

    private readonly SafeFileHandle _handle;
    private readonly MemoryStream _entries = new();
    private long _end;
    private long _stretch = -1;
    private int _folders;
    private ObjectId _tree;
    private ulong? _accessedAt;
    private int _entryCount;

    private ReusedFolderSpool(SafeFileHandle handle) => _handle = handle;

    /// <summary>Opens a new, empty spool in <paramref name="spoolDirectory"/>.</summary>
    public static ReusedFolderSpool Create(string spoolDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(spoolDirectory);
        Directory.CreateDirectory(spoolDirectory);
        RemoveAbandoned(spoolDirectory);
        var path = Path.Combine(spoolDirectory, $"{Prefix}{Guid.NewGuid():N}{Extension}");
        return new ReusedFolderSpool(
            File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose));
    }

    /// <summary>Starts a reused folder's stretch, and returns where it starts.</summary>
    public long Begin()
    {
        _stretch = _end;
        _folders = 0;
        _end += sizeof(int);
        return _stretch;
    }

    /// <summary>The next folder of the stretch, and the access time its tree states; its entries follow.</summary>
    public void Folder(ObjectId treeId, ulong? accessedAt)
    {
        if (_folders > 0)
        {
            WriteFolder();
        }

        _tree = treeId;
        _accessedAt = accessedAt;
        _entryCount = 0;
        _entries.SetLength(0);
        _folders++;
    }

    /// <summary>The next entry of the folder last given.</summary>
    public void Entry(CatalogueFolderEntry entry)
    {
        var name = Encoding.UTF8.GetBytes(entry.Name);
        Span<byte> header = stackalloc byte[EntryHeaderBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)entry.Kind);
        entry.ObjectId.CopyTo(header[sizeof(ushort)..]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[(sizeof(ushort) + ObjectId.Size)..], checked((ushort)name.Length));
        _entries.Write(header);
        _entries.Write(name);
        _entryCount++;
    }

    /// <summary>Ends the stretch begun last: everything it was given is the folder's.</summary>
    public void End()
    {
        if (_folders > 0)
        {
            WriteFolder();
        }

        Span<byte> count = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(count, _folders);
        RandomAccess.Write(_handle, count, _stretch);
        _stretch = -1;
        _entries.SetLength(0);
    }

    /// <summary>Lets go of the stretch begun last, which the next is written over.</summary>
    public void Abandon()
    {
        _end = _stretch;
        _stretch = -1;
        _entries.SetLength(0);
    }

    /// <summary>
    /// The folders of the stretch at <paramref name="offset"/> in the order
    /// they were written, each with the access time its tree states and its
    /// entries, read a folder at a time.
    /// </summary>
    public IEnumerable<(ObjectId TreeId, ulong? AccessedAt, IReadOnlyList<CatalogueFolderEntry> Entries)> Read(long offset)
    {
        var count = new byte[sizeof(int)];
        ReadExactly(count, offset);
        var folders = BinaryPrimitives.ReadInt32LittleEndian(count);
        var position = offset + sizeof(int);
        var header = new byte[FolderHeaderBytes];
        for (var folder = 0; folder < folders; folder++)
        {
            ReadExactly(header, position);
            var tree = ObjectId.FromBytes(header.AsSpan(0, ObjectId.Size));
            ulong? accessedAt = header[ObjectId.Size] != 0
                ? BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(ObjectId.Size + 1))
                : null;
            var entryCount = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(ObjectId.Size + 9));
            var bytes = new byte[checked((int)BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(ObjectId.Size + 13)))];
            ReadExactly(bytes, position + FolderHeaderBytes);
            position += FolderHeaderBytes + bytes.Length;

            var entries = new List<CatalogueFolderEntry>(entryCount);
            var at = 0;
            for (var entry = 0; entry < entryCount; entry++)
            {
                var span = bytes.AsSpan(at);
                var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[(sizeof(ushort) + ObjectId.Size)..]);
                entries.Add(new CatalogueFolderEntry(
                    Encoding.UTF8.GetString(span.Slice(EntryHeaderBytes, nameLength)),
                    (EntryKind)BinaryPrimitives.ReadUInt16LittleEndian(span),
                    ObjectId.FromBytes(span.Slice(sizeof(ushort), ObjectId.Size))));
                at += EntryHeaderBytes + nameLength;
            }

            yield return (tree, accessedAt, entries);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _entries.Dispose();
        _handle.Dispose();
    }

    private static void RemoveAbandoned(string spoolDirectory)
    {
        foreach (var path in Directory.EnumerateFiles(spoolDirectory, $"{Prefix}*{Extension}"))
        {
            try
            {
                // A live run holds its spool exclusively, so an open that
                // succeeds finds one nobody holds, and closing it deletes it.
                using (File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose))
                {
                }
            }
            catch (IOException)
            {
                // Another run's, still running.
            }
            catch (UnauthorizedAccessException)
            {
                // Not this account's to remove.
            }
        }
    }

    private void WriteFolder()
    {
        var header = new byte[FolderHeaderBytes];
        _tree.CopyTo(header);
        if (_accessedAt is { } time)
        {
            header[ObjectId.Size] = 1;
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(ObjectId.Size + 1), time);
        }

        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(ObjectId.Size + 9), _entryCount);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(ObjectId.Size + 13), _entries.Length);
        RandomAccess.Write(_handle, header, _end);
        RandomAccess.Write(_handle, _entries.GetBuffer().AsSpan(0, (int)_entries.Length), _end + FolderHeaderBytes);
        _end += FolderHeaderBytes + _entries.Length;
        _entries.SetLength(0);
    }

    private void ReadExactly(Span<byte> destination, long offset)
    {
        var read = 0;
        while (read < destination.Length)
        {
            var got = RandomAccess.Read(_handle, destination[read..], offset + read);
            if (got == 0)
            {
                throw new EndOfStreamException();
            }

            read += got;
        }
    }
}
