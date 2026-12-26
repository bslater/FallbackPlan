using System.Runtime.CompilerServices;

namespace FallbackPlan.Storage.Abstractions;

/// <summary>One object a listing named, and what it held when it was read.</summary>
/// <param name="Entry">The listing's entry.</param>
/// <param name="Content">
/// The object's whole content; null when the store no longer held it by the
/// time it was read, as for an object deleted since it was listed.
/// </param>
public readonly record struct ListedObject(ObjectEntry Entry, byte[]? Content);

/// <summary>
/// The objects under a prefix, each read whole, fetched several at a time
/// and taken back in the order the store listed them (ADR-0241 Amendment 1).
/// Through an object store each fetch is a round trip, so a reader that
/// waited for each in turn waited on every one of them.
/// </summary>
public static class ListingReadAhead
{
    /// <summary>How many objects are fetched at once unless a reader is told otherwise.</summary>
    public const int DefaultInFlight = 8;

    /// <summary>
    /// Lists <paramref name="prefix"/> and reads each object it names. A
    /// fetch starts as its key is listed while fewer than
    /// <paramref name="inFlight"/> are held, so one held object holds back
    /// the rest, never their order; a reader that stops early, or a fetch
    /// that fails, leaves none running once the enumeration is disposed.
    /// </summary>
    /// <param name="store">The store to list and read.</param>
    /// <param name="prefix">The prefix to list.</param>
    /// <param name="inFlight">How many fetches are held at once; at least one.</param>
    /// <param name="cancellationToken">Cancels the listing and every fetch.</param>
    /// <returns>Each listed object in listing order, with what it held.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inFlight"/> is less than one.</exception>
    public static IAsyncEnumerable<ListedObject> ReadAsync(
        IObjectStore store, ObjectPrefix prefix, int inFlight, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThan(inFlight, 1);
        return ReadAheadAsync(store, prefix, inFlight, cancellationToken);
    }

    private static async IAsyncEnumerable<ListedObject> ReadAheadAsync(
        IObjectStore store, ObjectPrefix prefix, int inFlight, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<(ObjectEntry Entry, Task<byte[]?> Content)>();
        try
        {
            await foreach (var entry in store.ListAsync(prefix, ListOptions.Default, cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue((entry, FetchAsync(store, entry.Key, ahead.Token)));
                if (pending.Count == inFlight)
                {
                    var (next, content) = pending.Dequeue();
                    yield return new ListedObject(next, await content.ConfigureAwait(false));
                }
            }

            while (pending.Count > 0)
            {
                var (next, content) = pending.Dequeue();
                yield return new ListedObject(next, await content.ConfigureAwait(false));
            }
        }
        finally
        {
            // A fetch still running would hold the store's stream open after
            // the reader believes it is done with the store.
            await ahead.CancelAsync().ConfigureAwait(false);
            await ((Task)Task.WhenAll(pending.Select(fetch => fetch.Content)))
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task<byte[]?> FetchAsync(IObjectStore store, ObjectKey key, CancellationToken cancellationToken)
    {
        using var read = await store.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found)
        {
            return null;
        }

        using var memory = new MemoryStream();
        await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }
}
