using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>
/// The deletes of the collectors beside the sweep: placement hint parts,
/// identity packs and per-file identity hints, eight at a time
/// ([ADR-0247 Amendment 1](../../docs/adr/0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md#amendment-1-2026-12--a-pass-collects-eight-hints-packs-and-parts-at-a-time)).
/// </summary>
internal static class CollectorDeletes
{
    /// <summary>
    /// Deletes each of <paramref name="keys"/>, up to eight at once, and
    /// answers each in the order given, whichever the store answered first.
    /// Returns only once every delete it sent has been answered.
    /// </summary>
    /// <param name="store">The store the objects were listed at.</param>
    /// <param name="keys">What to delete, judged before any is sent.</param>
    /// <param name="cancellationToken">Cancels the deletes.</param>
    /// <returns>Each key with the store's outcome, or null where the store failed the delete.</returns>
    public static IAsyncEnumerable<(ObjectKey Key, DeleteOutcome? Outcome)> DeleteAsync(
        IObjectStore store, IReadOnlyList<ObjectKey> keys, CancellationToken cancellationToken) =>
        ListingReadAhead.FetchAsync(
            keys.Select(key => new ObjectEntry(key, 0, key.Value)).ToAsyncEnumerable(),
            async (entry, token) => (entry.Key, await DeleteOneAsync(store, entry.Key, token).ConfigureAwait(false)),
            ListingReadAhead.DefaultInFlight,
            release: null,
            cancellationToken);

    private static async Task<DeleteOutcome?> DeleteOneAsync(
        IObjectStore store, ObjectKey key, CancellationToken cancellationToken)
    {
        try
        {
            return (await store.DeleteAsync(key, DeleteConditions.None, cancellationToken).ConfigureAwait(false)).Outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Any fault type, as the sweep's: what is left costs a later
            // rebuild one read, and the next pass tries it again.
            return null;
        }
    }
}
