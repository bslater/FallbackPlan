using FallbackPlan.Repository.Segmentation;

namespace FallbackPlan.Repository;

/// <summary>
/// Reads a file in flight as the one segment it is, or none (ADR-0229 §7),
/// into a buffer of the small-file bound rather than one of the policy's
/// largest segment.
/// </summary>
/// <remarks>
/// <para>
/// The same segment either profile cuts: no more than the fixed-v1 segment
/// size is one segment under fixed-v1, and no more than the cdc-v1 minimum
/// is one segment under cdc-v1, which never cuts before it.
/// </para>
/// <para>
/// A source with bytes past the bound grew after it was scanned. That is
/// found by the read after the segment, which happens before the segment is
/// prepared, so nothing of the file is claimed when it is refused.
/// </para>
/// </remarks>
internal sealed class InFlightSegmentReader(Stream source, int bound) : ISegmentReader
{
    private readonly byte[] _beyond = new byte[1];
    private bool _read;

    /// <inheritdoc />
    public int RequiredBufferSize => bound;

    /// <inheritdoc />
    /// <exception cref="SmallFileGrewException">The source holds more than the bound.</exception>
    public async ValueTask<SegmentDescriptor?> ReadNextAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_read)
        {
            return await source.ReadAsync(_beyond, cancellationToken).ConfigureAwait(false) > 0
                ? throw new SmallFileGrewException(bound)
                : null;
        }

        _read = true;
        var target = buffer[..bound];
        var filled = 0;
        while (filled < bound)
        {
            var read = await source.ReadAsync(target[filled..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled == 0 ? null : new SegmentDescriptor(0, 0, filled);
    }
}
