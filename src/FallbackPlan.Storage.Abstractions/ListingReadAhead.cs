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
    /// How many listed bytes of whole reads are held at once unless a reader
    /// is told otherwise: the largest metadata object, so a window never holds
    /// more than the largest single read did (ADR-0242 Amendment 5).
    /// </summary>
    public const long DefaultBytesInFlight = FallbackPlan.Domain.FormatLimits.MaxMetadataObjectSize;

    /// <summary>
    /// Lists <paramref name="prefix"/> and reads each object it names, as
    /// <see cref="FetchAsync{T}(IAsyncEnumerable{ObjectEntry}, Func{ObjectEntry, CancellationToken, Task{T}}, int, Action{T}?, CancellationToken)"/> fetches.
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
    /// <see cref="FetchAsync{T}(IAsyncEnumerable{ObjectEntry}, Func{ObjectEntry, CancellationToken, Task{T}}, int, Action{T}?, CancellationToken)"/> fetches: a listing the reader has already
    /// narrowed to the objects it wants (ADR-0243).
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <param name="listing">The entries to read, in the order they are to be taken.</param>
    /// <param name="inFlight">How many reads are held at once; at least one.</param>
    /// <param name="cancellationToken">Cancels the listing and every read.</param>
    /// <returns>Each listed object in listing order, with what it held.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inFlight"/> is less than one.</exception>
    public static IAsyncEnumerable<ListedObject> ReadAsync(
        IObjectStore store, IAsyncEnumerable<ObjectEntry> listing, int inFlight, CancellationToken cancellationToken) =>
        ReadAsync(store, listing, inFlight, DefaultBytesInFlight, cancellationToken);

    /// <summary>
    /// Reads each object <paramref name="listing"/> names whole, holding no
    /// more of their listed bytes at once than <paramref name="bytesInFlight"/>:
    /// a read starts while fewer than <paramref name="inFlight"/> are held and
    /// its listed length fits beside theirs, and one larger than the budget is
    /// read with nothing beside it.
    /// </summary>
    /// <param name="store">The store to read.</param>
    /// <param name="listing">The entries to read, in the order they are to be taken.</param>
    /// <param name="inFlight">How many reads are held at once; at least one.</param>
    /// <param name="bytesInFlight">How many listed bytes are held at once; at least one.</param>
    /// <param name="cancellationToken">Cancels the listing and every read.</param>
    /// <returns>Each listed object in listing order, with what it held.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="inFlight"/> or <paramref name="bytesInFlight"/> is less than one.
    /// </exception>
    public static IAsyncEnumerable<ListedObject> ReadAsync(
        IObjectStore store, IAsyncEnumerable<ObjectEntry> listing, int inFlight, long bytesInFlight, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentOutOfRangeException.ThrowIfLessThan(inFlight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(bytesInFlight, 1);
        return FetchAheadAsync(
            listing,
            async (entry, token) => new ListedObject(entry, await ReadWholeAsync(store, entry.Key, token).ConfigureAwait(false)),
            inFlight,
            bytesInFlight,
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
        return FetchAheadAsync(listing, fetch, inFlight, bytesInFlight: null, release, cancellationToken);
    }

    /// <summary>
    /// Fetches something for each entry <paramref name="listing"/> yields, as
    /// the overload without a budget does, where each fetch holds its whole
    /// object, as a copy does: a fetch starts only while fewer than
    /// <paramref name="inFlight"/> are held and its entry's listed length fits
    /// beside theirs within <paramref name="bytesInFlight"/>. One larger is
    /// fetched with nothing beside it (ADR-0244).
    /// </summary>
    /// <typeparam name="T">What a fetch returns.</typeparam>
    /// <param name="listing">The entries, in the order they are to be taken.</param>
    /// <param name="fetch">Fetches for one entry; cancelled when the enumeration ends early.</param>
    /// <param name="inFlight">How many fetches are held at once; at least one.</param>
    /// <param name="bytesInFlight">How many listed bytes are held at once; at least one.</param>
    /// <param name="release">Releases a value fetched and never taken; null when none needs it.</param>
    /// <param name="cancellationToken">Cancels the listing and every fetch.</param>
    /// <returns>Each entry's value, in listing order.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="inFlight"/> or <paramref name="bytesInFlight"/> is less than one.
    /// </exception>
    public static IAsyncEnumerable<T> FetchAsync<T>(
        IAsyncEnumerable<ObjectEntry> listing,
        Func<ObjectEntry, CancellationToken, Task<T>> fetch,
        int inFlight,
        long bytesInFlight,
        Action<T>? release,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentOutOfRangeException.ThrowIfLessThan(inFlight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(bytesInFlight, 1);
        return FetchAheadAsync(listing, fetch, inFlight, bytesInFlight, release, cancellationToken);
    }

    // With a byte budget, each fetch is counted at its entry's listed length,
    // which is what a whole read holds; a fetch of less than the whole
    // object, such as a blob's footer, is held to the count alone.
    private static async IAsyncEnumerable<T> FetchAheadAsync<T>(
        IAsyncEnumerable<ObjectEntry> listing,
        Func<ObjectEntry, CancellationToken, Task<T>> fetch,
        int inFlight,
        long? bytesInFlight,
        Action<T>? release,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<(Task<T> Fetch, long Bytes)>();
        var held = 0L;
        try
        {
            await foreach (var entry in listing.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                var bytes = bytesInFlight is { } budget ? Math.Min(Math.Max(0, entry.Length), budget) : 0;
                while (pending.Count == inFlight || (pending.Count > 0 && held + bytes > bytesInFlight))
                {
                    var (fetched, fetchedBytes) = pending.Dequeue();
                    held -= fetchedBytes;
                    yield return await fetched.ConfigureAwait(false);
                }

                pending.Enqueue((fetch(entry, ahead.Token), bytes));
                held += bytes;
            }

            while (pending.Count > 0)
            {
                yield return await pending.Dequeue().Fetch.ConfigureAwait(false);
            }
        }
        finally
        {
            // A fetch still running would hold the store's stream open after
            // the reader believes it is done with the store.
            await ahead.CancelAsync().ConfigureAwait(false);
            await ((Task)Task.WhenAll(pending.Select(waiting => waiting.Fetch))).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (release is not null)
            {
                foreach (var (fetched, _) in pending.Where(waiting => waiting.Fetch.IsCompletedSuccessfully))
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
