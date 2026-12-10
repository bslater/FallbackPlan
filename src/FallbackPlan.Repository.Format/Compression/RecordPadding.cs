using System.Buffers.Binary;
using System.Numerics;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Resources;

namespace FallbackPlan.Repository.Format.Compression;

/// <summary>
/// The <c>zstd-padme-v1</c> payload (specification 10 §4.2;
/// [ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)):
/// one Zstandard frame stating its content size, after one skippable frame
/// of zero padding that brings the stored length to the frame's padded
/// length. A frame already on a Padmé length carries no padding.
/// </summary>
/// <remarks>
/// <para>
/// Padmé (Nikitin et al., PETS 2019) keeps a length's top
/// ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits and rounds the rest up: a length then says
/// O(log log L) bits about what it holds, for at most 12 % more. The padding
/// goes first so that a reader skips one header to reach the frame, and so
/// that a stock decoder, which skips a skippable frame, reads the payload as
/// it stands.
/// </para>
/// <para>
/// The stored length is a function of the frame's length alone, and a
/// reader holds a payload to it: a conforming writer has one answer, so any
/// other was not written by one. A record whose content did not compress is
/// framed raw, its blocks copied as they are, because the length a read by
/// span needs must be inside the ciphertext and a raw frame states it for
/// the cost of a few header bytes. A reader copies those blocks back out the
/// same way, and leaves every other frame to the decoder.
/// </para>
/// </remarks>
public static class RecordPadding
{
    /// <summary>A skippable frame's header: its magic and its size, eight bytes.</summary>
    public const int SkippableFrameHeaderLength = 8;

    /// <summary>
    /// The one skippable-frame magic this profile writes, <c>0x184D2A50</c>
    /// (RFC 8878 §3.1.2). The other fifteen are refused, so that a payload
    /// has one encoding.
    /// </summary>
    public const uint SkippableMagic = 0x184D2A50;

    private const uint FrameMagic = 0xFD2FB528;
    private const int MaximumBlockLength = 128 * 1024;
    private const int BlockHeaderLength = 3;

    /// <summary>
    /// The Padmé length of <paramref name="length"/>: its top
    /// ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits kept and the rest rounded up.
    /// </summary>
    public static long Padme(long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length <= 2)
        {
            return length;
        }

        var exponent = BitOperations.Log2((ulong)length);
        var kept = BitOperations.Log2((ulong)exponent) + 1;
        var mask = (1L << (exponent - kept)) - 1;
        return (length + mask) & ~mask;
    }

    /// <summary>
    /// The stored length a frame of <paramref name="frameLength"/> bytes is
    /// padded to: its own where that is a Padmé length, and otherwise the
    /// Padmé length of the frame and a skippable frame's header, which leaves
    /// room for one. False where that would pass the 64 MiB a record may
    /// hold; such a record is stored unpadded.
    /// </summary>
    public static bool TryPaddedLength(long frameLength, out long paddedLength)
    {
        paddedLength = 0;
        if (frameLength <= 0 || frameLength > FormatLimits.MaxRecordStoredLength)
        {
            return false;
        }

        var padded = Padme(frameLength);
        if (padded != frameLength)
        {
            // Padmé is monotonic and leaves its own lengths alone, so where
            // the next length up already leaves room for the header this is
            // that length, and where it does not this is the one after.
            padded = Padme(frameLength + SkippableFrameHeaderLength);
        }

        if (padded > FormatLimits.MaxRecordStoredLength)
        {
            return false;
        }

        paddedLength = padded;
        return true;
    }

    /// <summary>
    /// The length of a raw frame holding <paramref name="contentLength"/>
    /// bytes: its magic, a descriptor, the smallest content-size field that
    /// states the length, and a three-byte header for each block of up to
    /// 128 KiB.
    /// </summary>
    public static int RawFrameLength(int contentLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contentLength);
        var blocks = Math.Max(1, (contentLength + MaximumBlockLength - 1) / MaximumBlockLength);
        return 4 + 1 + ContentSizeFieldLength(contentLength) + (blocks * BlockHeaderLength) + contentLength;
    }

    /// <summary>
    /// Writes <paramref name="content"/> as one single-segment frame of raw
    /// blocks stating its content size (RFC 8878 §3.1.1), and returns the
    /// frame's length.
    /// </summary>
    /// <exception cref="ArgumentException">The destination is shorter than the frame.</exception>
    public static int WriteRawFrame(ReadOnlySpan<byte> content, Span<byte> destination)
    {
        var length = RawFrameLength(content.Length);
        if (destination.Length < length)
        {
            throw new ArgumentException(
                Strings.FormatRecordPadding_DestinationTooShort(destination.Length, content.Length, length),
                nameof(destination));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, FrameMagic);
        var sizeField = ContentSizeFieldLength(content.Length);
        destination[4] = RawFrameDescriptor(sizeField);

        var offset = 5;
        switch (sizeField)
        {
            case 1:
                destination[offset] = (byte)content.Length;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)(content.Length - 256));
                break;
            default:
                BinaryPrimitives.WriteUInt32LittleEndian(destination[offset..], (uint)content.Length);
                break;
        }

        offset += sizeField;
        var remaining = content;
        do
        {
            var block = Math.Min(remaining.Length, MaximumBlockLength);
            var last = block == remaining.Length ? 1 : 0;

            // Block_Type 0, Raw_Block: Block_Size bytes follow as they are.
            var header = (uint)((block << 3) | last);
            destination[offset] = (byte)header;
            destination[offset + 1] = (byte)(header >> 8);
            destination[offset + 2] = (byte)(header >> 16);
            offset += BlockHeaderLength;

            remaining[..block].CopyTo(destination[offset..]);
            offset += block;
            remaining = remaining[block..];
        }
        while (!remaining.IsEmpty);

        return offset;
    }

    /// <summary>
    /// Fills <paramref name="padding"/> with one skippable frame of zeroes.
    /// </summary>
    /// <exception cref="ArgumentException">The span is shorter than a skippable frame's header.</exception>
    public static void WritePadding(Span<byte> padding)
    {
        if (padding.Length < SkippableFrameHeaderLength)
        {
            throw new ArgumentException(
                Strings.FormatRecordPadding_PaddingTooShort(padding.Length), nameof(padding));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(padding, SkippableMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(padding[4..], (uint)(padding.Length - SkippableFrameHeaderLength));
        padding[SkippableFrameHeaderLength..].Clear();
    }

    /// <summary>
    /// Where a padded payload's frame begins, once its padding is found to be
    /// what a conforming writer puts there: one skippable frame of zeroes, or
    /// none, bringing the payload to exactly the frame's padded length.
    /// </summary>
    /// <param name="payload">The record's opened payload.</param>
    /// <param name="frameOffset">Where the frame begins, when found.</param>
    /// <param name="refusal">Why the payload is refused, when it is.</param>
    public static bool TryFindFrame(ReadOnlySpan<byte> payload, out int frameOffset, out string? refusal)
    {
        frameOffset = 0;
        if (payload.Length >= 4 && (BinaryPrimitives.ReadUInt32LittleEndian(payload) & 0xFFFFFFF0) == (SkippableMagic & 0xFFFFFFF0))
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(payload) != SkippableMagic)
            {
                refusal = "A zstd-padme-v1 record's padding carries a skippable-frame magic other than 0x184D2A50 (specification 10 §4.2).";
                return false;
            }

            if (payload.Length < SkippableFrameHeaderLength)
            {
                refusal = "A zstd-padme-v1 record's padding is shorter than a skippable frame's header (specification 10 §4.2).";
                return false;
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
            if (size > (uint)(payload.Length - SkippableFrameHeaderLength))
            {
                refusal = $"A zstd-padme-v1 record's padding states {size} bytes and the record holds {payload.Length} (specification 10 §4.2).";
                return false;
            }

            if (payload.Slice(SkippableFrameHeaderLength, (int)size).ContainsAnyExcept((byte)0))
            {
                refusal = "A zstd-padme-v1 record's padding is not all zero (specification 10 §4.2).";
                return false;
            }

            frameOffset = SkippableFrameHeaderLength + (int)size;
        }

        var frameLength = payload.Length - frameOffset;
        if (!TryPaddedLength(frameLength, out var padded) || padded != payload.Length)
        {
            refusal = $"A zstd-padme-v1 record holds a frame of {frameLength} bytes in {payload.Length}, which is not that frame's padded length (specification 10 §4.2).";
            return false;
        }

        refusal = null;
        return true;
    }

    /// <summary>
    /// Copies a raw frame's content into <paramref name="destination"/>
    /// without a decoder, where the frame is exactly the shape
    /// <see cref="WriteRawFrame"/> gives a record stored as it is
    /// (specification 10 §4.2): one single-segment frame with no checksum and
    /// no dictionary, stating <paramref name="destination"/>'s length in the
    /// smallest field that states it, then raw blocks of at most 128 KiB
    /// whose lengths make that length, the last flagged, ending where
    /// <paramref name="frame"/> does. False for any other frame, which a
    /// decoder reads or refuses as it always has; what
    /// <paramref name="destination"/> then holds is unspecified.
    /// </summary>
    /// <remarks>
    /// A frame of this shape decodes to its blocks' content laid end to end,
    /// so the copy is what a conforming decoder gives. Where the blocks may
    /// end is not part of the shape: the writer fills every block but the
    /// last, and 10 §4.2 asks only that none passes 128 KiB.
    /// </remarks>
    /// <param name="frame">The frame, from its magic to the end of the payload.</param>
    /// <param name="destination">The record's plaintext, as long as the record's length.</param>
    public static bool TryCopyRawFrame(ReadOnlySpan<byte> frame, Span<byte> destination)
    {
        var sizeField = ContentSizeFieldLength(destination.Length);
        var offset = 5 + sizeField;
        if (frame.Length < offset
            || BinaryPrimitives.ReadUInt32LittleEndian(frame) != FrameMagic
            || frame[4] != RawFrameDescriptor(sizeField)
            || ContentSizeOf(frame.Slice(5, sizeField)) != destination.Length)
        {
            return false;
        }

        var copied = 0;
        bool last;
        do
        {
            if (frame.Length - offset < BlockHeaderLength)
            {
                return false;
            }

            var header = frame[offset] | (frame[offset + 1] << 8) | (frame[offset + 2] << 16);
            var size = header >> 3;
            last = (header & 1) != 0;
            offset += BlockHeaderLength;

            // Block_Type 0, Raw_Block, no longer than a block may be, and
            // every byte of it inside the frame and inside the destination.
            if ((header & 0b110) != 0
                || size > MaximumBlockLength
                || size > frame.Length - offset
                || size > destination.Length - copied)
            {
                return false;
            }

            frame.Slice(offset, size).CopyTo(destination[copied..]);
            offset += size;
            copied += size;
        }
        while (!last);

        return copied == destination.Length && offset == frame.Length;
    }

    private static int ContentSizeFieldLength(int contentLength) => contentLength switch
    {
        <= 255 => 1,
        <= 65_791 => 2,
        _ => 4,
    };

    // Single_Segment_flag set, so no window descriptor and the window is the
    // content size; no checksum and no dictionary; Frame_Content_Size_flag
    // naming the size field's length.
    private static byte RawFrameDescriptor(int sizeField) => sizeField switch
    {
        1 => 0x20,
        2 => 0x60,
        _ => 0xA0,
    };

    private static long ContentSizeOf(ReadOnlySpan<byte> sizeField) => sizeField.Length switch
    {
        1 => sizeField[0],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(sizeField) + 256L,
        _ => BinaryPrimitives.ReadUInt32LittleEndian(sizeField),
    };
}
