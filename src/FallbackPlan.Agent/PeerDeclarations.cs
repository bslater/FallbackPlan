namespace FallbackPlan.Agent;

/// <summary>
/// The blobs each peer declared holding for a set when a push to it last
/// ended with a receipt that verified, kept for a converted set whose staging
/// archive is still to be retired (ADR-0233 §2). Nothing but a push asks a
/// peer what it holds, so the pass's retirement step takes what its own
/// pushes left here, and takes it all: a declaration is never read by a later
/// pass than the one that made it.
/// </summary>
/// <remarks>
/// Blob keys alone are kept, a set's worth for each peer until the pass ends,
/// since retirement needs only those of a peer: every other object is held by
/// the set's metadata store, which retirement reads for itself.
/// </remarks>
internal sealed class PeerDeclarations
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Dictionary<string, IReadOnlySet<string>>> _bySet = new(StringComparer.Ordinal);

    /// <summary>Forgets what a peer declared for a set, before a push to it that may not end well.</summary>
    /// <param name="setId">The set.</param>
    /// <param name="destination">The peer, by its destination name.</param>
    public void Forget(string setId, string destination)
    {
        lock (_gate)
        {
            if (_bySet.TryGetValue(setId, out var peers))
            {
                peers.Remove(destination);
            }
        }
    }

    /// <summary>Keeps what a peer declared holding for a set once a push to it has ended.</summary>
    /// <param name="setId">The set.</param>
    /// <param name="destination">The peer, by its destination name.</param>
    /// <param name="blobs">Each blob it holds, by its key from <c>blobs/</c> on.</param>
    public void Record(string setId, string destination, IReadOnlySet<string> blobs)
    {
        lock (_gate)
        {
            if (!_bySet.TryGetValue(setId, out var peers))
            {
                peers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
                _bySet[setId] = peers;
            }

            peers[destination] = blobs;
        }
    }

    /// <summary>Takes every declaration kept, set by set, and keeps none.</summary>
    public Dictionary<string, Dictionary<string, IReadOnlySet<string>>> TakeAll()
    {
        lock (_gate)
        {
            var taken = new Dictionary<string, Dictionary<string, IReadOnlySet<string>>>(_bySet, StringComparer.Ordinal);
            _bySet.Clear();
            return taken;
        }
    }
}
