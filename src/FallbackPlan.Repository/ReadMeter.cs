using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>
/// Counts every byte read through the stores it meters, so a restore can say
/// how much it took from a copy it read around to (ADR-0075 Amendment 4) and
/// from all its stores together (Amendment 5).
/// </summary>
/// <remarks>
/// What is counted is what a store gave: a footer read to find a record, and
/// a record whose checks then failed there, are bytes the store served all the
/// same. A store metered twice, by two meters, counts in each.
/// </remarks>
public sealed class ReadMeter
{
    private long _bytesRead;

    /// <summary>Every byte read through the stores this meter metered.</summary>
    public ulong BytesRead => (ulong)Interlocked.Read(ref _bytesRead);

    /// <summary>The store, counting what is read through it.</summary>
    /// <param name="store">The store to meter.</param>
    /// <returns>A store that reads, lists and writes as <paramref name="store"/> does.</returns>
    public IObjectStore Metered(IObjectStore store) => new ReadMeteredStore(store, this);

    /// <summary>The copy, counting what is read from the store it opens.</summary>
    /// <param name="copy">The copy to meter.</param>
    /// <returns>The copy under its own name, opening its store metered.</returns>
    public CopySource Metered(CopySource copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return copy with
        {
            OpenAsync = async cancellationToken =>
                await copy.OpenAsync(cancellationToken).ConfigureAwait(false) is { } store ? Metered(store) : null,
        };
    }

    /// <summary>Adds what one read gave.</summary>
    internal void Add(int read) => Interlocked.Add(ref _bytesRead, read);
}
