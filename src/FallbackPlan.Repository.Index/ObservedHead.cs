using System.Globalization;
using Bodu;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository.Index;

/// <summary>
/// How far a writer had got, according to the repository rather than
/// according to the writer (NFR-SEC-005).
/// </summary>
/// <remarks>
/// <para>
/// A writer's <c>sequence</c> file records what this machine handed out, and
/// it is exactly as durable as the state directory holding it. Lose it,
/// restore an older copy of it, or point a rebuilt machine at a repository it
/// used to write, and the writer begins handing out numbers the repository
/// already spent. That is caught — the store is immutable, so a colliding put
/// is refused — but it is caught partway through a backup, as an I/O error,
/// and the operator is told a store failed rather than that their machine's
/// allocation state is behind its own history.
/// </para>
/// <para>
/// The repository holds the same fact in a form that survives the machine.
/// This reads it.
/// </para>
/// </remarks>
public static class ObservedHead
{
    /// <summary>
    /// The highest sequence number <paramref name="store"/> attests for
    /// <paramref name="writer"/>, across both planes that record one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two planes, because one sequence space feeds several kinds of object
    /// (08 §2) and neither plane sees all of them:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// the <b>index</b> — signed checkpoint watermarks and signed delta
    /// sequences, plus gaps still inside the bounded patience, all from
    /// <paramref name="index"/> (07 §§4–6);
    /// </description></item>
    /// <item><description>
    /// the <b>journal</b> — whose keys carry the sequence in the clear
    /// (<c>journal/&lt;writer&gt;/&lt;sequence&gt;</c>, 08 §1), so this costs
    /// a prefix listing and no decryption at all.
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>The bound this does not reach, stated rather than implied.</b> Blob
    /// counters draw from the same space and are recorded only inside a write
    /// intent's encrypted payload and in each blob's envelope. For a run that
    /// completed they sit between its intent and its delta, so the attested
    /// head is above them; for a run interrupted after its blobs and before
    /// its delta, a counter may exceed everything here. That case is exactly
    /// an unaccounted obligation, which the index reports as a gap and this
    /// method folds in — and behind both, the store's refusal of a colliding
    /// put remains the last line of defence, as it was before this existed.
    /// </para>
    /// </remarks>
    /// <param name="store">The repository to ask.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="index">The loaded index, for the plane whose sequences are inside signed objects.</param>
    /// <param name="cancellationToken">Cancels the journal listing.</param>
    /// <returns>The highest attested sequence, or zero when the repository attests none.</returns>
    public static async ValueTask<ulong> OfAsync(
        IObjectStore store,
        WriterId writer,
        IndexState index,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(index);

        return Math.Max(
            index.ObservedHeadFor(writer),
            await JournalHeadAsync(store, writer, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The journal half of <see cref="OfAsync"/> on its own: the highest
    /// sequence <paramref name="store"/> attests for <paramref name="writer"/>
    /// in journal keys alone — one prefix listing, no reads, no key.
    /// </summary>
    /// <remarks>
    /// What a fan-out pass asks a destination (ADR-0062): a destination
    /// holds no index to load and the caller holds no credential for it, but
    /// the journal key carries the sequence in the clear, so the question
    /// "how far had this writer got, as far as this replica knows" costs a
    /// listing. It is below <see cref="OfAsync"/> where the index attests
    /// more than the journal does, and never above it.
    /// </remarks>
    /// <param name="store">The repository — or a replica of it — to ask.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The highest journal sequence, or zero when the store holds none for the writer.</returns>
    public static async ValueTask<ulong> JournalHeadAsync(
        IObjectStore store, WriterId writer, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);

        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(JournalPrefixOf(writer), ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            keys.Add(entry.Key.Value);
        }

        return JournalHeadOf(keys, writer);
    }

    /// <summary>
    /// The highest sequence a destination attests for <paramref name="writer"/>:
    /// its journal keys, and the number each of the writer's checkpoints drew,
    /// for the checkpoints <paramref name="replica"/> holds and
    /// <paramref name="archive"/> does not (ADR-0008 Amendment 5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A checkpoint draws its number after the delta it follows, and nothing
    /// else attests that number until the writer's next run. A state
    /// directory imaged between the two holds no checkpoint, and the
    /// destination's journal keys stop below it, so the destination's copy of
    /// the checkpoint is the only witness left. A checkpoint's key names no
    /// writer; the writer and the number are in its cleartext prefix, which
    /// is read alone, with no key.
    /// </para>
    /// <para>
    /// Nothing deletes a checkpoint, so an archive that is not behind holds
    /// every one its destination does, and the question costs a listing of
    /// each and no read. A checkpoint the archive lacks costs one read of its
    /// prefix, on every pass until the archive holds it, or once in all where
    /// the caller keeps what was read (ADR-0008 Amendment 7). The prefix is
    /// taken as a journal key is, unauthenticated: a wrong one can only raise
    /// the writer's next number.
    /// </para>
    /// </remarks>
    /// <param name="replica">The destination's copy of the repository.</param>
    /// <param name="archive">The set's own archive.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="cancellationToken">Cancels the listings and reads.</param>
    /// <returns>The highest sequence the destination attests, or zero when it attests none.</returns>
    public static ValueTask<ulong> WitnessHeadAsync(
        IObjectStore replica, IObjectStore archive, WriterId writer, CancellationToken cancellationToken) =>
        WitnessHeadAsync(replica, archive, writer, new CheckpointPrefixes(), cancellationToken);

    /// <summary>
    /// <see cref="WitnessHeadAsync(IObjectStore, IObjectStore, WriterId, CancellationToken)"/>,
    /// reading only the prefixes <paramref name="read"/> does not already
    /// hold for this destination, and keeping each one read there
    /// (ADR-0008 Amendment 7).
    /// </summary>
    /// <param name="replica">The destination's copy of the repository.</param>
    /// <param name="archive">The set's own archive.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="read">What this destination's checkpoints said when read before.</param>
    /// <param name="cancellationToken">Cancels the listings and reads.</param>
    /// <returns>The highest sequence the destination attests, or zero when it attests none.</returns>
    public static async ValueTask<ulong> WitnessHeadAsync(
        IObjectStore replica, IObjectStore archive, WriterId writer, CheckpointPrefixes read,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(replica);
        ThrowHelper.ThrowIfNull(archive);
        ThrowHelper.ThrowIfNull(read);

        var head = await JournalHeadAsync(replica, writer, cancellationToken).ConfigureAwait(false);

        var checkpoints = new List<string>();
        await foreach (var entry in replica.ListAsync(CheckpointPrefix, ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            checkpoints.Add(entry.Key.Value);
        }

        var lacked = await CheckpointsLackedAsync(checkpoints, archive, cancellationToken).ConfigureAwait(false);
        return Math.Max(head, await CheckpointHeadAsync(replica, lacked, writer, read, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The checkpoints among <paramref name="keys"/>, whichever writer drew
    /// them: what a peer's inventory names that only a checkpoint's prefix
    /// can say more of (ADR-0008 Amendment 6).
    /// </summary>
    /// <param name="keys">Object keys, from any prefix.</param>
    /// <returns>The checkpoint keys among them.</returns>
    public static IReadOnlyList<string> CheckpointsAmong(IEnumerable<string> keys)
    {
        ThrowHelper.ThrowIfNull(keys);
        return [.. keys.Where(key => key.StartsWith(CheckpointPrefix.Value, StringComparison.Ordinal))];
    }

    /// <summary>
    /// The checkpoints among <paramref name="keys"/> that
    /// <paramref name="archive"/> does not hold: the only ones whose number a
    /// state directory can have missed, since nothing deletes a checkpoint.
    /// </summary>
    /// <param name="keys">Object keys a destination holds, from any prefix.</param>
    /// <param name="archive">The set's own archive.</param>
    /// <param name="cancellationToken">Cancels the archive's listing.</param>
    /// <returns>The checkpoints the archive lacks; asks the archive nothing where <paramref name="keys"/> name none.</returns>
    public static async ValueTask<IReadOnlyList<ObjectKey>> CheckpointsLackedAsync(
        IEnumerable<string> keys, IObjectStore archive, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(archive);

        var checkpoints = CheckpointsAmong(keys);
        if (checkpoints.Count == 0)
        {
            return [];
        }

        var held = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var entry in archive.ListAsync(CheckpointPrefix, ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            held.Add(entry.Key.Value);
        }

        return [.. checkpoints.Where(key => !held.Contains(key)).Select(ObjectKey.Parse)];
    }

    /// <summary>
    /// The highest number <paramref name="writer"/> drew among
    /// <paramref name="checkpoints"/>, each read from its cleartext prefix in
    /// <paramref name="replica"/> and nothing more.
    /// </summary>
    /// <remarks>
    /// The caller names the checkpoints, so a store that answers no listing,
    /// a peer over its retrieval session, is asked for nothing but their
    /// prefixes. A prefix is taken as a journal key is, unauthenticated: a
    /// wrong one can only raise the writer's next number.
    /// </remarks>
    /// <param name="replica">Where the checkpoints are read.</param>
    /// <param name="checkpoints">The checkpoints to read.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The highest number the writer drew among them, or zero where none is its.</returns>
    public static ValueTask<ulong> CheckpointHeadAsync(
        IObjectStore replica, IEnumerable<ObjectKey> checkpoints, WriterId writer, CancellationToken cancellationToken) =>
        CheckpointHeadAsync(replica, checkpoints, writer, new CheckpointPrefixes(), cancellationToken);

    /// <summary>
    /// <see cref="CheckpointHeadAsync(IObjectStore, IEnumerable{ObjectKey}, WriterId, CancellationToken)"/>,
    /// reading only the prefixes <paramref name="read"/> does not already
    /// hold (ADR-0008 Amendment 7).
    /// </summary>
    /// <param name="replica">Where the checkpoints are read.</param>
    /// <param name="checkpoints">The checkpoints to count.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <param name="read">What these copies said when read before; each prefix read now is kept in it.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The highest number the writer drew among them, or zero where none is its.</returns>
    public static async ValueTask<ulong> CheckpointHeadAsync(
        IObjectStore replica, IEnumerable<ObjectKey> checkpoints, WriterId writer, CheckpointPrefixes read,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(checkpoints);
        ThrowHelper.ThrowIfNull(read);

        IReadOnlyList<ObjectKey> named = [.. checkpoints];
        await ReadCheckpointsAsync(replica, named, read, cancellationToken).ConfigureAwait(false);
        return read.HeadOf(named, writer);
    }

    /// <summary>
    /// Reads, from <paramref name="replica"/>, the cleartext prefix of each of
    /// <paramref name="checkpoints"/> that <paramref name="read"/> does not
    /// already hold, and keeps what each one names in it. A prefix that does
    /// not read is not kept, so a later call asks again.
    /// </summary>
    /// <remarks>
    /// The caller names the checkpoints, so a store that answers no listing,
    /// a peer over its retrieval session, is asked for nothing but their
    /// prefixes; a caller that dials such a store can ask
    /// <see cref="CheckpointPrefixes.Unread"/> first and not dial at all.
    /// </remarks>
    /// <param name="replica">Where the checkpoints are read.</param>
    /// <param name="checkpoints">The checkpoints to read.</param>
    /// <param name="read">What these copies said when read before.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>A task that completes when every unread prefix has been asked for.</returns>
    public static async ValueTask ReadCheckpointsAsync(
        IObjectStore replica, IEnumerable<ObjectKey> checkpoints, CheckpointPrefixes read,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(replica);
        ThrowHelper.ThrowIfNull(checkpoints);
        ThrowHelper.ThrowIfNull(read);

        var prefix = new byte[StandaloneRecordFraming.PrefixLength];
        foreach (var key in read.Unread(checkpoints))
        {
            if (await TryReadPrefixAsync(replica, key, prefix, cancellationToken).ConfigureAwait(false)
                && StandaloneRecordFraming.TryReadWriterAndCounter(prefix, out var drewFor, out var counter))
            {
                read.Read(key, drewFor, counter);
            }
        }
    }

    /// <summary>
    /// <see cref="JournalHeadAsync"/> over keys already in hand — the whole
    /// inventory a peer declares at the start of a push (peer-protocol 03
    /// §3.2), which already names every journal key it holds, so the
    /// question costs no second session there (ADR-0062 Amendment 1).
    /// </summary>
    /// <param name="keys">Object keys, from any prefix; only this writer's journal keys count.</param>
    /// <param name="writer">The writer to ask about.</param>
    /// <returns>The highest journal sequence among <paramref name="keys"/> for the writer, or zero.</returns>
    public static ulong JournalHeadOf(IEnumerable<string> keys, WriterId writer)
    {
        ThrowHelper.ThrowIfNull(keys);

        var head = 0UL;
        var prefix = JournalPrefixOf(writer).Value;

        // The journal key's last segment IS the sequence, zero-padded to a
        // fixed width so ordinal listing order is numeric order. Reading it
        // from the key rather than the record is what keeps this a listing.
        foreach (var key in keys)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            // A key that does not parse is not this method's damage to
            // report; the index loader and the journal store both name it,
            // and guessing a sequence from it would be worse than ignoring it.
            if (ulong.TryParse(
                    key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence))
            {
                head = Math.Max(head, sequence);
            }
        }

        return head;
    }

    // A checkpoint that will not read, or reads short, is not this method's
    // damage to report: the index loader names it where it opens one.
    private static async ValueTask<bool> TryReadPrefixAsync(
        IObjectStore store, ObjectKey key, byte[] prefix, CancellationToken cancellationToken)
    {
        using var read = await store.OpenReadAsync(
            key,
            store.Capabilities.RangedReads ? new ObjectRange(0, prefix.Length) : null,
            cancellationToken).ConfigureAwait(false);
        if (read.Outcome != OpenReadOutcome.Found)
        {
            return false;
        }

        return await read.Content!.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false) == prefix.Length;
    }

    /// <summary>Where every checkpoint lives, whichever writer drew it (specification 07 §5).</summary>
    private static readonly ObjectPrefix CheckpointPrefix = ObjectPrefix.Parse("index/checkpoint/");

    /// <summary>The prefix under which one writer's journal keys live: <c>journal/&lt;writer&gt;/</c>.</summary>
    private static ObjectPrefix JournalPrefixOf(WriterId writer) =>
        ObjectPrefix.Parse(MetadataStoreKeys.Journal(writer, 0).Value[..^MetadataStoreKeys.Decimal16Length]);
}
