using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// Exercises the zstd segment codec (specification 10 §4): single standard
/// frame, threshold-gated storage, and the reader-side limits that make a
/// compression bomb a refusal instead of an allocation. Every frame the codec
/// writes states its content size, which is where a format-9 record read with
/// no footer finds its plaintext length (10 §4.1, ADR-0223).
/// </summary>
[TestClass]
public sealed class ZstdSegmentCodecTests
{
    private static readonly SegmentSize SixtyFourKiB = SegmentSize.Create(64 * 1024);

    private static ZstdSegmentCodec CreateCodec() => new(level: 3, SixtyFourKiB);

    private static byte[] Compressible(int length) =>
        [.. Enumerable.Repeat("compressible segment content "u8.ToArray(), length / 29 + 1).SelectMany(text => text).Take(length)];

    [TestMethod]
    public void ZstdSegmentCodec_CompressedThenDecompressed_RoundTripsByteIdentically()
    {
        using var codec = CreateCodec();
        var plaintext = Compressible(50_000);
        var frame = new byte[plaintext.Length];

        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));
        Assert.IsTrue(written < plaintext.Length);

        var restored = new byte[plaintext.Length];
        codec.Decompress(frame.AsSpan(0, written), restored);

        SequenceAssert.AreEqual(plaintext, restored);
    }

    [TestMethod]
    public void ZstdSegmentCodec_AnyOutput_IsASingleStandardZstdFrame()
    {
        using var codec = CreateCodec();
        var plaintext = Compressible(10_000);
        var frame = new byte[plaintext.Length];

        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));

        // RFC 8878 frame magic, little-endian 0xFD2FB528 (specification 10 §4.1).
        SequenceAssert.AreEqual(new byte[] { 0x28, 0xB5, 0x2F, 0xFD }, frame[..4]);
    }

    [TestMethod]
    public void ZstdSegmentCodec_InputIsIncompressible_StoresItUncompressed()
    {
        using var codec = CreateCodec();
        var plaintext = new byte[10_000];
        RandomNumberGenerator.Fill(plaintext);
        var frame = new byte[plaintext.Length];

        Assert.IsFalse(codec.TryCompressForStorage(plaintext, 50, frame, out var written));
        Assert.AreEqual(0, written);
    }

    [TestMethod]
    public void ZstdSegmentCodec_FrameSavesLessThanTheThresholdAsks_StoresItUncompressed()
    {
        // Half repetitive, half random: a frame of a little over half the
        // plaintext, which fits the destination and saves too little at 900.
        using var codec = CreateCodec();
        var plaintext = Compressible(10_000);
        RandomNumberGenerator.Fill(plaintext.AsSpan(5_000));
        var frame = new byte[plaintext.Length];

        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var smallSaving));
        Assert.IsGreaterThan(plaintext.Length / 10, smallSaving);

        Assert.IsFalse(codec.TryCompressForStorage(plaintext, 900, frame, out var written));
        Assert.AreEqual(0, written);
    }

    [TestMethod]
    public void Decompress_WhenTheFrameExceedsTheLogicalLength_ShouldThrow()
    {
        // A record's logical_length is the hard output limit (10 §4.1): a
        // frame claiming more is refused, never allocated for.
        using var codec = CreateCodec();
        var plaintext = Compressible(20_000);
        var frame = new byte[plaintext.Length];
        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));

        Assert.ThrowsExactly<CompressionFormatException>(() =>
            codec.Decompress(frame.AsSpan(0, written), new byte[10_000]));
    }

    [TestMethod]
    public void Decompress_WhenTheResultIsShorterThanDeclared_ShouldThrow()
    {
        using var codec = CreateCodec();
        var plaintext = Compressible(10_000);
        var frame = new byte[plaintext.Length];
        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));

        Assert.ThrowsExactly<CompressionFormatException>(() =>
            codec.Decompress(frame.AsSpan(0, written), new byte[20_000]));
    }

    [TestMethod]
    public void Decompress_WhenBytesTrailTheFrame_ShouldThrow()
    {
        using var codec = CreateCodec();
        var plaintext = Compressible(10_000);
        var frame = new byte[plaintext.Length + 4];
        Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));
        frame[written] = 0xAA; // trailing garbage — multi-frame and skippable frames are forbidden

        Assert.ThrowsExactly<CompressionFormatException>(() =>
            codec.Decompress(frame.AsSpan(0, written + 1), new byte[plaintext.Length]));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(20)]
    [DataRow(-1)]
    public void ZstdSegmentCodec_CompressionLevelIsOutOfRange_IsRefused(int level)
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ZstdSegmentCodec(level, SixtyFourKiB));
    }

    [TestMethod]
    public void ZstdSegmentCodec_TheStorageThreshold_IsAPermilleValue()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            CompressionThreshold.StoreCompressed(1000, 1, 1001));
    }

    [TestMethod]
    public void FrameContentSize_OfEveryFrameTheCodecWrites_IsTheSegmentsLength()
    {
        // 200 bytes take the one-byte field, 300 to 65 536 the two-byte one.
        using var codec = CreateCodec();
        foreach (var length in new[] { 200, 300, 4_096, 50_000, 65_536 })
        {
            var plaintext = Compressible(length);
            var frame = new byte[plaintext.Length];
            Assert.IsTrue(codec.TryCompressForStorage(plaintext, 50, frame, out var written));

            Assert.AreEqual((ulong)length, ZstdSegmentDecompressor.FrameContentSize(frame.AsSpan(0, written)));
        }

        // And the four-byte one, past 65 791.
        using var large = new ZstdSegmentCodec(level: 3, maximumSegmentBytes: 8 * 1024 * 1024);
        var big = Compressible(3_000_000);
        var bigFrame = new byte[big.Length];
        Assert.IsTrue(large.TryCompressForStorage(big, 50, bigFrame, out var bigWritten));
        Assert.AreEqual(3_000_000UL, ZstdSegmentDecompressor.FrameContentSize(bigFrame.AsSpan(0, bigWritten)));
    }

    [TestMethod]
    public void FrameContentSize_ReadsEachFieldWidth_AsRfc8878LaysItOut()
    {
        // Magic, then the descriptor: FCS flag in bits 7-6, single segment in
        // bit 5, dictionary-id flag in bits 1-0. A window descriptor byte
        // follows unless the frame is a single segment, then the dictionary
        // id, then the content size, little-endian; the two-byte form is
        // offset by 256 (RFC 8878 §3.1.1.1).
        byte[] magic = [0x28, 0xB5, 0x2F, 0xFD];

        Assert.AreEqual(123UL, ZstdSegmentDecompressor.FrameContentSize([.. magic, 0x20, 0x7B]));
        Assert.AreEqual(0x1234UL + 256, ZstdSegmentDecompressor.FrameContentSize([.. magic, 0x40, 0x00, 0x34, 0x12]));
        Assert.AreEqual(0x0A0B0C0DUL, ZstdSegmentDecompressor.FrameContentSize([.. magic, 0xA0, 0x0D, 0x0C, 0x0B, 0x0A]));
        Assert.AreEqual(
            0x0102030405060708UL,
            ZstdSegmentDecompressor.FrameContentSize(
                [.. magic, 0xC1, 0x00, 0x77, 0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01]));
    }

    [TestMethod]
    public void FrameContentSize_OfAFrameThatStatesNone_IsNull()
    {
        // A frame may leave its size out, and a reader with nothing else to
        // go on must then refuse it rather than guess (10 §4.1).
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x28, 0xB5, 0x2F, 0xFD, 0x00, 0x00]));

        using var compressor = new ZstdSharp.Compressor(3);
        compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_contentSizeFlag, 0);
        var frame = compressor.Wrap(Compressible(5_000)).ToArray();
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize(frame));
    }

    [TestMethod]
    public void FrameContentSize_OfBytesThatAreNotAFramesHeader_IsNull()
    {
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([]));
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x28, 0xB5, 0x2F, 0xFD]));
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x28, 0xB5, 0x2F, 0xFC, 0x20, 0x7B]));
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x50, 0x2A, 0x4D, 0x18, 0x20, 0x7B]));
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x28, 0xB5, 0x2F, 0xFD, 0xA0, 0x0D, 0x0C]));

        // The reserved bit set is not a frame a conforming encoder wrote.
        Assert.IsNull(ZstdSegmentDecompressor.FrameContentSize([0x28, 0xB5, 0x2F, 0xFD, 0x28, 0x7B]));
    }
}
