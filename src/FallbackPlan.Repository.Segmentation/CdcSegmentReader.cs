using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Segmentation.Resources;

namespace FallbackPlan.Repository.Segmentation;

/// <summary>
/// Streams a file as <c>cdc-v1</c> segments (specification 09 §3;
/// FR-ARCH-014): a boundary falls at position <em>p</em> when the Rabin
/// fingerprint of the 64 bytes ending at <em>p</em> satisfies
/// <c>(H &amp; mask) == 0</c> and the segment has reached <c>min_size</c>, or
/// unconditionally at <c>max_size</c>. Memory stays bounded by the maximum
/// segment size (NFR-PERF-001).
/// </summary>
/// <remarks>
/// The window is never reset at a boundary (09 §3.2), so a boundary is a pure
/// function of local content, which is what makes an insertion perturb only its
/// neighbourhood. The fingerprint at a position is a function of the 64 bytes
/// ending there and of nothing before them, so the reader rolls it only where a
/// boundary may fall: from the window that ends at a segment's minimum, which
/// lies inside the segment since the minimum is never under 8 KiB (09 §3.1).
/// The final segment is emitted as-is, however short; an empty source yields
/// no segments (09 §2.1, applied to cdc by ADR-0023).
/// <para>
/// The source is asked for a target's worth at a time, and the bytes read past
/// a cut wait in a carry until the next segment, so a carry holds at most one
/// such read. A reader made without one makes its own of the maximum segment;
/// a caller that makes a reader for each file gives each the same carry in
/// turn, so as not to make one for each.
/// </para>
/// </remarks>
public sealed class CdcSegmentReader : ISegmentReader
{
    private readonly Stream _source;
    private readonly CdcParameters _parameters;
    private readonly ulong _mask;
    private readonly Memory<byte> _carry;
    private int _carryLength;
    private long _nextIndex;
    private long _nextOffset;
    private bool _endOfStream;

    /// <summary>Creates a reader over <paramref name="source"/> that makes its own carry.</summary>
    /// <exception cref="ArgumentException">The source is not readable or the parameters unset.</exception>
    public CdcSegmentReader(Stream source, CdcParameters parameters)
        : this(source, parameters, new byte[parameters.MaxSize])
    {
    }

    /// <summary>
    /// Creates a reader over <paramref name="source"/> that carries the bytes
    /// past each cut in <paramref name="carry"/>.
    /// </summary>
    /// <remarks>
    /// The carry is the reader's until its source is exhausted or it is
    /// abandoned, and it carries nothing in from a reader before it: one carry
    /// serves readers in turn, never two at once.
    /// </remarks>
    /// <exception cref="ArgumentException">The source is not readable, the parameters unset, or the carry shorter than the maximum segment.</exception>
    public CdcSegmentReader(Stream source, CdcParameters parameters, Memory<byte> carry)
    {
        ThrowHelper.ThrowIfNull(source);

        if (!source.CanRead)
        {
            throw new ArgumentException(Strings.CdcSegmentReader_SourceStreamMustReadable, nameof(source));
        }

        if (parameters.TargetSize == 0)
        {
            throw new ArgumentException(Strings.CdcSegmentReader_CdcParametersUnsetConstructThem,
                nameof(parameters));
        }

        if (carry.Length < parameters.MaxSize)
        {
            throw new ArgumentException(
                Strings.FormatCdcSegmentReader_CarryMustHoldMaximumSegment(parameters.MaxSize, carry.Length),
                nameof(carry));
        }

        _source = source;
        _parameters = parameters;
        _mask = parameters.Mask;
        _carry = carry;
    }

    /// <inheritdoc />
    public int RequiredBufferSize => _parameters.MaxSize;

    /// <inheritdoc />
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is smaller than the maximum segment.</exception>
    public async ValueTask<SegmentDescriptor?> ReadNextAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Length < _parameters.MaxSize)
        {
            throw new ArgumentException(Strings.FormatCdcSegmentReader_BufferMustHoldMaximumSegment(_parameters.MaxSize, buffer.Length),
                nameof(buffer));
        }

        // Bytes read past the previous cut were never judged, so they re-enter
        // here verbatim, at the head of this segment.
        _carry.Span[.._carryLength].CopyTo(buffer.Span);
        var filled = _carryLength;
        _carryLength = 0;

        // The next position to judge, and the fingerprint of the window ending
        // just before it once there is one.
        var next = _parameters.MinSize - 1;
        var state = 0UL;
        int segmentLength;
        while (true)
        {
            if (filled > next)
            {
                var cut = ScanForBoundary(buffer.Span[..filled], ref next, ref state);
                if (cut > 0)
                {
                    segmentLength = cut;
                    break;
                }
            }

            if (_endOfStream)
            {
                // The final segment, however short; none at all when nothing is left.
                if (filled == 0)
                {
                    return null;
                }

                segmentLength = filled;
                break;
            }

            var ask = Math.Min(_parameters.TargetSize, _parameters.MaxSize - filled);
            var read = await _source.ReadAsync(buffer.Slice(filled, ask), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _endOfStream = true;
            }

            filled += read;
        }

        var remainder = filled - segmentLength;
        if (remainder > 0)
        {
            buffer.Span.Slice(segmentLength, remainder).CopyTo(_carry.Span);
            _carryLength = remainder;
        }

        var descriptor = new SegmentDescriptor(_nextIndex, _nextOffset, segmentLength);
        _nextIndex++;
        _nextOffset += segmentLength;

        return descriptor;
    }

    /// <summary>
    /// Judges each position from <paramref name="next"/> to the end of
    /// <paramref name="bytes"/>, the segment so far, returning the segment's
    /// length at the first that ends it, or 0 with every one judged when none
    /// does.
    /// </summary>
    /// <remarks>
    /// The first position judged is the last byte of a minimum segment, and its
    /// fingerprint is taken from the 64 bytes ending there, pushed into a window
    /// of zeroes: the same value the rolling state holds at that position,
    /// whatever came before (09 §3.2). Each later position rolls the byte
    /// entering the window in and the one 64 back out, read from the segment
    /// itself rather than kept beside it.
    /// </remarks>
    private int ScanForBoundary(ReadOnlySpan<byte> bytes, ref int next, ref ulong state)
    {
        var maximum = _parameters.MaxSize;
        var mask = _mask;
        var position = next;
        var end = Math.Min(bytes.Length, maximum);

        if (position == _parameters.MinSize - 1)
        {
            var window = bytes.Slice(position - (RabinFingerprint.WindowSize - 1), RabinFingerprint.WindowSize);
            var primed = 0UL;
            foreach (var value in window)
            {
                primed = RabinFingerprint.Advance(primed, value, 0);
            }

            if ((primed & mask) == 0 || position == maximum - 1)
            {
                return position + 1;
            }

            state = primed;
            position++;
        }

        var incoming = bytes[position..end];
        var outgoing = bytes.Slice(position - RabinFingerprint.WindowSize, incoming.Length);
        var i = 0;
        for (; i + 4 <= incoming.Length; i += 4)
        {
            var (first, second, third, fourth) =
                RabinFingerprint.AdvanceFour(state, incoming.Slice(i, 4), outgoing.Slice(i, 4));
            if ((first & mask) == 0)
            {
                return position + i + 1;
            }

            if ((second & mask) == 0)
            {
                return position + i + 2;
            }

            if ((third & mask) == 0)
            {
                return position + i + 3;
            }

            if ((fourth & mask) == 0)
            {
                return position + i + 4;
            }

            state = fourth;
        }

        for (; i < incoming.Length; i++)
        {
            state = RabinFingerprint.Advance(state, incoming[i], outgoing[i]);
            if ((state & mask) == 0)
            {
                return position + i + 1;
            }
        }

        next = end;
        return end == maximum ? maximum : 0;
    }
}
