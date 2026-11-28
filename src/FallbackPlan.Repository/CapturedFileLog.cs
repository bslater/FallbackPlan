using System.Buffers.Binary;
using System.Collections;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// What the catalogue records of one file version a tree snapshot created
/// (architecture 02 §7): its length, the identity and time the next
/// incremental compares, and its metadata digest.
/// </summary>
/// <param name="ObjectId">The version's manifest.</param>
/// <param name="LogicalLength">The version's length.</param>
/// <param name="ModifiedAt">The modification time the next incremental compares.</param>
/// <param name="IdentityDevice">The device of the file's identity at scan time.</param>
/// <param name="IdentityFileId">The file's identity on that device at scan time.</param>
/// <param name="HasAlternateStreams">Whether the version has alternate streams.</param>
/// <param name="MetadataDigest">The digest of the version's metadata, which the next incremental compares.</param>
/// <param name="ContentsOf">
/// A version whose content is another's, the version it was rewritten from,
/// when its own manifest names none of its segments (ADR-0202): what the
/// version needs is then that version's.
/// </param>
internal readonly record struct CapturedFileFacts(
    ObjectId ObjectId,
    ulong LogicalLength,
    ulong? ModifiedAt,
    ulong? IdentityDevice,
    ulong? IdentityFileId,
    bool HasAlternateStreams,
    ReadOnlyMemory<byte>? MetadataDigest,
    ObjectId? ContentsOf);

/// <summary>
/// The catalogue facts of each file version a tree snapshot created, and the
/// objects each needs, kept in a file in its session's spool rather than in
/// memory until the snapshot publishes and the catalogue reads them back
/// (ADR-0201 Amendment 4). A snapshot can capture millions of files, and the
/// walk holds none of them once each is written here.
/// </summary>
/// <remarks>
/// The file is the session's alone, opened exclusively and deleted when it
/// closes, beside the session's spill and removed with an abandoned one. It is
/// written in order as the walk publishes each version and read back once, in
/// the same order. What it holds is object identifiers, lengths, times and
/// identities, which name content without revealing it. One writer, the walk.
/// </remarks>
internal sealed class CapturedFileLog : IDisposable
{
    // ObjectId, flags, logical length, modified time, identity device and
    // file id, and the version whose contents it shares, little-endian.
    private const int HeaderBytes = ObjectId.Size + 1 + (4 * sizeof(ulong)) + ObjectId.Size;

    // How many object identifiers one block of a version's contents holds.
    private const int BlockIds = 1024;

    private const byte HasStreams = 1;
    private const byte HasModified = 2;
    private const byte HasDevice = 4;
    private const byte HasFileId = 8;
    private const byte HasDigest = 16;
    private const byte HasContentsOf = 32;

    private readonly FileStream _stream;
    private readonly byte[] _block = new byte[sizeof(ushort) + (BlockIds * ObjectId.Size)];
    private bool _read;

    private CapturedFileLog(FileStream stream) => _stream = stream;

    /// <summary>How many versions it holds.</summary>
    public int Count { get; private set; }

    /// <summary>Opens a new, empty log at <paramref name="path"/>.</summary>
    public static CapturedFileLog Create(string path) => new(new FileStream(
        path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose));

    /// <summary>Writes one version's facts, and the objects it needs, after those before it.</summary>
    public void Append(in CapturedFileFacts facts, IEnumerable<ObjectId> contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        if (_read)
        {
            throw new InvalidOperationException(Strings.CapturedFileLog_AppendedAfterRead);
        }

        Span<byte> header = stackalloc byte[HeaderBytes];
        facts.ObjectId.CopyTo(header);
        var flags = (byte)((facts.HasAlternateStreams ? HasStreams : 0)
            | (facts.ModifiedAt is null ? 0 : HasModified)
            | (facts.IdentityDevice is null ? 0 : HasDevice)
            | (facts.IdentityFileId is null ? 0 : HasFileId)
            | (facts.MetadataDigest is null ? 0 : HasDigest)
            | (facts.ContentsOf is null ? 0 : HasContentsOf));
        header[ObjectId.Size] = flags;
        var numbers = header[(ObjectId.Size + 1)..];
        BinaryPrimitives.WriteUInt64LittleEndian(numbers, facts.LogicalLength);
        BinaryPrimitives.WriteUInt64LittleEndian(numbers[8..], facts.ModifiedAt ?? 0);
        BinaryPrimitives.WriteUInt64LittleEndian(numbers[16..], facts.IdentityDevice ?? 0);
        BinaryPrimitives.WriteUInt64LittleEndian(numbers[24..], facts.IdentityFileId ?? 0);
        if (facts.ContentsOf is { } contentsOf)
        {
            contentsOf.CopyTo(numbers[32..]);
        }

        _stream.Write(header);
        if (facts.MetadataDigest is { } digest)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(digest.Length, byte.MaxValue, nameof(facts));
            _stream.WriteByte((byte)digest.Length);
            _stream.Write(digest.Span);
        }

        // In blocks, so a version of any number of segments is written as it
        // is read, without being counted first; a block of none ends it.
        var count = 0;
        foreach (var objectId in contents)
        {
            objectId.CopyTo(_block.AsSpan(sizeof(ushort) + (count * ObjectId.Size), ObjectId.Size));
            if (++count == BlockIds)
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
    /// Reads each version back in the order it was written, handing
    /// <paramref name="each"/> its facts and the objects it needs. Those are
    /// read as they are enumerated, once, and only until
    /// <paramref name="each"/> returns.
    /// </summary>
    public void ReadEach(Action<CapturedFileFacts, IEnumerable<ObjectId>> each)
    {
        ArgumentNullException.ThrowIfNull(each);
        _read = true;
        _stream.Flush();
        _stream.Position = 0;
        Span<byte> header = stackalloc byte[HeaderBytes];
        for (var index = 0; index < Count; index++)
        {
            _stream.ReadExactly(header);
            var flags = header[ObjectId.Size];
            var numbers = header[(ObjectId.Size + 1)..];
            ReadOnlyMemory<byte>? digest = null;
            if ((flags & HasDigest) != 0)
            {
                var bytes = new byte[_stream.ReadByte()];
                _stream.ReadExactly(bytes);
                digest = bytes;
            }

            var facts = new CapturedFileFacts(
                ObjectId.FromBytes(header[..ObjectId.Size]),
                BinaryPrimitives.ReadUInt64LittleEndian(numbers),
                (flags & HasModified) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(numbers[8..]) : null,
                (flags & HasDevice) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(numbers[16..]) : null,
                (flags & HasFileId) != 0 ? BinaryPrimitives.ReadUInt64LittleEndian(numbers[24..]) : null,
                (flags & HasStreams) != 0,
                digest,
                (flags & HasContentsOf) != 0 ? ObjectId.FromBytes(numbers[32..(32 + ObjectId.Size)]) : null);

            var contents = new Contents(this);
            each(facts, contents);
            contents.Finish();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _stream.Dispose();

    private void WriteBlock(int count)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_block, (ushort)count);
        _stream.Write(_block, 0, sizeof(ushort) + (count * ObjectId.Size));
    }

    /// <summary>Reads the next block's count, then its identifiers into the block buffer.</summary>
    private int ReadBlock()
    {
        _stream.ReadExactly(_block.AsSpan(0, sizeof(ushort)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(_block);
        _stream.ReadExactly(_block.AsSpan(sizeof(ushort), count * ObjectId.Size));
        return count;
    }

    /// <summary>
    /// One version's contents, read from the log as they are enumerated. The
    /// log reads on from where they end, so whatever is not enumerated is
    /// read past when the version's turn is over.
    /// </summary>
    private sealed class Contents(CapturedFileLog log) : IEnumerable<ObjectId>
    {
        private bool _started;
        private bool _ended;

        public IEnumerator<ObjectId> GetEnumerator()
        {
            if (_started)
            {
                throw new InvalidOperationException(Strings.CapturedFileLog_ContentsReadTwice);
            }

            _started = true;
            return Read();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Reads past whatever of the contents was not enumerated.</summary>
        public void Finish()
        {
            _started = true;
            using var rest = Read();
            while (rest.MoveNext())
            {
            }
        }

        private IEnumerator<ObjectId> Read()
        {
            while (!_ended)
            {
                var count = log.ReadBlock();
                if (count == 0)
                {
                    _ended = true;
                    yield break;
                }

                for (var index = 0; index < count; index++)
                {
                    yield return ObjectId.FromBytes(
                        log._block.AsSpan(sizeof(ushort) + (index * ObjectId.Size), ObjectId.Size));
                }
            }
        }
    }
}
