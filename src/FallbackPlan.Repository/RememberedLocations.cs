using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Repository;

/// <summary>
/// Where records are, as a reader's location source answered
/// ([ADR-0227](../../docs/adr/0227-a-restore-asks-the-catalogue-where-a-record-is-once.md)):
/// what a read ahead was told, kept for the reads that follow it, so each
/// record costs its catalogue one query and not one for each step that
/// handles it.
/// </summary>
/// <remarks>
/// <para>
/// Bounded by count, the oldest let go first, so what it holds is stated
/// by its capacity and not by the size of what is read (NFR-PERF-001).
/// </para>
/// <para>
/// It only ever holds an answer: a record the source did not know is asked
/// again, never taken as known to be nowhere. And an answer held here is
/// what a location always is to a reader, a hint: one that has gone stale
/// fails its fast read and the footer answers, exactly as a stale answer
/// from the catalogue itself would.
/// </para>
/// </remarks>
internal sealed class RememberedLocations
{
    private readonly int _capacity;
    private readonly Dictionary<ObjectId, ResolvedLocation> _held = [];
    private readonly Queue<ObjectId> _order = new();

    /// <summary>A memory of at most <paramref name="capacity"/> locations.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below one.</exception>
    public RememberedLocations(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    /// <summary>How many locations are held.</summary>
    public int Count => _held.Count;

    /// <summary>The location remembered for <paramref name="objectId"/>, if one is.</summary>
    public bool TryRecall(ObjectId objectId, out ResolvedLocation location) =>
        _held.TryGetValue(objectId, out location!);

    /// <summary>Remembers <paramref name="location"/> for <paramref name="objectId"/>, letting the oldest go past capacity.</summary>
    public void Remember(ObjectId objectId, ResolvedLocation location)
    {
        if (_held.TryAdd(objectId, location))
        {
            _order.Enqueue(objectId);
        }
        else
        {
            _held[objectId] = location;
        }

        while (_held.Count > _capacity)
        {
            _held.Remove(_order.Dequeue());
        }
    }

    /// <summary>Lets every location go.</summary>
    public void Forget()
    {
        _held.Clear();
        _order.Clear();
    }
}
