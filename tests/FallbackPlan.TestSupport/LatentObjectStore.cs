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
    private readonly Gauge _reads = new();
    private readonly Gauge _deletes = new();
    private readonly Gauge _puts = new();

    /// <summary>The most reads that were held at once.</summary>
    public int PeakReadsHeld => _reads.Peak;

    /// <summary>The most deletes that were held at once.</summary>
    public int PeakDeletesHeld => _deletes.Peak;

    /// <summary>The most puts that were held at once.</summary>
    public int PeakPutsHeld => _puts.Peak;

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
        await HoldAsync(_reads, cancellationToken).ConfigureAwait(false);
        return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken)
    {
        await HoldAsync(_puts, cancellationToken).ConfigureAwait(false);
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
        await HoldAsync(_deletes, cancellationToken).ConfigureAwait(false);
        return await inner.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
    }

    private async Task HoldAsync(Gauge gauge, CancellationToken cancellationToken)
    {
        gauge.Enter();
        try
        {
            await Task.Delay(roundTrip, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gauge.Leave();
        }
    }

    /// <summary>How many requests of one kind are held now, and the most that were at once.</summary>
    private sealed class Gauge
    {
        private int _held;
        private int _peak;

        public int Peak => Volatile.Read(ref _peak);

        public void Enter()
        {
            var held = Interlocked.Increment(ref _held);
            int peak;
            while (held > (peak = Volatile.Read(ref _peak))
                && Interlocked.CompareExchange(ref _peak, held, peak) != peak)
            {
            }
        }

        public void Leave() => Interlocked.Decrement(ref _held);
    }
}
