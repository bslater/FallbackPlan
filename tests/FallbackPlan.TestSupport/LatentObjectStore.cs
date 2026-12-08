using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.TestSupport;

/// <summary>
/// Holds every request a fixed time before passing it on, as an object
/// store's round trip would: so a reader's time through a remote store can
/// be measured against local files, and a reader that asks one request at a
/// time is told from one that asks several at once.
/// </summary>
/// <remarks>
/// A listing is held once, when it is asked for, and not for each page.
/// Requests held together wait together: the hold is the store's latency,
/// not its throughput.
/// </remarks>
/// <param name="inner">The store doing the actual work.</param>
/// <param name="roundTrip">How long each request waits before it is passed on.</param>
public sealed class LatentObjectStore(IObjectStore inner, TimeSpan roundTrip) : IObjectStore
{
    private int _readsHeld;
    private int _peakReadsHeld;

    /// <summary>The most reads that were held at once.</summary>
    public int PeakReadsHeld => Volatile.Read(ref _peakReadsHeld);
    /// <inheritdoc />
    public StoreCapabilities Capabilities => inner.Capabilities;

    /// <inheritdoc />
    public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        return await inner.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
    {
        var held = Interlocked.Increment(ref _readsHeld);
        int peak;
        while (held > (peak = Volatile.Read(ref _peakReadsHeld))
            && Interlocked.CompareExchange(ref _peakReadsHeld, held, peak) != peak)
        {
        }

        try
        {
            await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _readsHeld);
        }

        return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken)
    {
        await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        return await inner.PutAsync(key, openContent, conditions, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix,
        ListOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
    }

    /// <inheritdoc />
    public async ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
    {
        await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
    }
}
