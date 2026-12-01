namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>
/// The framings of blobs a forensic walk holds (ADR-0214): up to a bound,
/// keeping those it used most recently, so that a folder whose files lie in
/// several blobs frames each once, and what the walk holds does not grow
/// with the repository's blobs (NFR-PERF-001).
/// </summary>
/// <typeparam name="TFraming">What a blob is framed as, which owns what it holds.</typeparam>
internal sealed class HeldFramings<TFraming> : IDisposable
    where TFraming : class, IDisposable
{
    private readonly int _bound;

    // Most recently used last.
    private readonly List<(long Blob, TFraming Framing)> _held = [];

    /// <summary>Holds up to <paramref name="bound"/> framings, at least one.</summary>
    public HeldFramings(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bound, 1);
        _bound = bound;
    }

    /// <summary>How many framings are held.</summary>
    public int Count => _held.Count;

    /// <summary>How many blobs have been framed, across every clearing.</summary>
    public long Opened { get; private set; }

    /// <summary>
    /// The framing of <paramref name="blob"/>: the one held, or one
    /// <paramref name="frame"/> makes. Making one when the bound is held lets
    /// go of the least recently used, which is disposed.
    /// </summary>
    public TFraming Take(long blob, Func<long, TFraming> frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        for (var index = _held.Count - 1; index >= 0; index--)
        {
            if (_held[index].Blob == blob)
            {
                var held = _held[index];
                _held.RemoveAt(index);
                _held.Add(held);
                return held.Framing;
            }
        }

        var framing = frame(blob);
        Opened++;
        if (_held.Count == _bound)
        {
            _held[0].Framing.Dispose();
            _held.RemoveAt(0);
        }

        _held.Add((blob, framing));
        return framing;
    }

    /// <summary>Lets go of every framing held, disposing each. It may be taken from again.</summary>
    public void Clear()
    {
        foreach (var (_, framing) in _held)
        {
            framing.Dispose();
        }

        _held.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Clear();
}
