namespace FallbackPlan.Repository.Packing;

/// <summary>
/// Where a blob writer seals each record before it writes it out, kept for
/// the next record rather than allocated for each (NFR-PERF-001). At the
/// default policy a record is about a mebibyte, a large object the collector
/// takes back only in a full collection, so a buffer a record would be garbage
/// the working set holds until then.
/// </summary>
/// <remarks>
/// One record at a time: a writer seals a record into it, and writes it out
/// and hashes it, before it seals the next, and a session that hands one to
/// each writer it opens appends to one writer at a time. It grows to the longest record it
/// has held and keeps that.
/// </remarks>
public sealed class RecordBuffer
{
    private byte[] _bytes = [];

    /// <summary>The buffer, at least <paramref name="length"/> long, as that many bytes.</summary>
    internal Memory<byte> For(int length)
    {
        if (_bytes.Length < length)
        {
            _bytes = new byte[length];
        }

        return _bytes.AsMemory(0, length);
    }
}
