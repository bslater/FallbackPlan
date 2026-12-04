using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// Exercises the 54-byte record header byte-exactly against specification
/// 04 §2–§2.1: round-trip, and a named refusal for every field rule. A
/// format-9 container's header states no plaintext length: its
/// <c>logical_length</c> is zero, a stated one is damage, and an earlier
/// container's header stating none is damage as it always was (ADR-0223).
/// </summary>
[TestClass]
public sealed class RecordHeaderTests
{
    private static readonly ObjectId SomeId =
        ObjectId.FromBytes(Enumerable.Range(0, 32).Select(value => (byte)value).ToArray());

    private static RecordHeader Sample() => new(
        ObjectType.SegmentRecord,
        CompressionProfile.ZstdV1,
        EncryptionProfile.Aes256GcmV1,
        ordinal: 47,
        logicalLength: 65_536,
        storedLength: 31_000,
        SomeId);

    private static byte[] SampleBytes()
    {
        var bytes = new byte[RecordHeader.Length];
        Sample().WriteTo(bytes);
        return bytes;
    }

    [TestMethod]
    public void RecordHeader_SerialisedThenParsed_RoundTrips()
    {
        var parsed = RecordHeader.Parse(SampleBytes());

        Assert.AreEqual(ObjectType.SegmentRecord, parsed.ObjectType);
        Assert.AreEqual(CompressionProfile.ZstdV1, parsed.CompressionProfile);
        Assert.AreEqual(EncryptionProfile.Aes256GcmV1, parsed.EncryptionProfile);
        Assert.AreEqual(47u, parsed.Ordinal);
        Assert.AreEqual(65_536UL, parsed.LogicalLength);
        Assert.AreEqual(31_000u, parsed.StoredLength);
        Assert.AreEqual(SomeId, parsed.ObjectId);
    }

    [TestMethod]
    public void RecordHeader_ASerialisedHeader_PlacesEveryFieldAtItsSpecifiedOffset()
    {
        var bytes = SampleBytes();

        Assert.AreEqual(0x52, bytes[0]);                                     // marker
        Assert.AreEqual(0x01, bytes[1]);                                     // object_type
        SequenceAssert.AreEqual(new byte[] { 0x00, 0x01 }, bytes[2..4]);             // compression zstd-v1
        SequenceAssert.AreEqual(new byte[] { 0x00, 0x01 }, bytes[4..6]);             // encryption aes-256-gcm-v1
        SequenceAssert.AreEqual(new byte[] { 0x00, 0x00, 0x00, 0x2F }, bytes[6..10]); // ordinal 47
        Assert.AreEqual(0x00, bytes[10]);                                    // logical_length u64 BE
        SequenceAssert.AreEqual(new byte[] { 0x00, 0x00, 0x79, 0x18 }, bytes[18..22]); // stored_length 31000
        SequenceAssert.AreEqual(SomeId.ToArray(), bytes[22..54]);
    }

    [TestMethod]
    public void RecordHeader_MarkerIsWrong_IsRefused()
    {
        var bytes = SampleBytes();
        bytes[0] = 0x00;

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
    }

    [TestMethod]
    public void RecordHeader_LogicalLengthIsZero_IsADamageFinding()
    {
        var bytes = SampleBytes();
        bytes.AsSpan(10, 8).Clear();

        var exception = Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
        Assert.Contains("damage", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void RecordHeader_StoredLengthExceedsSixtyFourMebibytes_IsRefusedBeforeAllocation()
    {
        var bytes = SampleBytes();
        bytes[18] = 0xFF;
        bytes[19] = 0xFF;
        bytes[20] = 0xFF;
        bytes[21] = 0xFF;

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
    }

    [TestMethod]
    public void RecordHeader_OrdinalExceedsTheMaximum_IsRefused()
    {
        var bytes = SampleBytes();
        bytes[6] = 0x00;
        bytes[7] = 0x01;
        bytes[8] = 0x00;
        bytes[9] = 0x00; // 65 536

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.ZstdV1, EncryptionProfile.Aes256GcmV1,
            65_536, 100, 50, SomeId));
    }

    [TestMethod]
    public void RecordHeader_ObjectTypeIsTheReservedOne_IsRefused()
    {
        var bytes = SampleBytes();
        bytes[1] = 0x07;

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
    }

    [TestMethod]
    public void RecordHeader_ProfileIsUnknown_IsRefusedRatherThanGuessed()
    {
        var unknownCompression = SampleBytes();
        unknownCompression[3] = 0x77;
        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(unknownCompression));

        var unknownEncryption = SampleBytes();
        unknownEncryption[5] = 0x77;
        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(unknownEncryption));
    }

    [TestMethod]
    public void RecordHeader_CompressionIsNoneAndLengthsDisagree_IsRefused()
    {
        var bytes = new byte[RecordHeader.Length];
        new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.None, EncryptionProfile.Aes256GcmV1,
            0, 100, 100, SomeId).WriteTo(bytes);
        bytes[21] = 99; // stored_length 99 != logical_length 100

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
        Assert.ThrowsExactly<ArgumentException>(() => new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.None, EncryptionProfile.Aes256GcmV1,
            0, 100, 99, SomeId));
    }

    [TestMethod]
    public void FormatNineHeader_StatesNoLength_AndEveryOtherFieldIsWhereItWas()
    {
        var bytes = new byte[RecordHeader.Length];
        Sample().WithoutLogicalLength().WriteTo(bytes);

        // logical_length: zero, so the cleartext says nothing of what the
        // record holds. Every other byte is the header format 3 writes.
        SequenceAssert.AreEqual(new byte[8], bytes[10..18]);
        SequenceAssert.AreEqual(SampleBytes()[..10], bytes[..10]);
        SequenceAssert.AreEqual(SampleBytes()[18..], bytes[18..]);

        var parsed = RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths);
        Assert.IsFalse(parsed.StatesLogicalLength);
        Assert.AreEqual(0UL, parsed.LogicalLength);
        Assert.AreEqual(ObjectType.SegmentRecord, parsed.ObjectType);
        Assert.AreEqual(CompressionProfile.ZstdV1, parsed.CompressionProfile);
        Assert.AreEqual(47u, parsed.Ordinal);
        Assert.AreEqual(31_000u, parsed.StoredLength);
        Assert.AreEqual(SomeId, parsed.ObjectId);
    }

    [TestMethod]
    public void APaddedRecordsHeader_ParsesInAFormatNineContainer_AndIsRefusedInOneThatStatesLengths()
    {
        // zstd-padme-v1 (ADR-0224): a padded record's length is stated only
        // inside its ciphertext, which a format-9 container's rule allows and
        // an earlier one's does not (04 §2.1).
        var padded = new RecordHeader(
            ObjectType.SegmentRecord, CompressionProfile.ZstdPadmeV1, EncryptionProfile.Aes256GcmV1,
            ordinal: 3, logicalLength: 3_000, storedLength: 3_072, SomeId);

        var unstated = new byte[RecordHeader.Length];
        padded.WithoutLogicalLength().WriteTo(unstated);
        var parsed = RecordHeader.Parse(unstated, FormatVersions.UnstatedRecordLengths);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1, parsed.CompressionProfile);
        Assert.AreEqual(3_072u, parsed.StoredLength);

        var stated = new byte[RecordHeader.Length];
        padded.WriteTo(stated);
        var exception = Assert.ThrowsExactly<RecordFormatException>(
            () => RecordHeader.Parse(stated, FormatVersions.RelocatableRecords));
        Assert.Contains("zstd-padme-v1", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void FormatNineHeader_StatingALength_IsADamageFinding()
    {
        // A conforming format-9 writer states none, so one that does was not
        // written by one, and reading it would trust a length the cleartext
        // was meant never to carry.
        var exception = Assert.ThrowsExactly<RecordFormatException>(
            () => RecordHeader.Parse(SampleBytes(), FormatVersions.UnstatedRecordLengths));

        Assert.Contains("damage", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("format 9", exception.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void FormatNineHeader_StoredUncompressed_IsHeldToNoLengthItDoesNotState()
    {
        var bytes = new byte[RecordHeader.Length];
        new RecordHeader(
            ObjectType.SegmentRecord,
            CompressionProfile.None,
            EncryptionProfile.Aes256GcmV1,
            ordinal: 3,
            logicalLength: 1_000,
            storedLength: 1_000,
            SomeId).WithoutLogicalLength().WriteTo(bytes);

        var parsed = RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths);

        Assert.AreEqual(CompressionProfile.None, parsed.CompressionProfile);
        Assert.AreEqual(1_000u, parsed.StoredLength);
        Assert.IsFalse(parsed.StatesLogicalLength);
    }

    [TestMethod]
    public void AnEarlierContainersHeader_StatingNoLength_IsStillADamageFinding()
    {
        var bytes = new byte[RecordHeader.Length];
        Sample().WithoutLogicalLength().WriteTo(bytes);

        foreach (var container in new[]
                 {
                     FormatVersions.Symmetric, FormatVersions.SealedDataPlane, FormatVersions.RelocatableRecords,
                 })
        {
            var exception = Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes, container));
            Assert.Contains("damage", exception.Message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.ThrowsExactly<RecordFormatException>(() => RecordHeader.Parse(bytes));
    }

    [TestMethod]
    public void FormatNineHeader_KeepsEveryOtherFieldRule()
    {
        var bytes = new byte[RecordHeader.Length];
        Sample().WithoutLogicalLength().WriteTo(bytes);
        bytes[0] = 0x00;
        Assert.ThrowsExactly<RecordFormatException>(
            () => RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths));

        Sample().WithoutLogicalLength().WriteTo(bytes);
        bytes.AsSpan(18, 4).Fill(0xFF);
        Assert.ThrowsExactly<RecordFormatException>(
            () => RecordHeader.Parse(bytes, FormatVersions.UnstatedRecordLengths));
    }
}
