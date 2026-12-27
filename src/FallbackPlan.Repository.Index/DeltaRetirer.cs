using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository.Index;

/// <summary>What one retirement pass did at one store.</summary>
/// <param name="Retired">The deltas deleted from their keys.</param>
/// <param name="Unsettled">
/// How many deltas a checkpoint carries whose writer has not published at the
/// store since; a pass after that writer's next publication retires them.
/// </param>
public sealed record DeltaRetirement(IReadOnlyList<DeltaId> Retired, int Unsettled)
{
    /// <summary>A pass that retired nothing and found nothing waiting.</summary>
    public static DeltaRetirement None { get; } = new([], 0);
}

/// <summary>One delta a retirement at a store may delete, and the key it sits at there.</summary>
/// <param name="DeltaId">The delta.</param>
/// <param name="Key">Its key at the store judged.</param>
public sealed record RetirableDelta(DeltaId DeltaId, ObjectKey Key);

/// <summary>What a retirement at one store would delete, judged and not done.</summary>
/// <param name="Retirable">
/// Each delta a settled checkpoint at the store carries in a copy that opens
/// and is byte for byte the object at the delta's key.
/// </param>
/// <param name="Unsettled">
/// How many deltas a checkpoint carries whose writer has not published at the
/// store since.
/// </param>
public sealed record DeltaJudgement(IReadOnlyList<RetirableDelta> Retirable, int Unsettled)
{
    /// <summary>A judgement that found nothing to retire and nothing waiting.</summary>
    public static DeltaJudgement None { get; } = new([], 0);
}

/// <summary>
/// Retires the deltas a store's checkpoints carry (specification 07 §7;
/// FR-MAN-017): deletes a delta's key once the same store holds a checkpoint
/// whose copy of it opens and is byte for byte the object at that key, and the
/// checkpoint's writer has published there since.
/// </summary>
/// <remarks>
/// <para>
/// The decision is the store's own: every fact it rests on is read from the
/// store the delta is deleted from, at the time it is deleted. Checkpoints are
/// never deleted, so whichever checkpoint's authority a delta goes on, every
/// reader of that store still applies it, and concurrent checkpoints carrying
/// different sets need no tie-break.
/// </para>
/// <para>
/// A reader racing the deletion loses nothing because it lists the deltas
/// before the checkpoints and looks again among the checkpoints for a listed
/// delta that is gone (07 §5.2). That holds only where a listing shows every
/// put completed before it began, so a store whose listing may lag is not
/// touched.
/// </para>
/// <para>
/// The grace is one publication of the checkpoint's writer, read from journal
/// keys, which carry their sequence in the clear (08 §1): a journal key above
/// the checkpoint's own number. A reader built before 07 §5.2 lists the
/// checkpoints first; a checkpoint that old was durable before any such
/// reader's load that ends now could have begun, unless that load outlasted a
/// whole publication.
/// </para>
/// </remarks>
public sealed class DeltaRetirer : IDisposable
{
    private readonly IObjectStore _store;
    private readonly IndexLoader _loader;
    private readonly ILogger _log;

    /// <summary>Creates a retirer for one store.</summary>
    /// <param name="store">The store whose deltas are retired; every fact is read from it.</param>
    /// <param name="repositoryId">The repository.</param>
    /// <param name="credential">What opens the checkpoints and the copies they carry.</param>
    /// <param name="logger">Where a pass that retired something is recorded.</param>
    public DeltaRetirer(
        IObjectStore store, RepositoryId repositoryId, RepositoryWriteCredential credential, ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);

        _store = store;
        _log = logger ?? NullLogger.Instance;
        _loader = new IndexLoader(store, repositoryId, credential);
    }

    /// <summary>
    /// What earlier passes learned of the repository's checkpoints, so a pass
    /// opens only the checkpoints carrying a delta still at its key; a fresh
    /// one opens every checkpoint once.
    /// </summary>
    public CheckpointCoverage Coverage { get; init; } = new();

    /// <summary>Retires every admitted delta the store's settled checkpoints carry.</summary>
    /// <remarks>
    /// Up to eight deletes are sent at once (ADR-0242 Amendment 6), and what
    /// was retired is reported in the order it was judged. A pass that fails
    /// or is cancelled sends no further delete, and returns only once every
    /// delete it sent has been answered.
    /// </remarks>
    /// <param name="admit">Which deltas may go; null admits every one.</param>
    /// <param name="cancellationToken">Cancels the pass; a delta already deleted stays retired.</param>
    public async ValueTask<DeltaRetirement> RetireAsync(Func<DeltaId, bool>? admit, CancellationToken cancellationToken)
    {
        var judged = await JudgeAsync(admit, cancellationToken).ConfigureAwait(false);

        var retired = new List<DeltaId>();
        var pending = new Queue<(DeltaId DeltaId, Task<DeleteResult> Delete)>();
        try
        {
            foreach (var (deltaId, key) in judged.Retirable)
            {
                if (pending.Count == ListingReadAhead.DefaultInFlight)
                {
                    await TakeAsync(pending.Dequeue(), retired).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                pending.Enqueue((deltaId, _store.DeleteAsync(key, DeleteConditions.None, cancellationToken).AsTask()));
            }

            while (pending.Count > 0)
            {
                await TakeAsync(pending.Dequeue(), retired).ConfigureAwait(false);
            }
        }
        finally
        {
            // A delete still running would reach the store after its caller
            // believes the pass is done with it.
            await ((Task)Task.WhenAll(pending.Select(waiting => waiting.Delete))).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (retired.Count > 0 || judged.Unsettled > 0)
        {
            Log.DeltasRetired(_log, retired.Count, judged.Unsettled);
        }

        return new DeltaRetirement(retired, judged.Unsettled);
    }

    private static async Task TakeAsync((DeltaId DeltaId, Task<DeleteResult> Delete) sent, List<DeltaId> retired)
    {
        if ((await sent.Delete.ConfigureAwait(false)).Outcome == DeleteOutcome.Deleted)
        {
            retired.Add(sent.DeltaId);
        }
    }

    /// <summary>
    /// What <see cref="RetireAsync"/> would delete, judged by the same rule
    /// from the same store and deleting nothing.
    /// </summary>
    /// <remarks>
    /// For a store this side reads and cannot delete from: a peer's replica,
    /// read over retrieval, whose owner is told what passes in an instruction
    /// the peer checks against the reclaim key (ADR-0098 Amendment 1).
    /// </remarks>
    /// <param name="admit">Which deltas may go; null admits every one.</param>
    /// <param name="cancellationToken">Cancels the listings and the reads.</param>
    public async ValueTask<DeltaJudgement> JudgeAsync(Func<DeltaId, bool>? admit, CancellationToken cancellationToken)
    {
        if (_store.Capabilities.ListingConsistency != ListingConsistency.Strong)
        {
            return DeltaJudgement.None;
        }

        var present = new Dictionary<DeltaId, ObjectEntry>();
        await foreach (var entry in _store.ListAsync(ObjectPrefix.Parse("index/delta/"), ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            if (MetadataStoreKeys.TryParseIndexDelta(entry.Key, out var deltaId) && admit?.Invoke(deltaId) != false)
            {
                present.TryAdd(deltaId, entry);
            }
        }

        if (present.Count == 0)
        {
            return DeltaJudgement.None;
        }

        var carriers = await CarriersAsync([.. present.Keys], cancellationToken).ConfigureAwait(false);

        var journalHeads = new Dictionary<WriterId, ulong>();
        var settledCopies = new List<(DeltaId DeltaId, ObjectEntry Entry, List<ReadOnlyMemory<byte>> Copies)>();
        var unsettled = 0;

        foreach (var (deltaId, copies) in carriers)
        {
            var settled = new List<ReadOnlyMemory<byte>>();
            foreach (var (_, writer, counter, copy) in copies)
            {
                if (!journalHeads.TryGetValue(writer, out var head))
                {
                    head = await ObservedHead.JournalHeadAsync(_store, writer, cancellationToken).ConfigureAwait(false);
                    journalHeads[writer] = head;
                }

                if (head > counter)
                {
                    settled.Add(copy);
                }
            }

            if (settled.Count == 0)
            {
                unsettled++;
                continue;
            }

            settledCopies.Add((deltaId, present[deltaId], settled));
        }

        // Each settled delta is read at its key eight at once and judged in
        // the order its carriers were (ADR-0242 Amendment 4).
        var retirable = new List<RetirableDelta>();
        var index = 0;
        await foreach (var (entry, atKey) in ListingReadAhead.ReadAsync(
            _store, settledCopies.Select(candidate => candidate.Entry).ToAsyncEnumerable(),
            ListingReadAhead.DefaultInFlight, cancellationToken).ConfigureAwait(false))
        {
            var (deltaId, _, settled) = settledCopies[index++];
            if (atKey is null || !settled.Any(copy => copy.Span.SequenceEqual(atKey)))
            {
                continue;
            }

            retirable.Add(new RetirableDelta(deltaId, entry.Key));
        }

        return new DeltaJudgement(retirable, unsettled);
    }

    /// <summary>
    /// Which of <paramref name="deltaIds"/> a checkpoint at the store carries
    /// in a copy that opens: the deltas a reader of the store applies whether
    /// or not their keys are there.
    /// </summary>
    /// <param name="deltaIds">The deltas asked about.</param>
    /// <param name="cancellationToken">Cancels the listing and the reads.</param>
    public async ValueTask<IReadOnlySet<DeltaId>> CarriedAsync(
        IEnumerable<DeltaId> deltaIds, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(deltaIds);

        var wanted = deltaIds.ToHashSet();
        return wanted.Count == 0
            ? wanted
            : (await CarriersAsync(wanted, cancellationToken).ConfigureAwait(false)).Keys.ToHashSet();
    }

    // Every checkpoint copy of a wanted delta that opens, with the key, writer
    // and number of the checkpoint carrying it.
    private async ValueTask<Dictionary<DeltaId, List<(ObjectKey Checkpoint, WriterId Writer, ulong Counter, ReadOnlyMemory<byte> Copy)>>> CarriersAsync(
        HashSet<DeltaId> wanted, CancellationToken cancellationToken)
    {
        // The loader reports damage; a retirer only declines to act on it.
        var findings = new List<DamageFinding>();
        var carriers = new Dictionary<DeltaId, List<(ObjectKey, WriterId, ulong, ReadOnlyMemory<byte>)>>();

        // Eight are read at once and each is opened in listing order, which
        // is the order the deltas they carry are judged in.
        var unknownOrCarrying = _store.ListAsync(ObjectPrefix.Parse("index/checkpoint/"), ListOptions.Default, cancellationToken)
            .Where(entry => !Coverage.TryGetCarried(entry.Key, out var known) || known.Any(wanted.Contains));
        await foreach (var (entry, bytes) in ListingReadAhead.ReadAsync(
            _store, unknownOrCarrying, ListingReadAhead.DefaultInFlight, cancellationToken).ConfigureAwait(false))
        {
            if (bytes is null)
            {
                continue;
            }

            var opened = _loader.OpenCheckpoint(entry.Key, bytes, findings);
            var checkpoint = opened?.Checkpoint.Checkpoint;
            Coverage.Read(entry.Key, checkpoint is { CarriesDeltas: true } ? checkpoint.SubsumedDeltaIds : []);
            if (opened is not { } carrier || checkpoint is not { CarriesDeltas: true })
            {
                continue;
            }

            for (var index = 0; index < checkpoint.SubsumedDeltaIds.Count; index++)
            {
                var deltaId = checkpoint.SubsumedDeltaIds[index];
                var copy = checkpoint.SubsumedDeltas[index];
                if (!wanted.Contains(deltaId) ||
                    _loader.OpenDelta($"{entry.Key}, delta {deltaId}", copy.ToArray(), findings) is null)
                {
                    continue;
                }

                if (!carriers.TryGetValue(deltaId, out var copies))
                {
                    copies = [];
                    carriers[deltaId] = copies;
                }

                copies.Add((entry.Key, carrier.Counter.Writer, carrier.Counter.Counter, copy));
            }
        }

        return carriers;
    }

    /// <inheritdoc />
    public void Dispose() => _loader.Dispose();
}
