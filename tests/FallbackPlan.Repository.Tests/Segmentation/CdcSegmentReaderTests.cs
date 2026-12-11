using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Segmentation;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Segmentation;

/// <summary>
/// The cdc-v1 streaming reader (specification 09 §3; ADR-0023; FR-ARCH-014):
/// boundaries obey min/max, cover the input contiguously, are independent of
/// how the stream doles out bytes, and resynchronise after an insertion. A
/// reader given a carry carries in it, so one carry serves each file in turn
/// (NFR-PERF-001: a buffer of the maximum segment is not made for each file).
/// It asks its source for a target's worth at a time, so what it carries past
/// a cut is never more than one such read.
/// </summary>
[TestClass]
public sealed class CdcSegmentReaderTests
{
    private static readonly CdcParameters Parameters =
        CdcParameters.Create(64 * 1024, 8 * 1024, 512 * 1024);

    private static byte[] RandomBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static async Task<List<SegmentDescriptor>> SegmentAsync(Stream source, CdcParameters parameters)
    {
        var reader = new CdcSegmentReader(source, parameters);
        var buffer = new byte[parameters.MaxSize];
        var segments = new List<SegmentDescriptor>();

        while (await reader.ReadNextAsync(buffer, CancellationToken.None) is { } segment)
        {
            segments.Add(segment);
        }

        return segments;
    }

    /// <summary>The segments a reader cuts, and the bytes they hold, end to end.</summary>
    private static async Task<(List<SegmentDescriptor> Segments, byte[] Content)> SegmentAndReassembleAsync(
        CdcSegmentReader reader, CdcParameters parameters)
    {
        var buffer = new byte[parameters.MaxSize];
        var segments = new List<SegmentDescriptor>();
        using var content = new MemoryStream();

        while (await reader.ReadNextAsync(buffer, CancellationToken.None) is { } segment)
        {
            segments.Add(segment);
            content.Write(buffer, 0, segment.Length);
        }

        return (segments, content.ToArray());
    }

    [TestMethod]
    public async Task CdcSegmentReader_AnyInput_ProducesContiguousSegmentsWithinTheBounds()
    {
        var data = RandomBytes(3_000_000, seed: 42);

        using var source = new MemoryStream(data);
        var segments = await SegmentAsync(source, Parameters);

        var offset = 0L;
        foreach (var segment in segments)
        {
            Assert.AreEqual(offset, segment.Offset);
            Assert.IsInRange(1, Parameters.MaxSize, segment.Length);
            offset += segment.Length;
        }

        Assert.AreEqual(data.Length, offset);

        // Every segment but the last respects min_size (09 §3.1); the final
        // short segment is emitted as-is.
        foreach (var segment in segments.Take(segments.Count - 1))
        {
            Assert.IsTrue(segment.Length >= Parameters.MinSize);
        }
    }

    [TestMethod]
    public async Task CdcSegmentReader_TheStreamDolesOutBytesDifferently_ProducesIdenticalBoundaries()
    {
        var data = RandomBytes(1_200_000, seed: 7);

        using var oneShot = new MemoryStream(data);
        var expected = await SegmentAsync(oneShot, Parameters);

        using var trickle = new TrickleStream(data, chunkSize: 4093);
        var actual = await SegmentAsync(trickle, Parameters);

        SequenceAssert.AreEqual(expected, actual);
    }

    [TestMethod]
    public async Task CdcSegmentReader_AOneByteInsertion_RealignsOnlyTheBoundariesAfterIt()
    {
        var data = RandomBytes(2_000_000, seed: 11);
        var inserted = new byte[data.Length + 1];
        inserted[0] = 0x5A;
        data.CopyTo(inserted, 1);

        using var original = new MemoryStream(data);
        using var shifted = new MemoryStream(inserted);
        var baseCuts = (await SegmentAsync(original, Parameters))
            .Select(s => s.Offset + s.Length).ToArray();
        var shiftedCuts = (await SegmentAsync(shifted, Parameters))
            .Select(s => s.Offset + s.Length - 1).ToArray();

        // Boundaries are a pure function of the local 64-byte window
        // (09 §3.2), so a front insertion shifts every cut by exactly one.
        SequenceAssert.AreEqual(baseCuts[..^1], shiftedCuts[..^1]);
    }

    [TestMethod]
    public async Task CdcSegmentReader_AnAllZeroInput_CutsAtExactlyTheMinimumSize()
    {
        using var source = new MemoryStream(new byte[100_000]);
        var segments = await SegmentAsync(source, Parameters);

        // The zero window fingerprints to zero, so every boundary test
        // passes the moment min_size is reached.
        foreach (var segment in segments.Take(segments.Count - 1))
        {
            Assert.AreEqual(Parameters.MinSize, segment.Length);
        }
    }

    [TestMethod]
    public async Task CdcSegmentReader_TheSourceIsEmpty_YieldsNoSegments()
    {
        using var source = new MemoryStream([]);

        Assert.IsEmpty(await SegmentAsync(source, Parameters));
    }

    [TestMethod]
    public async Task RabinFingerprint_TheRollingState_MatchesTheDirectWindowReduction()
    {
        // Hash 200 bytes through Advance and compare position 63 and 199
        // against the definitional form: the 64-byte window as a big-endian
        // GF(2) polynomial reduced mod P (ADR-0023).
        var data = SHA256.HashData("cdc-window-probe"u8);
        var stretched = new byte[200];
        for (var i = 0; i < stretched.Length; i++)
        {
            stretched[i] = data[i % data.Length];
        }

        var state = 0UL;
        var window = new byte[RabinFingerprint.WindowSize];

        for (var p = 0; p < stretched.Length; p++)
        {
            var slot = p & (RabinFingerprint.WindowSize - 1);
            var outgoing = window[slot];
            window[slot] = stretched[p];
            state = RabinFingerprint.Advance(state, stretched[p], outgoing);

            if (p is 63 or 199)
            {
                Assert.AreEqual(DirectReduction(stretched.AsSpan(p - 63, 64)), state);
            }
        }
    }

    [TestMethod]
    public async Task CdcSegmentReader_TheBufferIsSmallerThanTheMaximumSegment_IsRefused()
    {
        using var source = new MemoryStream(new byte[16]);
        var reader = new CdcSegmentReader(source, Parameters);

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await reader.ReadNextAsync(new byte[Parameters.MaxSize - 1], CancellationToken.None));
    }

    [TestMethod]
    public async Task CdcSegmentReader_GivenACarry_CarriesInIt_AndOneCarryServesEachFileInTurn()
    {
        var carry = new byte[Parameters.MaxSize];

        foreach (var data in new[] { RandomBytes(1_500_000, seed: 11), RandomBytes(1_200_000, seed: 12) })
        {
            using var own = new MemoryStream(data);
            var expected = await SegmentAsync(own, Parameters);

            // The first read fills the buffer and cuts inside it; what is past
            // the cut waits in the carry the reader was given.
            using var probe = new MemoryStream(data);
            var first = await new CdcSegmentReader(probe, Parameters, carry)
                .ReadNextAsync(new byte[Parameters.MaxSize], CancellationToken.None);
            Assert.IsNotNull(first);
            SequenceAssert.AreEqual(
                data.AsSpan(first.Value.Length, 64).ToArray(), carry.AsSpan(0, 64).ToArray());

            // Cut whole with the carry the file before used, the file is cut
            // as by a reader of its own, and its bytes are its own.
            using var shared = new MemoryStream(data);
            var (segments, content) = await SegmentAndReassembleAsync(new CdcSegmentReader(shared, Parameters, carry), Parameters);
            SequenceAssert.AreEqual(expected, segments);
            SequenceAssert.AreEqual(data, content);
        }
    }

    [TestMethod]
    public void CdcSegmentReader_ACarryShorterThanTheMaximumSegment_IsRefusedAtConstruction()
    {
        using var source = new MemoryStream(new byte[16]);

        Assert.ThrowsExactly<ArgumentException>(() =>
            new CdcSegmentReader(source, Parameters, new byte[Parameters.MaxSize - 1]));
    }

    [TestMethod]
    public async Task CdcSegmentReader_AsksItsSourceForATargetAtATime_SoItCarriesNoMoreThanOneRead()
    {
        var data = RandomBytes(3_000_000, seed: 21);

        using var own = new MemoryStream(data);
        var expected = await SegmentAsync(own, Parameters);

        await using var source = new AskingStream(data);
        var carry = new byte[Parameters.MaxSize];
        var reader = new CdcSegmentReader(source, Parameters, carry);
        var buffer = new byte[Parameters.MaxSize];
        var segments = new List<SegmentDescriptor>();
        while (await reader.ReadNextAsync(buffer, CancellationToken.None) is { } segment)
        {
            segments.Add(segment);
        }

        SequenceAssert.AreEqual(expected, segments);
        Assert.IsGreaterThan(0, source.LargestAsk);
        Assert.IsLessThanOrEqualTo(
            Parameters.TargetSize, source.LargestAsk, "the most the reader asked its source for at once");
    }

    [TestMethod]
    public void CdcSegmentReader_ParametersAreUnset_IsRefusedAtConstruction()
    {
        using var source = new MemoryStream([]);

        Assert.ThrowsExactly<ArgumentException>(() => new CdcSegmentReader(source, default));
    }

    /// <summary>Definitional reduction: 64 window bytes, MSB-first, mod P(x) = x⁶⁴ + x⁴ + x³ + x + 1.</summary>
    private static ulong DirectReduction(ReadOnlySpan<byte> window)
    {
        var state = 0UL;

        foreach (var value in window)
        {
            // state·x⁸ mod P, one bit at a time, then absorb the byte.
            for (var bit = 0; bit < 8; bit++)
            {
                var overflow = (state & 0x8000_0000_0000_0000UL) != 0;
                state <<= 1;
                if (overflow)
                {
                    state ^= RabinFingerprint.PolynomialLow;
                }
            }

            state ^= value;
        }

        return state;
    }

    /// <summary>A stream that answers every read in full and notes the most it was asked for at once.</summary>
    private sealed class AskingStream(byte[] data) : Stream
    {
        private int _position;

        public int LargestAsk { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            LargestAsk = Math.Max(LargestAsk, buffer.Length);
            var take = Math.Min(buffer.Length, data.Length - _position);
            data.AsSpan(_position, take).CopyTo(buffer);
            _position += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stream that returns at most <c>chunkSize</c> bytes per read.</summary>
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
            data.AsSpan(_position, take).CopyTo(buffer.AsSpan(offset));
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
