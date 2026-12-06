using Bodu;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository.Index;

/// <summary>
/// What one destination's copies of a repository's checkpoints said of
/// themselves: the writer and the number each one's cleartext prefix named,
/// as read (ADR-0008 Amendment 7).
/// </summary>
/// <remarks>
/// <para>
/// A checkpoint's key names one immutable object, so a prefix read once
/// stands for every later read of that copy. Another writer's checkpoint,
/// which the archive never holds, then costs one read where it cost one on
/// every pass, and at a peer a retrieval session dialled for nothing else.
/// A prefix that did not read is not kept, and is asked again.
/// </para>
/// <para>
/// One is kept for each destination. A prefix is read unauthenticated, from
/// one copy, so what one destination's copy said is not taken for
/// another's. It grows with the checkpoints the destination holds and the
/// archive lacks, which every pass already lists.
/// </para>
/// </remarks>
public sealed class CheckpointPrefixes
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ObjectKey, (WriterId Writer, ulong Counter)> _read = [];

    /// <summary>The checkpoints among <paramref name="checkpoints"/> whose prefixes have not been read.</summary>
    /// <param name="checkpoints">Checkpoint keys.</param>
    /// <returns>Those not yet read, in the order named.</returns>
    public IReadOnlyList<ObjectKey> Unread(IEnumerable<ObjectKey> checkpoints)
    {
        ThrowHelper.ThrowIfNull(checkpoints);
        lock (_gate)
        {
            return [.. checkpoints.Where(key => !_read.ContainsKey(key))];
        }
    }

    /// <summary>
    /// The highest number <paramref name="writer"/> drew among
    /// <paramref name="checkpoints"/>, as their prefixes were read. One not
    /// yet read counts for nothing.
    /// </summary>
    /// <param name="checkpoints">Checkpoint keys.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <returns>The highest number, or zero where none read is the writer's.</returns>
    public ulong HeadOf(IEnumerable<ObjectKey> checkpoints, WriterId writer)
    {
        ThrowHelper.ThrowIfNull(checkpoints);
        var head = 0UL;
        lock (_gate)
        {
            foreach (var key in checkpoints)
            {
                if (_read.TryGetValue(key, out var drew) && drew.Writer == writer)
                {
                    head = Math.Max(head, drew.Counter);
                }
            }
        }

        return head;
    }

    internal void Read(ObjectKey checkpoint, WriterId writer, ulong counter)
    {
        lock (_gate)
        {
            _read[checkpoint] = (writer, counter);
        }
    }
}
