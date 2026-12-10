using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.TestSupport;
using ZstdSharp;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// A padded record's raw frame, read without the decoder
/// ([ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)
/// Amendment 1; specification 10 §4.2). A writer frames a record whose
/// content did not compress in one shape: one single-segment frame with no
/// checksum and no dictionary, its content size in the smallest field that
/// states it, then raw blocks of at most 128 KiB, the last flagged. A frame
/// of exactly that shape, stating the record's length and ending where the
/// payload does, has its blocks' content copied out, byte for byte what the
/// decoder gives. Every other frame is declined, and the decoder's answer is
/// the read's, its refusals included. Establishes NFR-SEC-001's clause on
/// padded stored lengths for a read that takes a raw frame's content
/// directly, and FR-ARCH-005's record stored uncompressed, read back as it
/// was stored.
/// </summary>
/// <remarks>
/// Each frame the copy declines is also given to the decoder here, so that
/// what a reader answers for it is pinned as well as who answers.
/// </remarks>
[TestClass]
public sealed class RawFrameCopyTests
{
    private const int Block = 128 * 1024;

    private static readonly byte[] Magic = [0x28, 0xB5, 0x2F, 0xFD];

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(255)]
    [DataRow(256)]
    [DataRow(8_000)]
    [DataRow(65_791)]
    [DataRow(65_792)]
    [DataRow(Block - 1)]
    [DataRow(Block)]
    [DataRow(Block + 1)]
    [DataRow(2 * Block)]
    [DataRow(300_000)]
    public void TheWritersRawFrame_IsCopiedOut_AsTheDecoderGivesIt(int length)
    {
        var content = RandomNumberGenerator.GetBytes(length);
        var frame = RawFrameOf(content);

        var copied = new byte[length];
        Assert.IsTrue(RecordPadding.TryCopyRawFrame(frame, copied));
        SequenceAssert.AreEqual(content, copied);

        var (decoded, refusal) = Decoded(frame, length);
        Assert.IsNull(refusal, refusal);
        SequenceAssert.AreEqual(decoded!, copied);
    }

    [TestMethod]
    public void TheLargestRawFrameARecordHolds_IsCopiedOut_AsTheDecoderGivesIt()
    {
        // 512 blocks' headers, a four-byte size, the magic and the descriptor
        // bring this much content to a frame of exactly 64 MiB, a Padmé
        // length that needs no padding. A byte more cannot be padded within
        // what a record may hold.
        const int largest = 67_107_319;
        Assert.AreEqual(FormatLimits.MaxRecordStoredLength, RecordPadding.RawFrameLength(largest));
        Assert.IsTrue(RecordPadding.TryPaddedLength(RecordPadding.RawFrameLength(largest), out var stored));
        Assert.AreEqual((long)FormatLimits.MaxRecordStoredLength, stored);
        Assert.IsFalse(RecordPadding.TryPaddedLength(RecordPadding.RawFrameLength(largest + 1), out _));

        var content = RandomNumberGenerator.GetBytes(largest);
        var frame = RawFrameOf(content);

        var copied = new byte[largest];
        Assert.IsTrue(RecordPadding.TryCopyRawFrame(frame, copied));
        Assert.IsTrue(content.AsSpan().SequenceEqual(copied), "the copy is the content");

        var (decoded, refusal) = Decoded(frame, largest);
        Assert.IsNull(refusal, refusal);
        Assert.IsTrue(decoded.AsSpan().SequenceEqual(copied), "and what the decoder gives");
    }

    [TestMethod]
    public void RawBlocksSplitOtherwiseThanTheWritersAreStillTheShape_AndAreCopiedOut()
    {
        // 10 §4.2 asks for raw blocks of at most 128 KiB, the last flagged,
        // and says nothing of where a block ends; the writer fills each but
        // the last. An empty block is a block.
        var content = RandomNumberGenerator.GetBytes(300);
        byte[] frame =
        [
            .. Magic, 0x60, .. TwoByteSize(300),
            .. BlockHeader(100, type: 0, last: false), .. content[..100],
            .. BlockHeader(0, type: 0, last: false),
            .. BlockHeader(200, type: 0, last: true), .. content[100..],
        ];

        var copied = new byte[300];
        Assert.IsTrue(RecordPadding.TryCopyRawFrame(frame, copied));
        SequenceAssert.AreEqual(content, copied);
        SequenceAssert.AreEqual(Decoded(frame, 300).Plaintext!, copied);
    }

    [TestMethod]
    public void ACompressedFrame_IsLeftToTheDecoder()
    {
        var content = Enumerable.Repeat("a record that compresses "u8.ToArray(), 200).SelectMany(text => text).ToArray();
        using var codec = new ZstdSegmentCodec(level: 3, maximumSegmentBytes: 65_536);
        var frame = new byte[content.Length];
        Assert.IsTrue(codec.TryCompressForStorage(content, 50, frame, out var written));

        AssertLeftToTheDecoder(frame[..written], content.Length, content);
    }

    [TestMethod]
    public void AnRleBlock_IsLeftToTheDecoder()
    {
        byte[] frame = [.. Magic, 0x20, 200, .. BlockHeader(200, type: 1, last: true), 0x5A];

        AssertLeftToTheDecoder(frame, 200, [.. Enumerable.Repeat((byte)0x5A, 200)]);
    }

    [TestMethod]
    public void AReservedBlockType_IsLeftToTheDecoder_WhichRefusesIt()
    {
        byte[] frame = [.. Magic, 0x20, 1, .. BlockHeader(1, type: 3, last: true), 0x5A];

        AssertLeftToTheDecoder(frame, 1, decoderGives: null);
    }

    [TestMethod]
    public void AFrameCarryingAChecksum_IsLeftToTheDecoder()
    {
        // A stock encoder frames content that does not compress in raw
        // blocks too, and asked for a checksum it is the writer's frame but
        // for the descriptor's checksum flag and the four bytes after it.
        var content = RandomNumberGenerator.GetBytes(8_000);
        using var encoder = new Compressor(3);
        encoder.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        var frame = encoder.Wrap(content).ToArray();

        var writers = RawFrameOf(content);
        Assert.AreEqual(writers.Length + 4, frame.Length);
        Assert.AreEqual((byte)(writers[4] | 0x04), frame[4]);
        SequenceAssert.AreEqual(writers[5..], frame[5..^4]);

        AssertLeftToTheDecoder(frame, content.Length, content);
    }

    [TestMethod]
    public void AFrameThatSetsTheChecksumFlagAndCarriesNone_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(200));
        frame[4] |= 0x04;

        AssertLeftToTheDecoder(frame, 200, decoderGives: null);
    }

    [TestMethod]
    public void ADescriptorBitTheWriterLeavesClear_IsLeftToTheDecoder()
    {
        var content = RandomNumberGenerator.GetBytes(200);

        // The unused bit, which the decoder ignores.
        var unused = RawFrameOf(content);
        unused[4] |= 0x10;
        AssertLeftToTheDecoder(unused, 200, content);

        // The reserved bit, which it refuses.
        var reserved = RawFrameOf(content);
        reserved[4] |= 0x08;
        AssertLeftToTheDecoder(reserved, 200, decoderGives: null);

        // A dictionary's identifier, which names a dictionary it does not hold.
        byte[] dictionary = [.. Magic, 0x21, 0x07, 200, .. BlockHeader(200, type: 0, last: true), .. content];
        AssertLeftToTheDecoder(dictionary, 200, decoderGives: null);
    }

    [TestMethod]
    public void AContentSizeInALongerFieldThanItNeeds_IsLeftToTheDecoder()
    {
        var content = RandomNumberGenerator.GetBytes(200);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, 200);
        byte[] frame = [.. Magic, 0xA0, .. size, .. BlockHeader(200, type: 0, last: true), .. content];

        AssertLeftToTheDecoder(frame, 200, content);
    }

    [TestMethod]
    public void AFrameThatIsNotSingleSegment_IsLeftToTheDecoder()
    {
        // A window descriptor of 128 KiB in place of the single-segment flag.
        var content = RandomNumberGenerator.GetBytes(3_000);
        byte[] frame = [.. Magic, 0x40, 0x38, .. TwoByteSize(3_000), .. BlockHeader(3_000, type: 0, last: true), .. content];

        AssertLeftToTheDecoder(frame, 3_000, content);
    }

    [TestMethod]
    public void AFrameUnderAnotherMagic_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(200));
        frame[0] ^= 0x01;

        AssertLeftToTheDecoder(frame, 200, decoderGives: null);
    }

    [TestMethod]
    public void BytesThatBeginNoFrame_AreLeftToTheDecoder_WhichRefusesThem()
    {
        AssertLeftToTheDecoder([], 200, decoderGives: null);
        AssertLeftToTheDecoder(Magic, 200, decoderGives: null);
        AssertLeftToTheDecoder([.. Magic, 0x20], 200, decoderGives: null);

        // Padding the reader has not stepped over.
        var payload = new byte[64];
        RecordPadding.WritePadding(payload);
        AssertLeftToTheDecoder(payload, 200, decoderGives: null);
    }

    [TestMethod]
    public void AFrameThatEndsInsideItsLastBlock_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(8_000));

        AssertLeftToTheDecoder(frame[..^1], 8_000, decoderGives: null);
    }

    [TestMethod]
    public void AFrameThatEndsInsideABlockHeader_IsLeftToTheDecoder_WhichRefusesIt()
    {
        // Magic, descriptor and a four-byte size, the first block whole, and
        // two of the next block's three header bytes.
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(300_000));

        AssertLeftToTheDecoder(frame[..(9 + 3 + Block + 2)], 300_000, decoderGives: null);
    }

    [TestMethod]
    public void ABlockStatingMoreThanTheFrameHolds_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var content = RandomNumberGenerator.GetBytes(200);
        byte[] frame = [.. Magic, 0x20, 200, .. BlockHeader(0x1F_FFFF, type: 0, last: true), .. content];

        AssertLeftToTheDecoder(frame, 200, decoderGives: null);
    }

    [TestMethod]
    public void ARawBlockLongerThan128KiB_IsLeftToTheDecoder()
    {
        // RFC 8878 holds a block to 128 KiB, and so does 10 §4.2; this
        // decoder reads a longer raw block all the same. The copy does not,
        // so a decoder that holds the limit loses nothing to it.
        var content = RandomNumberGenerator.GetBytes(Block + 1);
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, Block + 1);
        byte[] frame = [.. Magic, 0xA0, .. size, .. BlockHeader(Block + 1, type: 0, last: true), .. content];

        AssertLeftToTheDecoder(frame, Block + 1, content);
    }

    [TestMethod]
    public void AStatedSizeTheBlocksDoNotMake_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var content = RandomNumberGenerator.GetBytes(8_000);

        var more = RawFrameOf(content);
        BinaryPrimitives.WriteUInt16LittleEndian(more.AsSpan(5), 8_001 - 256);
        AssertLeftToTheDecoder(more, 8_001, decoderGives: null);

        var fewer = RawFrameOf(content);
        BinaryPrimitives.WriteUInt16LittleEndian(fewer.AsSpan(5), 7_999 - 256);
        AssertLeftToTheDecoder(fewer, 7_999, decoderGives: null);
    }

    [TestMethod]
    public void AFrameStatingALengthOtherThanTheRecords_IsLeftToTheDecoder_WhichRefusesIt()
    {
        // A footer states the record's length, and the frame another.
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(8_000));

        AssertLeftToTheDecoder(frame, 8_001, decoderGives: null);
        AssertLeftToTheDecoder(frame, 7_999, decoderGives: null);
    }

    [TestMethod]
    public void BytesAfterTheFrame_AreLeftToTheDecoder()
    {
        var content = RandomNumberGenerator.GetBytes(200);
        var frame = RawFrameOf(content);

        AssertLeftToTheDecoder([.. frame, 0xAB, 0xCD, 0xEF], 200, decoderGives: null);

        // A skippable frame after it, which the decoder steps over.
        AssertLeftToTheDecoder([.. frame, 0x50, 0x2A, 0x4D, 0x18, 0, 0, 0, 0], 200, content);
    }

    [TestMethod]
    public void ALastBlockNotFlaggedLast_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(8_000));
        frame[7] &= 0xFE;

        AssertLeftToTheDecoder(frame, 8_000, decoderGives: null);
    }

    [TestMethod]
    public void ABlockFlaggedLastBeforeTheContentIsWhole_IsLeftToTheDecoder_WhichRefusesIt()
    {
        var frame = RawFrameOf(RandomNumberGenerator.GetBytes(300_000));
        frame[9] |= 0x01;

        AssertLeftToTheDecoder(frame, 300_000, decoderGives: null);
    }

    /// <summary>
    /// The copy declines the frame, and the decoder gives
    /// <paramref name="decoderGives"/>, or refuses it where that is null.
    /// </summary>
    private static void AssertLeftToTheDecoder(byte[] frame, int length, byte[]? decoderGives)
    {
        Assert.IsFalse(RecordPadding.TryCopyRawFrame(frame, new byte[length]), "the copy declines it");

        var (decoded, refusal) = Decoded(frame, length);
        if (decoderGives is null)
        {
            Assert.IsNotNull(refusal, "the decoder refuses it");
        }
        else
        {
            Assert.IsNull(refusal, refusal);
            SequenceAssert.AreEqual(decoderGives, decoded!);
        }
    }

    private static (byte[]? Plaintext, string? Refusal) Decoded(byte[] frame, int length)
    {
        using var decompressor = new ZstdSegmentDecompressor();
        var plaintext = new byte[length];
        try
        {
            decompressor.Decompress(frame, plaintext);
            return (plaintext, null);
        }
        catch (CompressionFormatException refusal)
        {
            return (null, refusal.Message);
        }
    }

    private static byte[] RawFrameOf(byte[] content)
    {
        var frame = new byte[RecordPadding.RawFrameLength(content.Length)];
        RecordPadding.WriteRawFrame(content, frame);
        return frame;
    }

    private static byte[] TwoByteSize(int length)
    {
        var field = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)(length - 256));
        return field;
    }

    private static byte[] BlockHeader(int size, int type, bool last)
    {
        var header = (size << 3) | (type << 1) | (last ? 1 : 0);
        return [(byte)header, (byte)(header >> 8), (byte)(header >> 16)];
    }
}
