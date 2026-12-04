using System.Text.Json;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// Drives <c>records-v9.json</c> through the real header, associated-data and
/// frame readers (specification 04 §2.1, §4, §6; 10 §4.1;
/// [ADR-0223](../../../docs/adr/0223-format-9-a-records-header-states-no-plaintext-length.md);
/// FR-ARCH-009, NFR-SEC-001): the same record as format 3 frames it and as
/// format 9 does, differing only in <c>logical_length</c>; the 51-byte
/// associated data under the stamp 9; each container's refusal of the other's
/// header; and the content size a Zstandard frame header states, which is
/// where a format-9 record read by its span alone finds its length.
/// </summary>
[TestClass]
public sealed class RecordFramingV9ConformanceTests
{
    private static JsonDocument Vectors { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "records-v9.json")));

    private static JsonElement Inputs => Vectors.RootElement.GetProperty("inputs");

    private static RecordHeader Header()
    {
        var inputs = Inputs;
        return new RecordHeader(
            (ObjectType)inputs.GetProperty("object_type").GetByte(),
            CompressionProfile.ZstdV1,
            EncryptionProfile.Aes256GcmV1,
            inputs.GetProperty("ordinal").GetUInt32(),
            inputs.GetProperty("logical_length").GetUInt64(),
            inputs.GetProperty("stored_length").GetUInt32(),
            ObjectId.FromBytes(Convert.FromHexString(inputs.GetProperty("object_id").GetString()!)));
    }

    private static byte[] Hex(JsonElement element, string name) =>
        Convert.FromHexString(element.GetProperty(name).GetString()!);

    [TestMethod]
    public void TheCommittedHeaders_AreTheRecordAsFormatThreeAndAsFormatNineFrameIt()
    {
        var headers = Vectors.RootElement.GetProperty("header");
        Assert.AreEqual(CompressionProfile.ZstdV1.Value, Inputs.GetProperty("compression_profile").GetUInt16());

        var stated = new byte[RecordHeader.Length];
        Header().WriteTo(stated);
        Assert.AreEqual(headers.GetProperty("stated_format_3").GetString(), Convert.ToHexStringLower(stated));

        var unstated = new byte[RecordHeader.Length];
        Header().WithoutLogicalLength().WriteTo(unstated);
        Assert.AreEqual(headers.GetProperty("unstated_format_9").GetString(), Convert.ToHexStringLower(unstated));

        var parsed = RecordHeader.Parse(unstated, Inputs.GetProperty("format_version").GetUInt16());
        Assert.IsFalse(parsed.StatesLogicalLength);
        Assert.AreEqual(Header().StoredLength, parsed.StoredLength);
    }

    [TestMethod]
    public void EachContainer_RefusesTheOthersHeader()
    {
        foreach (var refusal in Vectors.RootElement.GetProperty("refusals").EnumerateArray())
        {
            var container = refusal.GetProperty("container").GetUInt16();
            Assert.ThrowsExactly<RecordFormatException>(
                () => RecordHeader.Parse(Hex(refusal, "header"), container),
                refusal.GetProperty("why").GetString() ?? string.Empty);
        }
    }

    [TestMethod]
    public void TheCommittedAad_IsFormatThreesUnderTheStampNine()
    {
        var repositoryId = RepositoryId.FromBytes(Hex(Inputs, "repository_id"));
        var aad = new byte[RecordAad.RelocatableLength];
        RecordAad.WriteRelocatable(
            repositoryId,
            Inputs.GetProperty("format_version").GetUInt16(),
            (ObjectType)Inputs.GetProperty("object_type").GetByte(),
            Header().ObjectId,
            aad);

        Assert.AreEqual(Vectors.RootElement.GetProperty("aad").GetString(), Convert.ToHexStringLower(aad));
        Assert.AreEqual(RecordAad.RelocatableLength, Vectors.RootElement.GetProperty("aad_length").GetInt32());
    }

    [TestMethod]
    public void EveryCommittedFrameHeader_StatesTheContentSizeTheVectorSays()
    {
        foreach (var frame in Vectors.RootElement.GetProperty("frame_content_size").EnumerateArray())
        {
            var size = frame.GetProperty("content_size");
            var expected = size.ValueKind == JsonValueKind.Null ? (ulong?)null : size.GetUInt64();
            Assert.AreEqual(
                expected, ZstdSegmentDecompressor.FrameContentSize(Hex(frame, "frame_header")),
                frame.GetProperty("comment").GetString());
        }
    }

    [TestMethod]
    public void TheLengthBound_IsTheLargestARecordMayHold() =>
        Assert.AreEqual(FormatLimits.MaxRecordStoredLength, Vectors.RootElement.GetProperty("length_bound").GetInt32());
}
