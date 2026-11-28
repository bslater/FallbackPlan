using System.Buffers.Binary;
using System.Collections;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// The entries of each folder a tree snapshot holds, by the folder's head
/// tree, kept in a file in its session's spool rather than in memory until the
/// snapshot publishes and the catalogue records them (ADR-0151; ADR-0201
/// Amendment 5). A snapshot of millions of files holds millions of entries,
/// and the walk holds none of them once each folder is written here.
/// </summary>
/// <remarks>
/// The file is the session's alone, opened exclusively and deleted when it
/// closes, beside the session's spill and removed with an abandoned one, as the
/// captured files' log is. It is written in order as the walk closes each
/// folder, or takes one as the snapshot before held it, and read back once in
/// the same order. What it holds is names, kinds and object identifiers. One
/// writer, the walk.
/// </remarks>
internal sealed class CapturedFolderLog : IDisposable
{
    // How many entries one block of a folder holds.
    private const int BlockEntries = 256;

    // An entry's kind, its object and its name's length, little-endian, before
    // the name itself.
    private const int EntryHeaderBytes = sizeof(ushort) + ObjectId.Size + sizeof(ushort);

    private readonly FileStream _stream;
    private readonly MemoryStream _block = new();
    private bool _read;

    private CapturedFolderLog(FileStream stream) => _stream = stream;

    /// <summary>How many folders it holds.</summary>
    public int Count { get; private set; }

    /// <summary>Opens a new, empty log at <paramref name="path"/>.</summary>
    public static CapturedFolderLog Create(string path) => new(new FileStream(
        path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose));

    /// <summary>Writes one folder's entries, after those before it.</summary>
    public void Append(ObjectId treeId, IEnumerable<CatalogueFolderEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (_read)
        {
            throw new InvalidOperationException(Strings.CapturedFolderLog_AppendedAfterRead);
        }

        Span<byte> tree = stackalloc byte[ObjectId.Size];
        treeId.CopyTo(tree);
        _stream.Write(tree);

        // In blocks, so a folder of any size is written as it is walked,
        // without being counted first; a block of none ends it.
        Span<byte> header = stackalloc byte[EntryHeaderBytes];
        var count = 0;
        foreach (var entry in entries)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, ushort.MaxValue, nameof(entries));
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)entry.Kind);
            entry.ObjectId.CopyTo(header[sizeof(ushort)..]);
            BinaryPrimitives.WriteUInt16LittleEndian(header[(sizeof(ushort) + ObjectId.Size)..], (ushort)name.Length);
            _block.Write(header);
            _block.Write(name);
            if (++count == BlockEntries)
            {
                WriteBlock(count);
                count = 0;
            }
        }

        if (count > 0)
        {
            WriteBlock(count);
        }

        WriteBlock(0);
        Count++;
    }

    /// <summary>
    /// Every folder in the order it was written, its entries read from the log
    /// as they are enumerated, once, and only until the next folder is read.
    /// </summary>
    public IEnumerable<(ObjectId TreeId, IEnumerable<CatalogueFolderEntry> Entries)> ReadAll()
    {
        _read = true;
        _stream.Flush();
        _stream.Position = 0;
        var tree = new byte[ObjectId.Size];
        for (var index = 0; index < Count; index++)
        {
            _stream.ReadExactly(tree);
            var entries = new Entries(this);
            yield return (ObjectId.FromBytes(tree), entries);
            entries.Finish();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _block.Dispose();
        _stream.Dispose();
    }

    private void WriteBlock(int count)
    {
        Span<byte> length = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)count);
        _stream.Write(length);
        _stream.Write(_block.GetBuffer(), 0, (int)_block.Length);
        _block.SetLength(0);
    }

    /// <summary>
    /// One folder's entries, read from the log as they are enumerated. The log
    /// reads on from where they end, so whatever is not enumerated is read past
    /// when the folder's turn is over.
    /// </summary>
    private sealed class Entries(CapturedFolderLog log) : IEnumerable<CatalogueFolderEntry>
    {
        private bool _started;
        private bool _ended;

        // Entries are read one at a time, so one enumeration can stop inside a
        // block and the next must go on from there.
        private int _leftInBlock;

        public IEnumerator<CatalogueFolderEntry> GetEnumerator()
        {
            if (_started)
            {
                throw new InvalidOperationException(Strings.CapturedFolderLog_EntriesReadTwice);
            }

            _started = true;
            return Read();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Reads past whatever of the entries was not enumerated.</summary>
        public void Finish()
        {
            _started = true;
            using var rest = Read();
            while (rest.MoveNext())
            {
            }
        }

        private IEnumerator<CatalogueFolderEntry> Read()
        {
            var header = new byte[EntryHeaderBytes];
            while (!_ended)
            {
                if (_leftInBlock == 0)
                {
                    log._stream.ReadExactly(header.AsSpan(0, sizeof(ushort)));
                    _leftInBlock = BinaryPrimitives.ReadUInt16LittleEndian(header);
                    if (_leftInBlock == 0)
                    {
                        _ended = true;
                        yield break;
                    }
                }

                while (_leftInBlock > 0)
                {
                    _leftInBlock--;
                    log._stream.ReadExactly(header);
                    var name = new byte[BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(sizeof(ushort) + ObjectId.Size))];
                    log._stream.ReadExactly(name);
                    yield return new CatalogueFolderEntry(
                        Encoding.UTF8.GetString(name),
                        (EntryKind)BinaryPrimitives.ReadUInt16LittleEndian(header),
                        ObjectId.FromBytes(header.AsSpan(sizeof(ushort), ObjectId.Size)));
                }
            }
        }
    }
}
