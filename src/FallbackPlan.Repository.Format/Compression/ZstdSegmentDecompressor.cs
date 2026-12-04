using System.Buffers.Binary;
using ZstdSharp;
using FallbackPlan.Repository.Format.Resources;

namespace FallbackPlan.Repository.Format.Compression;

/// <summary>
/// The read side of <c>zstd-v1</c> (specification 10 §4.1), usable without
/// any writer configuration: a reader knows only the record's
/// <c>logical_length</c>, which is the exact output size it enforces. The
/// decoder window is capped at 2<sup>26</sup> — the 64 MiB record limit — so
/// a hostile frame header cannot demand unbounded memory.
/// </summary>
/// <remarks>Wraps one stateful decompressor context; not thread-safe.</remarks>
public sealed class ZstdSegmentDecompressor : IDisposable
{
    private readonly Decompressor _decompressor = new();

    /// <summary>Creates a decompressor with the bounded window.</summary>
    public ZstdSegmentDecompressor()
    {
        _decompressor.SetParameter(ZstdSharp.Unsafe.ZSTD_dParameter.ZSTD_d_windowLogMax, 26);
    }

    /// <summary>
    /// Decompresses a stored frame into exactly
    /// <paramref name="destination"/> — the record's <c>logical_length</c>.
    /// </summary>
    /// <exception cref="CompressionFormatException">
    /// The frame is malformed, produces more or fewer bytes than the record's
    /// logical length, or carries trailing input (specification 10 §4.1).
    /// </exception>
    public void Decompress(ReadOnlySpan<byte> stored, Span<byte> destination)
    {
        int produced;

        try
        {
            // The library refuses output beyond the destination (the bomb
            // defence) and refuses trailing input bytes after the frame —
            // both verified behaviours, both mapped to the same refusal.
            produced = _decompressor.Unwrap(stored, destination);
        }
        catch (ZstdException exception)
        {
            throw new CompressionFormatException(Strings.ZstdSegmentDecompressor_StoredBytesNotOneStandard,
                exception);
        }

        if (produced != destination.Length)
        {
            throw new CompressionFormatException(Strings.FormatZstdSegmentDecompressor_FrameProducedBytesRecordS(produced, destination.Length));
        }
    }

    /// <summary>
    /// The content size a frame's header states, or null when it states none
    /// or the bytes do not begin a frame a conforming encoder wrote (RFC 8878
    /// §3.1.1.1). Read from the header alone, so it costs nothing and decides
    /// nothing: a caller that sizes a buffer from it bounds it first, and
    /// <see cref="Decompress"/> still refuses a frame that produces any other
    /// number of bytes.
    /// </summary>
    /// <remarks>
    /// This is where a format-9 record read by its span finds its plaintext
    /// length, its header stating none (10 §4.1, ADR-0223). Every frame the
    /// codec writes states it: a one-shot compression knows its input's size
    /// and writes it unless told not to.
    /// </remarks>
    /// <param name="frame">The stored bytes, beginning with the frame.</param>
    public static ulong? FrameContentSize(ReadOnlySpan<byte> frame)
    {
        const uint Magic = 0xFD2FB528;
        if (frame.Length < 5 || BinaryPrimitives.ReadUInt32LittleEndian(frame) != Magic)
        {
            return null;
        }

        var descriptor = frame[4];
        if ((descriptor & 0x08) != 0)
        {
            return null;
        }

        var contentSizeFlag = descriptor >> 6;
        var singleSegment = (descriptor & 0x20) != 0;
        var dictionaryIdLength = (descriptor & 0x03) switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            _ => 4,
        };
        var contentSizeLength = contentSizeFlag switch
        {
            0 => singleSegment ? 1 : 0,
            1 => 2,
            2 => 4,
            _ => 8,
        };

        if (contentSizeLength == 0)
        {
            return null;
        }

        var offset = 5 + (singleSegment ? 0 : 1) + dictionaryIdLength;
        if (frame.Length < offset + contentSizeLength)
        {
            return null;
        }

        var field = frame.Slice(offset, contentSizeLength);
        return contentSizeLength switch
        {
            1 => field[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(field) + 256UL,
            4 => BinaryPrimitives.ReadUInt32LittleEndian(field),
            _ => BinaryPrimitives.ReadUInt64LittleEndian(field),
        };
    }

    /// <inheritdoc />
    public void Dispose() => _decompressor.Dispose();
}
