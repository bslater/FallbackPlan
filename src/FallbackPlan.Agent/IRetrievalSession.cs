using FallbackPlan.Protocol;

namespace FallbackPlan.Agent;

/// <summary>
/// The two requests a peer replica answers over a retrieval session
/// (peer-protocol 07 §3.3–3.4), and the peer that answers them.
/// </summary>
internal interface IRetrievalSession
{
    /// <summary>The peer, as a message names it to a person.</summary>
    string Peer { get; }

    /// <summary>One page of the replica's listing, of the keys under <paramref name="prefix"/> after <paramref name="after"/>.</summary>
    /// <param name="prefix">The prefix listed.</param>
    /// <param name="after">The point to resume after; empty starts at the beginning.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    ValueTask<RetrieveListPage> ListPageAsync(string prefix, string after, CancellationToken cancellationToken);

    /// <summary>One bounded read of one object; length 0 stats it.</summary>
    /// <param name="key">The object's key.</param>
    /// <param name="offset">Where the read starts.</param>
    /// <param name="length">How many bytes to read, at most the chunk bound.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    ValueTask<RetrieveData> ReadAsync(string key, ulong offset, ulong length, CancellationToken cancellationToken);
}
