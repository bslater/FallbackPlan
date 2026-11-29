using FallbackPlan.TestSupport;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Segmentation;

namespace FallbackPlan.Repository.FuzzTests;

/// <summary>
/// cdc-v1 as properties over generated inputs (ADR-0023; specification
/// 09 §3; FR-ARCH-014): for any input, segments are contiguous, cover the
/// input exactly, obey the min/max bounds, and are a pure function of the
/// content — never of how the stream doles bytes out. And they fall where the
/// definition puts them: a window rolled over every byte from the start of the
/// stream, never reset, cutting at the first position past the minimum whose
/// fingerprint meets the mask, or at the maximum.
/// </summary>
[TestClass]
public sealed class CdcPropertyTests
{
    private static readonly CdcParameters Parameters =
        CdcParameters.Create(64 * 1024, 8 * 1024, 512 * 1024);

    /// <summary>Expands a small generated seed into a deterministic buffer big enough to cut.</summary>
    private static byte[] Expand(int seed, byte sizeSeed)
    {
        var length = 1 + (sizeSeed * 3001);
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static async Task<List<SegmentDescriptor>> SegmentAsync(Stream source)
    {
        var reader = new CdcSegmentReader(source, Parameters);
        var buffer = new byte[reader.RequiredBufferSize];
        var segments = new List<SegmentDescriptor>();

        while (await reader.ReadNextAsync(buffer, CancellationToken.None) is { } segment)
        {
            segments.Add(segment);
        }

        return segments;
    }

    [TestMethod]
    public void CdcSegmentation_AnyInput_ProducesContiguousSegmentsWithinTheBounds() =>
        PropertyCheck.Holds(this, maxTest: 50);

    public static async Task CdcSegmentation_AnyInput_ProducesContiguousSegmentsWithinTheBoundsProperty(int seed, byte sizeSeed)
    {
        var data = Expand(seed, sizeSeed);

        using var source = new MemoryStream(data);
        var segments = await SegmentAsync(source);

        var offset = 0L;
        var index = 0L;
        foreach (var segment in segments)
        {
            Assert.AreEqual(index, segment.Index);
            Assert.AreEqual(offset, segment.Offset);
            Assert.IsInRange(1, Parameters.MaxSize, segment.Length);
            offset += segment.Length;
            index++;
        }

        Assert.AreEqual(data.Length, offset);

        // Every segment but the last respects min_size (09 §3.1); only the
        // final short segment may fall under it.
        foreach (var segment in segments.Take(segments.Count - 1))
        {
            Assert.IsTrue(segment.Length >= Parameters.MinSize,
                $"segment {segment.Index} is {segment.Length} bytes, under min {Parameters.MinSize}");
        }
    }

    [TestMethod]
    public void CdcSegmentation_TheSameContentChunkedDifferently_ProducesIdenticalBoundaries() =>
        PropertyCheck.Holds(this, maxTest: 30);

    public static async Task CdcSegmentation_TheSameContentChunkedDifferently_ProducesIdenticalBoundariesProperty(
        int seed, byte sizeSeed, ushort chunkSeed)
    {
        var data = Expand(seed, sizeSeed);

        using var oneShot = new MemoryStream(data);
        var expected = await SegmentAsync(oneShot);

        using var again = new MemoryStream(data);
        SequenceAssert.AreEqual(expected, await SegmentAsync(again));

        using var trickle = new TrickleStream(data, chunkSize: 1 + chunkSeed % 8192);
        SequenceAssert.AreEqual(expected, await SegmentAsync(trickle));
    }

    /// <summary>
    /// Specification 09 §3 as it reads: every byte pushed into one window
    /// that starts as zeroes and is never reset, each position judged as it is
    /// reached. Slow and plain on purpose; it is what the reader is held to.
    /// </summary>
    private static List<SegmentDescriptor> Definition(byte[] data)
    {
        var segments = new List<SegmentDescriptor>();
        var window = new byte[RabinFingerprint.WindowSize];
        var state = 0UL;
        var start = 0L;

        for (var position = 0; position < data.Length; position++)
        {
            var slot = position % RabinFingerprint.WindowSize;
            state = RabinFingerprint.Advance(state, data[position], window[slot]);
            window[slot] = data[position];

            var length = position + 1 - start;
            if (length == Parameters.MaxSize || (length >= Parameters.MinSize && (state & Parameters.Mask) == 0))
            {
                segments.Add(new SegmentDescriptor(segments.Count, start, (int)length));
                start = position + 1;
            }
        }

        if (start < data.Length)
        {
            segments.Add(new SegmentDescriptor(segments.Count, start, (int)(data.Length - start)));
        }

        return segments;
    }

    [TestMethod]
    public void CdcSegmentation_AnyInput_CutsWhereTheDefinitionCuts() =>
        PropertyCheck.Holds(this, maxTest: 30);

    public static async Task CdcSegmentation_AnyInput_CutsWhereTheDefinitionCutsProperty(int seed, byte sizeSeed, ushort chunkSeed)
    {
        // Several minima's worth, so that most cases cut more than once.
        var data = new byte[(Parameters.MinSize * 4) + (sizeSeed * 9001)];
        new Random(seed).NextBytes(data);
        var expected = Definition(data);

        using var oneShot = new MemoryStream(data);
        SequenceAssert.AreEqual(expected, await SegmentAsync(oneShot));

        using var trickle = new TrickleStream(data, chunkSize: 1 + chunkSeed % 8192);
        SequenceAssert.AreEqual(expected, await SegmentAsync(trickle));
    }

    /// <summary>A stream that returns at most <paramref name="chunkSize"/> bytes per read.</summary>
    private sealed class TrickleStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var take = Math.Min(chunkSize, Math.Min(count, data.Length - _position));
            Array.Copy(data, _position, buffer, offset, take);
            _position += take;
            return take;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
