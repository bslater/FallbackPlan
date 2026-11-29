using System.Runtime.InteropServices;

namespace FallbackPlan.TestSupport;

/// <summary>
/// A deterministic pseudorandom stream of arbitrary length that holds only
/// one small block: input that can be archived without ever allocating it,
/// which is what lets a bounded-memory claim be measured at a size no test
/// machine could hold. It answers every read where it is asked, eight bytes
/// at a time, so that what the archive measures is the pipeline rather than
/// its source.
/// </summary>
public sealed class SyntheticStream(long length, int seed) : Stream
{
    private readonly byte[] _block = CreateBlock(seed);
    private long _position;
    private long _keyedStretch = -1;
    private ulong _stretchKey;

    private static byte[] CreateBlock(int seed)
    {
        // One 1 MiB pseudorandom block, repeated with a rolling XOR so the
        // content neither compresses to nothing nor repeats exactly (exact
        // repetition would make every cdc segment identical).
        var block = new byte[1024 * 1024];
        new Random(seed).NextBytes(block);
        return block;
    }

    private static ulong KeyFor(long stretch)
    {
        if (stretch == 0)
        {
            return 0;
        }

        // SplitMix64's finaliser: a bijection, so no two stretches share a key.
        var key = (ulong)stretch * 0x9E3779B97F4A7C15UL;
        key = (key ^ (key >> 30)) * 0xBF58476D1CE4E5B9UL;
        key = (key ^ (key >> 27)) * 0x94D049BB133111EBUL;
        return key ^ (key >> 31);
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => length;

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        var take = (int)Math.Min(buffer.Length, length - _position);
        var done = 0;
        while (done < take)
        {
            // A run ends at its mebibyte's edge, where the block comes round
            // again, the mebibyte's salt changes and so may the stretch's key.
            var absolute = _position + done;
            var inBlock = (int)(absolute % _block.Length);
            var run = Math.Min(take - done, _block.Length - inBlock);
            Fill(buffer.Slice(done, run), absolute, inBlock);
            done += run;
        }

        _position += take;
        return take;
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<int>(cancellationToken)
            : ValueTask.FromResult(Read(buffer.Span));

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return cancellationToken.IsCancellationRequested
            ? Task.FromCanceled<int>(cancellationToken)
            : Task.FromResult(Read(buffer.AsSpan(offset, count)));
    }

    private void Fill(Span<byte> destination, long absolute, int inBlock)
    {
        // The per-mebibyte salt is a byte, so it comes round again every
        // 256 MiB, and content that repeats is measured as deduplication:
        // a repeated segment is never compressed, encrypted, packed or
        // uploaded. Each 256 MiB stretch after the first is keyed apart
        // from the others; the first keeps the bytes the suites archiving
        // less than that were measured on.
        var stretch = absolute >> 28;
        if (stretch != _keyedStretch)
        {
            _keyedStretch = stretch;
            _stretchKey = KeyFor(stretch);
        }

        // A byte's salt is its mebibyte's under the byte of the stretch's key
        // that its place in an aligned eight selects, so one eight-byte salt
        // serves every aligned eight of the run.
        Span<byte> salt = stackalloc byte[8];
        var mebibyte = (byte)((absolute >> 20) * 31);
        for (var lane = 0; lane < salt.Length; lane++)
        {
            salt[lane] = (byte)(mebibyte ^ (byte)(_stretchKey >> (lane << 3)));
        }

        var source = _block.AsSpan(inBlock, destination.Length);
        var index = 0;
        while (index < destination.Length && ((absolute + index) & 7) != 0)
        {
            destination[index] = (byte)(source[index] ^ salt[(int)((absolute + index) & 7)]);
            index++;
        }

        var whole = (destination.Length - index) & ~7;
        if (whole > 0)
        {
            var pattern = MemoryMarshal.Read<ulong>(salt);
            var from = MemoryMarshal.Cast<byte, ulong>(source.Slice(index, whole));
            var to = MemoryMarshal.Cast<byte, ulong>(destination.Slice(index, whole));
            for (var word = 0; word < from.Length; word++)
            {
                to[word] = from[word] ^ pattern;
            }

            index += whole;
        }

        while (index < destination.Length)
        {
            destination[index] = (byte)(source[index] ^ salt[(int)((absolute + index) & 7)]);
            index++;
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
