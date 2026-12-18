using System.Runtime.CompilerServices;

namespace FallbackPlan.Storage.Abstractions;

/// <summary>
/// The promises every listing makes, held of one read from a store the
/// product does not control (ADR-0012 Amendment 13): a listing comes in
/// ordinal key order, and holds nothing at or before the point it was asked
/// to resume after.
/// </summary>
public static class ListingContract
{
    /// <summary>
    /// The listing from the first key after the point it was asked to resume
    /// after, ended at the first key that comes at or before the one the
    /// store listed ahead of it.
    /// </summary>
    /// <remarks>
    /// A store that ignores where to resume lists from the start, and what it
    /// repeats is passed over here, so it costs the reading and never a key
    /// the caller has passed. A store that lists out of key order is refused
    /// rather than read on: a pass reads two stores' listings in step, and a
    /// key out of its place would be read as one the store does not hold.
    /// </remarks>
    /// <param name="listing">The listing as the store sent it.</param>
    /// <param name="options">What the listing was asked for.</param>
    /// <param name="outOfOrder">
    /// The refusal of a key listed at or before the one ahead of it, as the
    /// store says it, a whole sentence naming the store: given the key, then
    /// the key listed ahead of it.
    /// </param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The listing, held to its promises.</returns>
    /// <exception cref="IOException">The store listed a key at or before the one it listed ahead of it.</exception>
    public static async IAsyncEnumerable<ObjectEntry> HeldToKeyOrder(
        IAsyncEnumerable<ObjectEntry> listing,
        ListOptions options,
        Func<string, string, string> outOfOrder,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(outOfOrder);

        var resumeAfter = options.ResumeAfter;
        string? previous = null;
        await foreach (var entry in listing.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var key = entry.Key.Value;

            // Every key is held to the order, those passed over included: a
            // store that put one out of its place keeps no order to rely on.
            if (previous is not null && string.CompareOrdinal(key, previous) <= 0)
            {
                throw new IOException(outOfOrder(key, previous));
            }

            previous = key;
            if (resumeAfter is not null && string.CompareOrdinal(key, resumeAfter) <= 0)
            {
                continue;
            }

            yield return entry;
        }
    }
}
