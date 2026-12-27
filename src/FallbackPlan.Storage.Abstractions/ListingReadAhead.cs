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
/// What a reader fetches for each object a listing names, fetched several at
/// a time and taken back in the order the store listed them: each object
/// read whole (ADR-0241 Amendment 1), or whatever else the reader asks
/// (ADR-0242). Through an object store each fetch is a round trip or more, so
/// a reader that waited for each in turn waited on every one of them.
/// </summary>
public static class ListingReadAhead
{
    /// <summary>How many objects are fetched at once unless a reader is told otherwise.</summary>
    public const int DefaultInFlight = 8;

    /// <summary>
    /// Lists <paramref name="prefix"/> and reads each object it names, as
    /// <see cref="FetchAsync{T}"/> fetches.
    /// </summary>
    /// <param name="store">The store to list and read.</param>
    /// <param name="prefix">The prefix to list.</param>
    /// <param name="inFlight">How many reads are held at once; at least one.</param>
    /// <param name="cancellationToken">Cancels the listing and every read.</param>
    /// <returns>Each listed object in listing order, with what it held.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inFlight"/> is less than one.</exception>
    public static IAsyncEnumerable<ListedObject> ReadAsync(
        IObjectStore store, ObjectPrefix prefix, int inFlight, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return ReadAsync(store, store.ListAsync(prefix, ListOptions.Default, cancellationToken), inFlight, cancellationToken);
    }

    /// <summary>
    /// Reads each object <paramref name="listing"/> names, as
    /// <see cref="FetchAsync{T}"/> fetches: a listing the reader has already
    /// narrowed to the objects it wants (ADR-0243).
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <param name="listing">The entries to read, in the order they are to be taken.</param>
    /// <param name="inFlight">How many reads are held at once; at least one.</param>
    /// <param name="cancellationToken">Cancels the listing and every read.</param>
    /// <returns>Each listed object in listing order, with what it held.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inFlight"/> is less than one.</exception>
    public static IAsyncEnumerable<ListedObject> ReadAsync(
        IObjectStore store, IAsyncEnumerable<ObjectEntry> listing, int inFlight, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return FetchAsync(
            listing,
            async (entry, token) => new ListedObject(entry, await ReadWholeAsync(store, entry.Key, token).ConfigureAwait(false)),
            inFlight,
            release: null,
            cancellationToken);
    }

    /// <summary>
    /// Fetches something for each entry <paramref name="listing"/> yields
    /// (ADR-0242). A fetch starts as its entry is listed while fewer than
    /// <paramref name="inFlight"/> are held, so one held fetch holds back the
    /// rest, never their order. A reader that stops early, or a fetch that
    /// fails, leaves none running once the enumeration is disposed, and each
    /// value fetched and never taken goes to <paramref name="release"/>.
    /// </summary>
    /// <typeparam name="T">What a fetch returns.</typeparam>
    /// <param name="listing">The entries, in the order they are to be taken.</param>
    /// <param name="fetch">Fetches for one entry; cancelled when the enumeration ends early.</param>
    /// <param name="inFlight">How many fetches are held at once; at least one.</param>
    /// <param name="release">Releases a value fetched and never taken; null when none needs it.</param>
    /// <param name="cancellationToken">Cancels the listing and every fetch.</param>
    /// <returns>Each entry's value, in listing order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inFlight"/> is less than one.</exception>
    public static IAsyncEnumerable<T> FetchAsync<T>(
        IAsyncEnumerable<ObjectEntry> listing,
        Func<ObjectEntry, CancellationToken, Task<T>> fetch,
        int inFlight,
        Action<T>? release,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentOutOfRangeException.ThrowIfLessThan(inFlight, 1);
        return FetchAheadAsync(listing, fetch, inFlight, release, cancellationToken);
    }

    private static async IAsyncEnumerable<T> FetchAheadAsync<T>(
        IAsyncEnumerable<ObjectEntry> listing,
        Func<ObjectEntry, CancellationToken, Task<T>> fetch,
        int inFlight,
        Action<T>? release,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<Task<T>>();
        try
        {
            await foreach (var entry in listing.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue(fetch(entry, ahead.Token));
                if (pending.Count == inFlight)
                {
                    yield return await pending.Dequeue().ConfigureAwait(false);
                }
            }

            while (pending.Count > 0)
            {
                yield return await pending.Dequeue().ConfigureAwait(false);
            }
        }
        finally
        {
            // A fetch still running would hold the store's stream open after
            // the reader believes it is done with the store.
            await ahead.CancelAsync().ConfigureAwait(false);
            await ((Task)Task.WhenAll(pending)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (release is not null)
            {
                foreach (var fetched in pending.Where(fetched => fetched.IsCompletedSuccessfully))
                {
                    release(fetched.Result);
                }
            }
        }
    }

    private static async Task<byte[]?> ReadWholeAsync(IObjectStore store, ObjectKey key, CancellationToken cancellationToken)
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
