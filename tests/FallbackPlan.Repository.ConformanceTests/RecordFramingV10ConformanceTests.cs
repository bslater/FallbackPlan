using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// Drives <c>records-v10.json</c> through the real padding, framing and
/// header code (specification 10 §4.2, 04 §2.1;
/// [ADR-0224](../../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md);
/// FR-ARCH-009, NFR-SEC-001): Padmé and the padded-length rule as the
/// specification's own words compute them, raw frames byte for byte, a padded
/// payload and one already on its length, each mutation a reader must refuse,
/// and a padded record's header in the container that allows it and the one
/// that does not.
/// </summary>
[TestClass]
public sealed class RecordFramingV10ConformanceTests
{
    private static JsonDocument Vectors { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "records-v10.json")));

    private static JsonElement Root => Vectors.RootElement;

    private static byte[] Content(JsonElement content)
    {
        if (content.TryGetProperty("hex", out var hex))
        {
            return Convert.FromHexString(hex.GetString()!);
        }

        Assert.AreEqual("byte i is i mod 256", content.GetProperty("rule").GetString());
        return [.. Enumerable.Range(0, content.GetProperty("length").GetInt32()).Select(i => (byte)i)];
    }

    private static byte[] RawFrame(byte[] content)
    {
        var frame = new byte[RecordPadding.RawFrameLength(content.Length)];
        Assert.AreEqual(frame.Length, RecordPadding.WriteRawFrame(content, frame));
        return frame;
    }

    private static byte[] Padded(byte[] frame)
    {
        Assert.IsTrue(RecordPadding.TryPaddedLength(frame.Length, out var stored));
        var payload = new byte[stored];
        if (stored > frame.Length)
        {
            RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
        }

        frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
        return payload;
    }

    [TestMethod]
    public void TheProfile_IsTheOneTheVectorNames()
    {
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1.Value, Root.GetProperty("compression_profile").GetUInt16());
        Assert.AreEqual(
            Root.GetProperty("skippable_magic").GetString(), $"0x{RecordPadding.SkippableMagic:X8}");
    }

    [TestMethod]
    public void Padme_GivesEveryCommittedLength()
    {
        foreach (var pair in Root.GetProperty("padme").EnumerateArray())
        {
            var length = pair.GetProperty("length").GetInt64();
            Assert.AreEqual(pair.GetProperty("padme").GetInt64(), RecordPadding.Padme(length), $"Padmé({length})");
        }
    }

    [TestMethod]
    public void ThePaddedLength_IsEveryCommittedOne_AndNoneWhereTheVectorSaysNone()
    {
        foreach (var pair in Root.GetProperty("padded_length").EnumerateArray())
        {
            var frame = pair.GetProperty("frame_length").GetInt64();
            var stored = pair.GetProperty("stored_length");
            if (stored.ValueKind == JsonValueKind.Null)
            {
                Assert.IsFalse(RecordPadding.TryPaddedLength(frame, out _), $"a frame of {frame}");
            }
            else
            {
                Assert.IsTrue(RecordPadding.TryPaddedLength(frame, out var padded), $"a frame of {frame}");
                Assert.AreEqual(stored.GetInt64(), padded, $"a frame of {frame}");
            }
        }
    }

    [TestMethod]
    public void EveryRawFrame_IsTheCommittedBytes()
    {
        foreach (var vector in Root.GetProperty("raw_frames").EnumerateArray())
        {
            var frame = RawFrame(Content(vector.GetProperty("content")));
            if (vector.TryGetProperty("frame", out var whole))
            {
                Assert.AreEqual(whole.GetString(), Convert.ToHexStringLower(frame));
                continue;
            }

            Assert.AreEqual(vector.GetProperty("frame_length").GetInt32(), frame.Length);
            var header = Convert.FromHexString(vector.GetProperty("frame_header").GetString()!);
            Assert.AreEqual(Convert.ToHexStringLower(header), Convert.ToHexStringLower(frame.AsSpan(0, header.Length)));
            if (vector.TryGetProperty("second_block_header", out var second))
            {
                // The first block is 128 KiB after the frame's nine header
                // bytes and its own three; the second's header follows.
                Assert.AreEqual(second.GetString(), Convert.ToHexStringLower(frame.AsSpan(9 + 3 + (128 * 1024), 3)));
            }

            Assert.AreEqual(vector.GetProperty("frame_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(frame)));
        }
    }

    [TestMethod]
    public void ThePaddedPayload_IsTheCommittedOne_AndItsFrameIsFound()
    {
        var vector = Root.GetProperty("padded_payload");
        var frame = RawFrame(Content(vector.GetProperty("content")));
        var payload = Padded(frame);

        Assert.AreEqual(vector.GetProperty("frame_length").GetInt32(), frame.Length);
        Assert.AreEqual(vector.GetProperty("stored_length").GetInt32(), payload.Length);
        Assert.AreEqual(vector.GetProperty("padding_header").GetString(), Convert.ToHexStringLower(payload.AsSpan(0, 8)));
        Assert.AreEqual(vector.GetProperty("payload_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(payload)));

        Assert.IsTrue(RecordPadding.TryFindFrame(payload, out var offset, out var refusal), refusal);
        Assert.AreEqual(payload.Length - frame.Length, offset);
    }

    [TestMethod]
    public void AFrameOnItsLength_IsItsOwnPayload()
    {
        var vector = Root.GetProperty("unpadded_payload");
        var payload = Padded(RawFrame(Content(vector.GetProperty("content"))));

        Assert.AreEqual(vector.GetProperty("payload").GetString(), Convert.ToHexStringLower(payload));
        Assert.IsTrue(RecordPadding.TryFindFrame(payload, out var offset, out var refusal), refusal);
        Assert.AreEqual(0, offset);
    }

    [TestMethod]
    public void EveryCommittedMutation_IsRefused()
    {
        var vector = Root.GetProperty("padded_payload");
        var frame = RawFrame(Content(vector.GetProperty("content")));

        foreach (var refusal in Root.GetProperty("refusals").EnumerateArray())
        {
            var payload = Padded(frame);
            switch (refusal.GetProperty("mutation").GetString())
            {
                case "set_byte":
                    payload[refusal.GetProperty("offset").GetInt32()] = refusal.GetProperty("value").GetByte();
                    break;
                case "set_size":
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), refusal.GetProperty("value").GetUInt32());
                    break;
                case "frame_alone":
                    payload = frame;
                    break;
                case "pad_to":
                    payload = new byte[refusal.GetProperty("value").GetInt32()];
                    RecordPadding.WritePadding(payload.AsSpan(0, payload.Length - frame.Length));
                    frame.CopyTo(payload.AsSpan(payload.Length - frame.Length));
                    break;
                default:
                    Assert.Fail($"an unknown mutation, {refusal.GetProperty("mutation").GetString()}");
                    break;
            }

            Assert.IsFalse(
                RecordPadding.TryFindFrame(payload, out _, out _), refusal.GetProperty("why").GetString());
        }
    }

    [TestMethod]
    public void APaddedRecordsHeader_ParsesInAFormatNineContainer_AndIsRefusedInAFormatThreeOne()
    {
        var headers = Root.GetProperty("header");

        var parsed = RecordHeader.Parse(Convert.FromHexString(headers.GetProperty("container_9").GetString()!), 9);
        Assert.AreEqual(CompressionProfile.ZstdPadmeV1, parsed.CompressionProfile);
        Assert.IsFalse(parsed.StatesLogicalLength);
        Assert.AreEqual((uint)Root.GetProperty("padded_payload").GetProperty("stored_length").GetInt32(), parsed.StoredLength);

        Assert.ThrowsExactly<RecordFormatException>(
            () => RecordHeader.Parse(Convert.FromHexString(headers.GetProperty("refused_container_3").GetString()!), 3));
    }
}
