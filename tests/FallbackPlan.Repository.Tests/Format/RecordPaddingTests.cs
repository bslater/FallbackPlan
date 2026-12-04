using System.Buffers.Binary;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// The <c>zstd-padme-v1</c> payload (specification 10 §4.2;
/// [ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)):
/// one zstd frame stating its content size, after a skippable frame of zero
/// padding that brings the stored length to the frame's Padmé length. Padmé
/// keeps a length's top ⌊log₂ ⌊log₂ L⌋⌋ + 1 bits and rounds the rest up. A
/// frame already on such a length carries no padding; one off it carries at
/// least the eight bytes a skippable frame's header needs, and the stored
/// length is held to the 64 MiB a record may hold. Establishes NFR-SEC-001's
/// clause on padded stored lengths, with the packing tests.
/// </summary>
[TestClass]
public sealed class RecordPaddingTests
{
    [TestMethod]
    [DataRow(1L, 1L)]
    [DataRow(2L, 2L)]
    [DataRow(9L, 10L)]
    [DataRow(129L, 144L)]
    [DataRow(1_000L, 1_024L)]
    [DataRow(1_025L, 1_088L)]
    [DataRow(3_000L, 3_072L)]
    [DataRow(1_048_576L, 1_048_576L)]
    [DataRow(1_048_577L, 1_081_344L)]
    public void Padme_KeepsTheTopBitsOfALength_AndRoundsTheRestUp(long length, long padded) =>
        Assert.AreEqual(padded, RecordPadding.Padme(length));

    [TestMethod]
    public void Padme_IsMonotonic_LeavesItsOwnLengthsAlone_AndAddsAtMostTwelvePercent()
    {
        var previous = 0L;
        for (var length = 1L; length <= 1 << 20; length++)
        {
            var padded = RecordPadding.Padme(length);
            if (padded < length || padded < previous || RecordPadding.Padme(padded) != padded ||
                (double)(padded - length) / length > 0.12)
            {
                Assert.Fail($"Padmé({length}) = {padded}, after {previous}");
            }

            previous = padded;
        }
    }

    [TestMethod]
    public void APaddedLength_LeavesAFrameOnItsLengthAlone_AndOtherwiseLeavesRoomForTheSkippableHeader()
    {
        Assert.IsTrue(RecordPadding.TryPaddedLength(1_024, out var onBucket));
        Assert.AreEqual(1_024L, onBucket, "already a Padmé length: no padding");

        Assert.IsTrue(RecordPadding.TryPaddedLength(1_000, out var roomy));
        Assert.AreEqual(1_024L, roomy, "24 bytes short of its length, room for a skippable frame");

        Assert.IsTrue(RecordPadding.TryPaddedLength(1_020, out var tight));
        Assert.AreEqual(1_088L, tight, "four bytes short is too few for a skippable header, so the next length");

        for (var frame = 9L; frame <= 70_000; frame++)
        {
            if (!RecordPadding.TryPaddedLength(frame, out var padded) || RecordPadding.Padme(padded) != padded ||
                (padded != frame && padded - frame < RecordPadding.SkippableFrameHeaderLength))
            {
                Assert.Fail($"a frame of {frame} padded to {padded}");
            }
        }
    }

    [TestMethod]
    public void APaddedLength_NeverPassesWhatARecordMayHold()
    {
        Assert.IsTrue(RecordPadding.TryPaddedLength(FormatLimits.MaxRecordStoredLength, out var atLimit));
        Assert.AreEqual((long)FormatLimits.MaxRecordStoredLength, atLimit);

        Assert.IsTrue(RecordPadding.TryPaddedLength(FormatLimits.MaxRecordStoredLength - 100, out var under));
        Assert.AreEqual((long)FormatLimits.MaxRecordStoredLength, under);

        Assert.IsFalse(
            RecordPadding.TryPaddedLength(FormatLimits.MaxRecordStoredLength - 4, out _),
            "four bytes short of 64 MiB cannot be padded within it");
        Assert.IsFalse(RecordPadding.TryPaddedLength(FormatLimits.MaxRecordStoredLength + 1L, out _));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(255)]
    [DataRow(256)]
    [DataRow(65_791)]
    [DataRow(65_792)]
    [DataRow(131_072)]
    [DataRow(131_073)]
    [DataRow(300_000)]
    public void ARawFrame_StatesItsContentSize_AndDecompressesToItsContent(int length)
    {
        var content = RandomNumberGenerator.GetBytes(length);
        var frame = new byte[RecordPadding.RawFrameLength(length)];

        Assert.AreEqual(frame.Length, RecordPadding.WriteRawFrame(content, frame));
        Assert.AreEqual((ulong)length, ZstdSegmentDecompressor.FrameContentSize(frame));

        using var decompressor = new ZstdSegmentDecompressor();
        var decompressed = new byte[length];
        decompressor.Decompress(frame, decompressed);
        SequenceAssert.AreEqual(content, decompressed);
    }

    [TestMethod]
    public void APaddedPayload_HoldsItsFrameAfterOneSkippableFrameOfZeroes()
    {
        var frame = RawFrameOf(3_000);
        var payload = Padded(frame);

        Assert.AreEqual(3_072, payload.Length);
        Assert.AreEqual(0x184D2A50u, BinaryPrimitives.ReadUInt32LittleEndian(payload));
        Assert.AreEqual((uint)(payload.Length - frame.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)));

        Assert.IsTrue(RecordPadding.TryFindFrame(payload, out var offset, out var refusal), refusal);
        Assert.AreEqual(payload.Length - frame.Length, offset);
        SequenceAssert.AreEqual(frame, payload[offset..]);
    }

    [TestMethod]
    public void AFrameOnItsPadmeLength_IsItsOwnPayload()
    {
        // 1 014 bytes framed raw: magic, descriptor, a two-byte size and
        // one block's header make 1 024.
        var frame = RawFrameOf(1_014);
        Assert.AreEqual(1_024, frame.Length);

        Assert.IsTrue(RecordPadding.TryFindFrame(frame, out var offset, out var refusal), refusal);
        Assert.AreEqual(0, offset);
    }

    [TestMethod]
    public void PaddingThatIsNotZero_IsRefused()
    {
        var payload = Padded(RawFrameOf(3_000));
        payload[20] = 1;

        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));
        Assert.Contains("zero", refusal!, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AnotherSkippableMagic_IsRefused()
    {
        var payload = Padded(RawFrameOf(3_000));
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 0x184D2A51);

        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));
        Assert.IsNotNull(refusal);
    }

    [TestMethod]
    public void PaddingThatStatesMoreThanThePayloadHolds_IsRefused()
    {
        var payload = Padded(RawFrameOf(3_000));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), (uint)payload.Length);

        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));
        Assert.IsNotNull(refusal);
    }

    [TestMethod]
    public void AStoredLengthThatIsNotTheFramesPaddedLength_IsRefused()
    {
        // More padding than the rule gives: the frame's length is a fact a
        // conforming writer pads by one rule, so any other stored length was
        // not written by one.
        var frame = RawFrameOf(3_000);
        var tooLong = new byte[4_096];
        RecordPadding.WritePadding(tooLong.AsSpan(0, tooLong.Length - frame.Length));
        frame.CopyTo(tooLong.AsSpan(tooLong.Length - frame.Length));

        Assert.IsFalse(RecordPadding.TryFindFrame(tooLong, out _, out var padded));
        Assert.Contains("padded length", padded!, StringComparison.Ordinal);

        // And none where the rule gives some.
        Assert.IsFalse(RecordPadding.TryFindFrame(frame, out _, out var unpadded));
        Assert.Contains("padded length", unpadded!, StringComparison.Ordinal);
    }

    [TestMethod]
    public void PaddingBeforeAFrameAlreadyOnItsLength_IsRefused()
    {
        var frame = RawFrameOf(1_014);
        var payload = new byte[frame.Length + 64];
        RecordPadding.WritePadding(payload.AsSpan(0, 64));
        frame.CopyTo(payload.AsSpan(64));

        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));
        Assert.IsNotNull(refusal);
    }

    private static byte[] RawFrameOf(int length)
    {
        var frame = new byte[RecordPadding.RawFrameLength(length)];
        RecordPadding.WriteRawFrame(RandomNumberGenerator.GetBytes(length), frame);
        return frame;
    }

    private static byte[] Padded(byte[] frame)
    {
        Assert.IsTrue(RecordPadding.TryPaddedLength(frame.Length, out var padded));
        var payload = new byte[padded];
        RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        return payload;
    }
}
