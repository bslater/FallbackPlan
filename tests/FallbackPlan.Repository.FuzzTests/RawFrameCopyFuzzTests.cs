using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.FuzzTests;

/// <summary>
/// The copy a reader takes a padded record's raw frame by
/// ([ADR-0224](../../docs/adr/0224-format-10-a-records-stored-length-is-padded.md)
/// Amendment 1), against the decoder it stands in for. Raw frames are
/// damaged a bit or two at a time where their shape lives, in the frame's
/// header and its blocks' headers, and anywhere else, and cut short or run
/// on. Whatever the bytes, the copy takes the frame or declines it without
/// throwing, and a frame it takes the decoder reads to the same bytes: the
/// copy never answers for a frame the decoder would refuse or read
/// otherwise. Establishes FR-ARCH-005's record stored uncompressed, read
/// back as it was stored, for the frames a reader copies.
/// </summary>
[TestClass]
public sealed class RawFrameCopyFuzzTests
{
    private const ulong MostAllocated = 1 << 20;

    private static readonly List<(byte[] Frame, int Length)> Seeds = BuildSeeds();

    [TestMethod]
    public void ARawFrameCopy_GivenADamagedFrame_TakesOnlyWhatTheDecoderReadsToTheSameBytes() =>
        PropertyCheck.Holds(this, maxTest: 5_000);

    public static void ARawFrameCopy_GivenADamagedFrame_TakesOnlyWhatTheDecoderReadsToTheSameBytesProperty(
        int seedIndex, int at, byte bit, (int At, byte Bit)[]? more, bool structural, int resize)
    {
        var (seed, length) = Seeds[(int)((uint)seedIndex % Seeds.Count)];
        var structure = StructureOf(seed);

        // Cut short or run on in a quarter of the cases, and in the rest the
        // flips alone decide.
        var size = (uint)resize % 4 == 0
            ? Math.Max(0, seed.Length + (int)((uint)(resize / 4) % 17) - 8)
            : seed.Length;
        var frame = new byte[size];
        Array.Copy(seed, frame, Math.Min(seed.Length, size));

        // One bit, and at most one more, so that a block header's last flag,
        // its type and its size each change alone as well as together.
        foreach (var (offset, which) in (more ?? []).Take(1).Prepend((at, bit)))
        {
            var target = structural
                ? structure[(int)((uint)offset % structure.Count)]
                : (int)((uint)offset % Math.Max(1, frame.Length));
            if (target < frame.Length)
            {
                frame[target] ^= (byte)(1 << (which % 8));
            }
        }

        // The length a footer states, and the one the frame states where a
        // read by span takes it from there, within a bound on what is
        // allocated for it.
        HoldsToTheDecoder(frame, length);
        if (ZstdSegmentDecompressor.FrameContentSize(frame) is { } stated && stated <= MostAllocated)
        {
            HoldsToTheDecoder(frame, (int)stated);
        }
    }

    private static void HoldsToTheDecoder(byte[] frame, int length)
    {
        var copied = new byte[length];
        if (!RecordPadding.TryCopyRawFrame(frame, copied))
        {
            return;
        }

        var decoded = new byte[length];
        using var decompressor = new ZstdSegmentDecompressor();
        try
        {
            decompressor.Decompress(frame, decoded);
        }
        catch (CompressionFormatException refusal)
        {
            Assert.Fail($"the copy took a frame of {frame.Length} bytes as {length} that the decoder refuses: {refusal.Message}");
        }

        Assert.IsTrue(copied.AsSpan().SequenceEqual(decoded), "the copy and the decoder read the frame to different bytes");
    }

    /// <summary>
    /// Where a raw frame's shape lives: its magic, descriptor and size, and
    /// each block's header.
    /// </summary>
    private static List<int> StructureOf(byte[] frame)
    {
        var sizeField = (frame[4] >> 6) switch
        {
            0 => 1,
            1 => 2,
            _ => 4,
        };
        var offsets = Enumerable.Range(0, 5 + sizeField).ToList();
        var offset = 5 + sizeField;
        while (offset + 3 <= frame.Length)
        {
            offsets.AddRange([offset, offset + 1, offset + 2]);
            var header = frame[offset] | (frame[offset + 1] << 8) | (frame[offset + 2] << 16);
            offset += 3 + (header >> 3);
            if ((header & 1) != 0)
            {
                break;
            }
        }

        return offsets;
    }

    private static List<(byte[] Frame, int Length)> BuildSeeds()
    {
        var random = new Random(23);
        var seeds = new List<(byte[] Frame, int Length)>();
        foreach (var length in new[] { 0, 1, 200, 3_000, 131_073 })
        {
            var content = new byte[length];
            random.NextBytes(content);
            var frame = new byte[RecordPadding.RawFrameLength(length)];
            RecordPadding.WriteRawFrame(content, frame);
            seeds.Add((frame, length));
        }

        // Three raw blocks split otherwise than the writer splits them.
        var split = new byte[300];
        random.NextBytes(split);
        seeds.Add((
            [
                0x28, 0xB5, 0x2F, 0xFD, 0x60, 300 - 256, 0x00,
                .. RawBlockHeader(100, last: false), .. split[..100],
                .. RawBlockHeader(0, last: false),
                .. RawBlockHeader(200, last: true), .. split[100..],
            ],
            300));
        return seeds;
    }

    private static byte[] RawBlockHeader(int size, bool last)
    {
        var header = (size << 3) | (last ? 1 : 0);
        return [(byte)header, (byte)(header >> 8), (byte)(header >> 16)];
    }
}
