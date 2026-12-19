using System.Buffers.Binary;
using FallbackPlan.Repository.Format.Compression;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// Why a padded record's padding is refused is one whole sentence for each
/// reason (NFR-UX-002, ADR-0031 Amendment 52).
/// </summary>
/// <remarks>
/// Each was a literal of the format project's, which a blob's reader sets
/// after the record's identifier. Each is now a resource of that project's
/// own, with its numbers written invariantly. What padding a conforming
/// writer leaves, and that a reader takes nothing else, is held by
/// <see cref="RecordPaddingTests"/>.
/// </remarks>
[TestClass]
public sealed class PaddingRefusalSentencesTests
{
    private const uint SkippableMagic = 0x184D2A50;

    [TestMethod]
    public void PaddingWithAnotherSkippableMagic_NamesTheOneItMustCarry() =>
        Assert.AreEqual(
            "A zstd-padme-v1 record's padding carries a skippable-frame magic other than 0x184D2A50 (specification 10 §4.2).",
            Refusal(Skippable(magic: SkippableMagic + 1, size: 0, length: 64)));

    [TestMethod]
    public void PaddingShorterThanItsHeader_SaysSo() =>
        Assert.AreEqual(
            "A zstd-padme-v1 record's padding is shorter than a skippable frame's header (specification 10 §4.2).",
            Refusal(Skippable(SkippableMagic, size: null, length: 6)));

    [TestMethod]
    public void PaddingStatingMoreThanTheRecordHolds_NamesBoth() =>
        Assert.AreEqual(
            "A zstd-padme-v1 record's padding states 100 bytes and the record holds 16 (specification 10 §4.2).",
            Refusal(Skippable(SkippableMagic, size: 100, length: 16)));

    [TestMethod]
    public void PaddingThatIsNotAllZero_SaysSo()
    {
        var payload = Skippable(SkippableMagic, size: 4, length: 64);
        payload[10] = 0x01;

        Assert.AreEqual("A zstd-padme-v1 record's padding is not all zero (specification 10 §4.2).", Refusal(payload));
    }

    [TestMethod]
    public void AFrameNotAtItsPaddedLength_NamesBothLengths()
    {
        // An empty skippable frame, then a frame of 1001 bytes.
        Assert.IsTrue(RecordPadding.TryPaddedLength(1001, out var padded));
        Assert.AreNotEqual(1009L, padded);

        Assert.AreEqual(
            "A zstd-padme-v1 record holds a frame of 1001 bytes in 1009, which is not that frame's padded length (specification 10 §4.2).",
            Refusal(Skippable(SkippableMagic, size: 0, length: 1009)));
    }

    /// <summary>A payload of <paramref name="length"/> bytes opening with a skippable frame's magic and, where given, its size.</summary>
    private static byte[] Skippable(uint magic, uint? size, int length)
    {
        var payload = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, magic);
        if (size is { } stated)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), stated);
        }

        return payload;
    }

    private static string? Refusal(byte[] payload)
    {
        Assert.IsFalse(RecordPadding.TryFindFrame(payload, out _, out var refusal));
        return refusal;
    }
}
