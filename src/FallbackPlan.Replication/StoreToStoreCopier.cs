using Bodu;
using System.Runtime.CompilerServices;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Replication.Resources;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Replication;

/// <summary>What one convergence pass did.</summary>
/// <param name="Copied">Objects the destination lacked and now holds.</param>
/// <param name="AlreadyHeld">Objects the destination already held.</param>
public sealed record CopyOutcome(long Copied, long AlreadyHeld)
{
    /// <summary>Objects examined in total.</summary>
    public long Examined => Copied + AlreadyHeld;
}

/// <summary>
/// How much of what a destination is owed it holds, as a pass discovers it.
/// </summary>
/// <remarks>
/// <para>
/// The denominator a completion figure needs, produced as a by-product of
/// work the pass already does: converging a destination means listing both
/// sides, so the bytes are in hand and only need adding up. Measuring this
/// on a status poll instead would mean listing a whole replica to answer a
/// question nobody asked.
/// </para>
/// <para>
/// Reported as it goes rather than returned at the end, because the answer
/// matters most when the pass does <em>not</em> finish: a drive pulled
/// halfway leaves a destination genuinely part-full, and a figure that only
/// exists on success could never say so.
/// </para>
/// </remarks>
/// <param name="HeldBytes">Bytes the destination holds of what it is owed.</param>
/// <param name="OwedBytes">Bytes it is owed in total. Zero when the source has nothing for it.</param>
public sealed record CopyProgress(long HeldBytes, long OwedBytes);

/// <summary>
/// How much of the namespace a pass walks (ADR-0056): the dependency phases
/// alone, or those plus the catch-all sweep for objects under prefixes no
/// phase names.
/// </summary>
/// <remarks>
/// The catch-all phase is a correctness net for a repository written by a
/// version this one has never heard of, and it is the only part of a pass that
/// cannot be scoped to a prefix: "every key no named phase claims" is found by
/// a sweep that resumes past each named range, a listing request each, for a
/// set of objects that is normally empty. An incremental pass leaves it out; a
/// reconciling pass takes it, and a reconciling pass is what runs on the
/// reconciliation cadence.
/// </remarks>
public enum CopyScope
{
    /// <summary>The named dependency phases only.</summary>
    Incremental,

    /// <summary>Every phase, the catch-all sweep included.</summary>
    Reconcile,
}

/// <summary>What one filtered convergence did — the FR-GC-010 shape.</summary>
/// <param name="Copied">Objects the destination lacked and its policy keeps.</param>
/// <param name="AlreadyHeld">Objects the destination already held and keeps.</param>
/// <param name="Deleted">Objects the destination held and its policy no longer keeps.</param>
/// <param name="Spared">Objects the policy dropped but a sibling is still owed — held for now (FR-GC-009).</param>
/// <param name="Refused">
/// Objects the policy dropped whose delete the destination did not carry out,
/// and so still holds (ADR-0171). The objects they may reach were left with
/// them, and are among <paramref name="HeldBack"/>.
/// </param>
/// <param name="RefusedBytes">
/// How many bytes the refused objects hold, as the destination sized them
/// once it had refused (ADR-0171 Amendment 1): the space its policy released
/// that is not reclaimed. What they may reach is held too, and is counted in
/// <paramref name="HeldBackBytes"/> instead.
/// </param>
/// <param name="Retained">
/// How many of <paramref name="Deleted"/> the destination answered and kept
/// all the same, as a bucket that keeps versions does (ADR-0171 Amendment 2).
/// They no longer list or read, so they are deleted as far as the replica
/// goes, and nothing beneath them is held back for them.
/// </param>
/// <param name="RetainedBytes">How many bytes the destination said it kept of <paramref name="Retained"/>.</param>
/// <param name="SoftDeleted">
/// How many of <paramref name="Deleted"/> the destination keeps only for a
/// period of its own and then releases, as an account under soft delete does
/// (ADR-0171 Amendment 4). Counted apart from <paramref name="Retained"/>
/// because nothing needs doing for them to come back.
/// </param>
/// <param name="SoftDeletedBytes">
/// How many bytes <paramref name="SoftDeleted"/> hold: what the destination
/// said, or else what its listing gave before the delete.
/// </param>
/// <param name="HeldBack">
/// Objects the policy dropped in the phases beneath a refusal, which the pass
/// left in place because what was refused may reach them (ADR-0171
/// Amendment 5). Only what the pass would otherwise have deleted: not what a
/// sibling is still owed, which is <paramref name="Spared"/>.
/// </param>
/// <param name="HeldBackBytes">How many bytes <paramref name="HeldBack"/> hold, by the destination's own listing.</param>
public sealed record ConvergeOutcome(
    long Copied,
    long AlreadyHeld,
    long Deleted,
    long Spared = 0,
    long Refused = 0,
    long RefusedBytes = 0,
    long Retained = 0,
    long RetainedBytes = 0,
    long SoftDeleted = 0,
    long SoftDeletedBytes = 0,
    long HeldBack = 0,
    long HeldBackBytes = 0);

/// <summary>
/// Copies one repository archive's missing objects from any object store to
/// any other — the fan-out primitive of ADR-0034 §3, and the seam a cloud
/// provider later plugs into (ADR-0012 Amendment 2). It reads raw objects and
/// never decrypts one; what a wire cannot read, a copier cannot either.
/// </summary>
/// <remarks>
/// <para>
/// The ordering discipline is the caller obligation ADR-0012 Amendment 2
/// records, and it is this type's whole reason to exist over a naive loop:
/// objects copy in dependency phases — identity first, then blobs, then the
/// metadata that references them, snapshots last — so a copy interrupted at
/// any byte leaves the destination a <i>lagging but valid</i> replica. A
/// snapshot object's presence at the destination therefore means everything
/// it references is already there, which is ADR-0011's per-replica commit
/// rule enforced by copy order — where the source holds it all. A caller that
/// finds the closure did not all arrive holds the record back
/// (ADR-0198 Amendment 3).
/// </para>
/// <para>
/// Interruption costs nothing but progress: every put is create-if-absent
/// (<see cref="PutOutcome.AlreadyExists"/> is the idempotent-retry answer),
/// so a re-run converges from the destination's own inventory with no
/// checkpoint to keep — the same resumption story peer replication proved
/// (peer-protocol 03 §5).
/// </para>
/// <para>
/// Up to eight puts of a phase are held at once (ADR-0244), and a phase's
/// puts are all answered before the next phase's first is sent: a pass that
/// stops leaves the objects of one phase with gaps among them rather than a
/// prefix of them, and none of a later phase. Nothing reads a phase's order.
/// A convergence's deletes go the same way, eight of a phase at a time in
/// reverse phase order (Amendment 1), so a refusal is answered before any
/// phase beneath it is listed.
/// </para>
/// </remarks>
public static class StoreToStoreCopier
{
    /// <summary>
    /// The dependency phases, in copy order. Within a phase, order is the
    /// store's ordinal listing order and carries no meaning. The catch-all
    /// phase (<c>""</c>) exists so an object under a prefix this list has
    /// never heard of is copied rather than silently skipped — before
    /// snapshots, because only snapshots assert completeness.
    /// </summary>
    private static readonly string[] PhasePrefixes =
    [
        "repository-format",

        // Beside the descriptor it qualifies, so a destination learns of a
        // move before the objects written under it arrive (ADR-0066).
        "format-upgrade/",
        "blobs/",
        "journal/",
        "index/delta/",
        "index/checkpoint/",

        // Named, not left to the catch-all: hints and audit records are part
        // of the namespace specification 01 §2 defines, so a pass that skipped
        // the catch-all sweep would leave real objects behind rather than
        // hypothetical ones (ADR-0056). The catch-all is for prefixes this
        // build has never heard of, and it is only correct to leave it out of
        // an incremental pass if everything the build DOES write is named here.
        "hints/",
        "audit/",
        "",
        SnapshotsPhase,
    ];

    /// <summary>The phase of snapshot records, the last copied: a record's presence says the backup is there.</summary>
    private const string SnapshotsPhase = "snapshots/";

    /// <summary>
    /// Prefixes that never leave the set's archive: lifecycle objects
    /// belong to the collector that runs there, and destinations are
    /// converged, never collected (ADR-0009 Amendment 4) — a tombstone or a
    /// lease at a replica would be an instruction nobody there may act on.
    /// </summary>
    private static readonly string[] StagingOnlyPrefixes = ["tombstones/", "leases/"];

    /// <summary>
    /// Whether a pass under <paramref name="scope"/> carries the object at
    /// <paramref name="key"/>: what a caller asking about the destination
    /// afterwards may expect to find there.
    /// </summary>
    /// <param name="key">The object's store key.</param>
    /// <param name="scope">The pass's scope.</param>
    public static bool Carries(string key, CopyScope scope)
    {
        ThrowHelper.ThrowIfNull(key);
        return !StagingOnly(key) && (scope == CopyScope.Reconcile || !InPhase(key, string.Empty));
    }

    /// <summary>Converges the destination to hold every object the source holds.</summary>
    /// <param name="source">The archive to read — a set's archive, ordinarily.</param>
    /// <param name="destination">The store to fill.</param>
    /// <param name="cancellationToken">Stops the copy; a re-run resumes from the destination's inventory.</param>
    /// <param name="destinationName">The destination's configured name, for the log alone.</param>
    /// <param name="logger">Where the pass reports itself.</param>
    /// <param name="progress">
    /// Told how much of what the destination is owed it holds, as the pass
    /// discovers it. Reported while copying rather than returned at the end,
    /// so a pass that dies halfway still leaves the caller a true figure.
    /// </param>
    /// <param name="scope">
    /// Whether to walk the catch-all phase as well as the named ones. A pass
    /// on the reconciliation cadence takes it; the ones between do not.
    /// </param>
    /// <param name="holds">
    /// Told each key the destination holds once the pass has looked at it,
    /// whether it was there already or has just been copied: what lets a
    /// caller count a backup's files as their content lands.
    /// </param>
    /// <param name="withholds">
    /// Asked of each snapshot record the destination lacks, once every other
    /// phase is done; a record it names is not sent (ADR-0198 Amendment 3).
    /// </param>
    /// <returns>What was copied and what was already there.</returns>
    public static async ValueTask<CopyOutcome> CopyAsync(
        IObjectStore source,
        IObjectStore destination,
        CancellationToken cancellationToken,
        string? destinationName = null,
        ILogger? logger = null,
        IProgress<CopyProgress>? progress = null,
        CopyScope scope = CopyScope.Reconcile,
        Action<string>? holds = null,
        Func<string, bool>? withholds = null)
    {
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(destination);

        var log = logger ?? NullLogger.Instance;
        var name = new LogLabel(destinationName ?? "the destination");

        Log.ReplicationStarting(log, name, new LogLabel("copy"));

        var copied = 0L;
        var alreadyHeld = 0L;

        // The completion figures. Owed grows as the phases reveal what the
        // source holds, so an early reading understates the denominator —
        // which is why the pair is only recorded once the pass ends, and why
        // both halves travel together rather than as two independent numbers
        // a reader could pair up out of step.
        var heldBytes = 0L;
        var owedBytes = 0L;

        foreach (var phase in PhasePrefixes)
        {
            if (Skip(phase, scope))
            {
                continue;
            }

            // The destination's listing for THIS phase, read in step with the
            // source's: the diff that makes a catch-up cost the gap rather
            // than the archive, with no key set of either side resident to
            // answer it. Null for the catch-all phase, whose keys are normally
            // none and are answered one at a time.
            await using var held = HeldUnder(destination, phase, cancellationToken);

            await foreach (var (entry, put) in PutsAsync(
                source, destination, LackedAsync(phase, held, cancellationToken), log, cancellationToken).ConfigureAwait(false))
            {
                if (put is null)
                {
                    continue;
                }

                if (put.Outcome == PutOutcome.AlreadyExists)
                {
                    alreadyHeld++;
                }
                else
                {
                    copied++;
                    Log.ObjectCopied(log, entry.Key);
                }

                // Counted on both answers: AlreadyExists means the
                // destination holds these bytes too, which is the
                // question this figure asks.
                heldBytes += entry.Length;
                progress?.Report(new CopyProgress(heldBytes, owedBytes));
                holds?.Invoke(entry.Key.Value);
            }
        }

        Log.ReplicationComplete(log, name, new LogLabel("copy"), copied, alreadyHeld, deleted: 0);

        return new CopyOutcome(copied, alreadyHeld);

        // What of a phase the destination lacks and is sent. It runs ahead of
        // the answers by as many puts as are in flight, so a key already held
        // is counted and told as it is listed.
        async IAsyncEnumerable<ObjectEntry> LackedAsync(
            string phase, InStepListing? held, [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var entry in PhaseListing(source, phase, token).ConfigureAwait(false))
            {
                if (StagingOnly(entry.Key.Value) || !InPhase(entry.Key.Value, phase))
                {
                    continue;
                }

                owedBytes += entry.Length;

                if (await HoldsAsync(destination, held, entry.Key, token).ConfigureAwait(false))
                {
                    alreadyHeld++;
                    heldBytes += entry.Length;
                    progress?.Report(new CopyProgress(heldBytes, owedBytes));
                    holds?.Invoke(entry.Key.Value);
                    continue;
                }

                if (Withheld(phase, entry.Key, withholds, name, log))
                {
                    continue;
                }

                token.ThrowIfCancellationRequested();
                yield return entry;
            }
        }
    }

    /// <summary>
    /// Converges the destination to hold exactly what its policy keeps
    /// (FR-GC-010, ADR-0009 Amendment 4): pushes kept objects the destination
    /// lacks in the usual dependency phases, then deletes objects the policy
    /// dropped in <b>reverse</b> phase order — snapshots first, blobs last —
    /// so an interrupted pass never leaves a snapshot present whose closure
    /// has already gone. The destination's own reachability is never
    /// consulted; the keep decision is entirely the caller's plan.
    /// </summary>
    /// <param name="source">The set's archive.</param>
    /// <param name="destination">The replica store to converge.</param>
    /// <param name="keeps">Whether this destination's policy keeps a key. Identity and infrastructure keys must answer true.</param>
    /// <param name="cancellationToken">Stops the pass; a re-run converges from the destination's inventory.</param>
    /// <param name="destinationName">The destination's configured name, for the log alone.</param>
    /// <param name="logger">Where the pass reports itself.</param>
    /// <param name="spares">
    /// The drop half's second veto, or null when nothing is owed: a key this
    /// destination's policy drops but a sibling destination is still owed
    /// stays put, because under direct-ship (ADR-0046) the replicas are the
    /// only holders and this may be the last copy (FR-GC-009). Never
    /// consulted by the push half — a spare is held where it already is, not
    /// propagated.
    /// </param>
    /// <param name="progress">
    /// Told how much of its own keep-set the destination holds, as the pass
    /// discovers it.
    /// </param>
    /// <param name="scope">
    /// Whether to walk the catch-all phase as well as the named ones. A pass
    /// on the reconciliation cadence takes it; the ones between do not.
    /// </param>
    /// <param name="holds">
    /// Told each key the destination holds once the pass has looked at it,
    /// as <see cref="CopyAsync"/> tells it.
    /// </param>
    /// <param name="withholds">
    /// Asked of each snapshot record the destination lacks, as
    /// <see cref="CopyAsync"/> asks it; a record it names is not sent.
    /// </param>
    /// <returns>What moved and what went.</returns>
    public static async ValueTask<ConvergeOutcome> ConvergeAsync(
        IObjectStore source,
        IObjectStore destination,
        Func<string, bool> keeps,
        CancellationToken cancellationToken,
        string? destinationName = null,
        ILogger? logger = null,
        Func<string, bool>? spares = null,
        IProgress<CopyProgress>? progress = null,
        CopyScope scope = CopyScope.Reconcile,
        Action<string>? holds = null,
        Func<string, bool>? withholds = null)
    {
        var log = logger ?? NullLogger.Instance;
        var name = new LogLabel(destinationName ?? "the destination");

        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(destination);
        ThrowHelper.ThrowIfNull(keeps);

        Log.ReplicationStarting(log, name, new LogLabel("converge"));

        var copied = 0L;
        var alreadyHeld = 0L;

        // Owed is what this destination's OWN policy keeps, not what the
        // source holds: a narrow override is complete when it holds its own
        // keep-set, and measuring it against a wide sibling's would leave it
        // permanently short of a hundred per cent for doing exactly as told.
        var heldBytes = 0L;
        var owedBytes = 0L;

        // Which phases hold a key the drop half could let go: one the
        // destination holds, the source lists and the policy drops. Reading
        // the destination in step, the push half meets every such key, so a
        // phase in which it met none is not listed again.
        var drops = new bool[PhasePrefixes.Length];

        for (var index = 0; index < PhasePrefixes.Length; index++)
        {
            var phase = PhasePrefixes[index];
            if (Skip(phase, scope))
            {
                continue;
            }

            await using var held = HeldUnder(destination, phase, cancellationToken);

            await foreach (var (entry, put) in PutsAsync(
                source, destination, LackedAsync(index, held, cancellationToken), log, cancellationToken).ConfigureAwait(false))
            {
                if (put is null)
                {
                    continue;
                }

                if (put.Outcome == PutOutcome.AlreadyExists)
                {
                    alreadyHeld++;
                }
                else
                {
                    copied++;
                    Log.ObjectCopied(log, entry.Key);
                }

                heldBytes += entry.Length;
                progress?.Report(new CopyProgress(heldBytes, owedBytes));
                holds?.Invoke(entry.Key.Value);
            }
        }

        // The drop half, reverse dependency order: a snapshot object goes
        // before anything it references, so the replica is lagging-but-valid
        // at every interruption point, exactly as the push half guarantees.
        //
        // Each phase the push half found something to drop in reads the
        // destination again under its own prefix, and the source as far as
        // each key it would condemn. The source's listing bounds what may be
        // condemned: a key the destination holds that the source does not
        // list may be the only copy left, and a filter computed from the
        // source cannot vouch for it either way. Unknown is kept (ADR-0034 §6).
        // Read HERE, after the push half: an hours-long copy must not condemn
        // on the strength of a stale opening inventory (ADR-0029 Amendment 2).
        // So what the push half saw only decides which phases are read again;
        // a key that became one to drop while the pass ran is the next pass's.
        var deleted = 0L;
        var spared = 0L;
        var refused = 0L;
        var refusedBytes = 0L;
        var retained = 0L;
        var retainedBytes = 0L;
        var softDeleted = 0L;
        var softDeletedBytes = 0L;
        string? heldBackFrom = null;
        var heldBack = 0L;
        var heldBackBytes = 0L;
        for (var index = PhasePrefixes.Length - 1; index >= 0; index--)
        {
            var phase = PhasePrefixes[index];
            if (Skip(phase, scope))
            {
                continue;
            }

            // What a refused delete left in place may reach what lies in the
            // phases beneath it, so none of them is dropped this pass: the
            // replica keeps restoring every snapshot it still lists, at the
            // cost of space a later pass reclaims (ADR-0171, FR-GC-006). What
            // the pass would have dropped there is sized all the same, from
            // the listings a pass that refused nothing reads anyway. Named
            // from the first phase beneath the refusal, whether or not that
            // phase holds anything to drop.
            if (refused > 0)
            {
                heldBackFrom ??= phase;
            }

            if (!drops[index])
            {
                continue;
            }

            // The source is asked about a key only once the policy would drop
            // it, and its listing is opened only then: a phase with nothing to
            // drop reads the destination alone.
            await using var listed = new InStepListing(source, phase, cancellationToken);

            await foreach (var answer in ListingReadAhead.FetchAsync(
                DoomedAsync(phase, listed, cancellationToken),
                (present, token) => DeleteFromAsync(destination, present, token),
                ListingReadAhead.DefaultInFlight,
                release: null,
                cancellationToken).ConfigureAwait(false))
            {
                if (answer.Refusal is { } refusal)
                {
                    refused++;
                    refusedBytes += answer.HeldLength;
                    Log.ConvergeDeleteRefusedByStore(log, name, answer.Present.Key, refusal);
                    continue;
                }

                var outcome = answer.Outcome!;
                if (outcome.Outcome == DeleteOutcome.Deleted)
                {
                    deleted++;
                    if (outcome.SoftDeleted)
                    {
                        // A store that soft-deletes says nothing of how many
                        // bytes it keeps, and the object cannot be asked once
                        // it is gone, so the figure is what the listing gave.
                        softDeleted++;
                        softDeletedBytes += outcome.RetainedBytes ?? answer.Present.Length;
                    }
                    else if (outcome.RetainedBytes is { } kept)
                    {
                        retained++;
                        retainedBytes += kept;
                    }
                }
                else
                {
                    // Listed a moment ago, so a store that answers it held
                    // nothing has not shown the object gone, and it is
                    // counted with the refusals.
                    refused++;
                    refusedBytes += answer.HeldLength;
                    Log.ConvergeDeleteRefused(log, name, answer.Present.Key, outcome.Outcome);
                }
            }
        }

        if (heldBackFrom is not null)
        {
            Log.ConvergeStoppedShort(log, name, new LogLabel(heldBackFrom), refused, heldBack, heldBackBytes);
        }

        if (spared > 0)
        {
            Log.ConvergeSpared(log, name, spared);
        }

        if (softDeleted > 0)
        {
            Log.ConvergeSoftDeleted(log, name, softDeleted, softDeletedBytes);
        }

        Log.ReplicationComplete(log, name, new LogLabel("converge"), copied, alreadyHeld, deleted);

        return new ConvergeOutcome(
            copied, alreadyHeld, deleted, spared, refused, refusedBytes, retained, retainedBytes,
            softDeleted, softDeletedBytes, heldBack, heldBackBytes);

        // What of a phase the policy keeps, the destination lacks and is
        // sent, as CopyAsync reads it; a key the policy drops only marks
        // whether the destination holds one to let go.
        async IAsyncEnumerable<ObjectEntry> LackedAsync(
            int index, InStepListing? held, [EnumeratorCancellation] CancellationToken token)
        {
            var phase = PhasePrefixes[index];
            await foreach (var entry in PhaseListing(source, phase, token).ConfigureAwait(false))
            {
                if (StagingOnly(entry.Key.Value) || !InPhase(entry.Key.Value, phase))
                {
                    continue;
                }

                if (!keeps(entry.Key.Value))
                {
                    drops[index] = drops[index]
                        || await HoldsAsync(destination, held, entry.Key, token).ConfigureAwait(false);
                    continue;
                }

                owedBytes += entry.Length;

                if (await HoldsAsync(destination, held, entry.Key, token).ConfigureAwait(false))
                {
                    alreadyHeld++;
                    heldBytes += entry.Length;
                    progress?.Report(new CopyProgress(heldBytes, owedBytes));
                    holds?.Invoke(entry.Key.Value);
                    continue;
                }

                if (Withheld(phase, entry.Key, withholds, name, log))
                {
                    continue;
                }

                token.ThrowIfCancellationRequested();
                yield return entry;
            }
        }

        // What of a phase the policy releases, the source lists and the pass
        // deletes. It runs ahead of the answers by as many deletes as are in
        // flight, so a spare and a key held back are counted as they are
        // listed. A refusal among this phase's deletes holds back only the
        // phases beneath it, which are listed once every delete here is
        // answered.
        async IAsyncEnumerable<ObjectEntry> DoomedAsync(
            string phase, InStepListing listed, [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var present in PhaseListing(destination, phase, token).ConfigureAwait(false))
            {
                var key = present.Key.Value;

                // Identity never goes, whatever the filter says — a replica
                // without its descriptor is not a repository at all. And
                // nothing goes that the source does not list: a key only the
                // destination holds may be an object's last copy.
                if (!InPhase(key, phase) || key is "repository-format" || keeps(key)
                    || !await listed.ListsAsync(key).ConfigureAwait(false))
                {
                    continue;
                }

                // The spare: dropped by this destination's policy, still owed
                // to a sibling. Counted apart from the refused deletes because
                // it is a choice, not a store answering no.
                if (spares?.Invoke(key) ?? false)
                {
                    spared++;
                    continue;
                }

                if (heldBackFrom is not null)
                {
                    heldBack++;
                    heldBackBytes += present.Length;
                    continue;
                }

                token.ThrowIfCancellationRequested();
                yield return present;
            }
        }
    }

    /// <summary>
    /// What a convergence's delete of one listed object came to: the store's
    /// answer, or the refusal it threw in its place, and how many bytes the
    /// destination still holds where it did not delete.
    /// </summary>
    private readonly record struct DeleteAnswer(
        ObjectEntry Present, DeleteResult? Outcome, Exception? Refusal, long HeldLength);

    /// <summary>
    /// Deletes one listed object from <paramref name="destination"/>, one of up
    /// to eight a phase holds at once (ADR-0244 Amendment 1). A refusal is
    /// answered rather than thrown, and the length still held is read only
    /// where the object was not deleted.
    /// </summary>
    private static async Task<DeleteAnswer> DeleteFromAsync(
        IObjectStore destination, ObjectEntry present, CancellationToken cancellationToken)
    {
        DeleteResult outcome;
        try
        {
            outcome = await destination.DeleteAsync(present.Key, DeleteConditions.None, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsRefusal(exception))
        {
            return new DeleteAnswer(
                present, null, exception,
                await HeldLengthAsync(destination, present.Key.Value, cancellationToken).ConfigureAwait(false));
        }

        return outcome.Outcome == DeleteOutcome.Deleted
            ? new DeleteAnswer(present, outcome, null, 0)
            : new DeleteAnswer(
                present, outcome, null,
                await HeldLengthAsync(destination, present.Key.Value, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// How long an object a destination refused to delete is, by its own
    /// answer, or nothing where it will not say: a store that refuses a
    /// delete still answers a read, and the figure is what the refusal holds.
    /// </summary>
    private static async ValueTask<long> HeldLengthAsync(
        IObjectStore destination, string key, CancellationToken cancellationToken)
    {
        try
        {
            return (await destination.GetMetadataAsync(ObjectKey.Parse(key), cancellationToken).ConfigureAwait(false))
                .Metadata?.Length ?? 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Whether a delete failed because the destination answered no, rather
    /// than because it could not be reached (ADR-0171). A refusal is the
    /// store's standing answer, a write-once policy or a credential without
    /// the right, and failing the sync for it would fail every sync after.
    /// A store that is busy or unreachable fails the pass, which is tried again.
    /// </summary>
    private static bool IsRefusal(Exception exception) =>
        exception is UnauthorizedAccessException
        || (exception is IOException && exception is not StoreUnavailableException);

    /// <summary>
    /// Puts each entry <paramref name="lacked"/> yields and hands back each
    /// answer in listing order (ADR-0244). Up to eight puts are held at once,
    /// within the largest blob's length of listed bytes, and one listed larger
    /// is sent with nothing beside it. The enumeration ends only once every put
    /// is answered, so a phase is all answered before the next is sent, and a
    /// pass that stops leaves no put running.
    /// </summary>
    private static IAsyncEnumerable<(ObjectEntry Entry, PutResult? Put)> PutsAsync(
        IObjectStore source,
        IObjectStore destination,
        IAsyncEnumerable<ObjectEntry> lacked,
        ILogger log,
        CancellationToken cancellationToken) =>
        ListingReadAhead.FetchAsync(
            lacked,
            async (entry, token) =>
                (entry, await PutFromAsync(source, destination, entry.Key, log, token).ConfigureAwait(false)),
            ListingReadAhead.DefaultInFlight,
            Domain.FormatLimits.MaxBlobSize,
            release: null,
            cancellationToken);

    /// <summary>
    /// Copies one listed object, or answers null for a delta the source
    /// retired after listing it.
    /// </summary>
    /// <remarks>
    /// A delta is deleted only once a checkpoint carrying it is durable at the
    /// same store (07 §7), and the checkpoint phase lists after the delta
    /// phase, so the carrier is copied in its own phase. Any other object that
    /// is gone when read is a store losing what it listed, and fails the pass.
    /// </remarks>
    private static async ValueTask<PutResult?> PutFromAsync(
        IObjectStore source, IObjectStore destination, ObjectKey key, ILogger log, CancellationToken cancellationToken)
    {
        try
        {
            return await destination.PutAsync(
                key,
                async token =>
                {
                    var read = await source.OpenReadAsync(key, range: null, token).ConfigureAwait(false);
                    if (read.Outcome == OpenReadOutcome.Found && read.Content is not null)
                    {
                        return read.Content;
                    }

                    throw key.Value.StartsWith(RetiredDeltaException.Prefix, StringComparison.Ordinal)
                        ? new RetiredDeltaException()
                        : new IOException(Strings.FormatStoreToStoreCopier_ListedButUnreadable(key.Value));
                },
                PutConditions.None,
                cancellationToken).ConfigureAwait(false);
        }
        catch (RetiredDeltaException)
        {
            Log.RetiredDeltaSkipped(log, key);
            return null;
        }
    }

    // Thrown out of a put's content factory, so the store abandons the put
    // and nothing is written under the key.
    private sealed class RetiredDeltaException : Exception
    {
        public const string Prefix = "index/delta/";
    }

    /// <summary>
    /// Whether the caller holds back a snapshot record the destination lacks:
    /// one whose closure did not all arrive, which the record would otherwise
    /// claim it holds (ADR-0198 Amendment 3). Asked of records alone, so the
    /// blobs and the index a later pass completes the destination from are
    /// never held back.
    /// </summary>
    private static bool Withheld(
        string phase, ObjectKey key, Func<string, bool>? withholds, LogLabel destination, ILogger log)
    {
        if (withholds is null || phase != SnapshotsPhase || !withholds(key.Value))
        {
            return false;
        }

        Log.RecordWithheld(log, key, destination);
        return true;
    }

    /// <summary>The listing prefix a named phase walks under.</summary>
    /// <param name="phase">The phase prefix.</param>
    private static ObjectPrefix PrefixFor(string phase) => ObjectPrefix.Parse(phase);

    /// <summary>
    /// A store's listing of one phase: under its prefix for a named phase, and
    /// for the catch-all every key no named phase claims.
    /// </summary>
    /// <param name="store">The store listed.</param>
    /// <param name="phase">The phase prefix, empty for the catch-all.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    private static IAsyncEnumerable<ObjectEntry> PhaseListing(
        IObjectStore store, string phase, CancellationToken cancellationToken) =>
        phase.Length == 0
            ? UnclaimedAsync(store, cancellationToken)
            : store.ListAsync(PrefixFor(phase), ListOptions.Default, cancellationToken);

    /// <summary>
    /// A character above every one the key grammar admits, so a prefix and it
    /// sort after every key under the prefix and before every other key after
    /// it.
    /// </summary>
    private const char AboveEveryKeyCharacter = '~';

    /// <summary>
    /// Every key no named phase or staging prefix claims, in key order: the
    /// catch-all's listing, read by resuming past each claimed range rather
    /// than through it.
    /// </summary>
    /// <remarks>
    /// "Every key no named phase claims" is no prefix, so the catch-all lists
    /// the whole namespace; but a listing resumes at the first key after any
    /// point it is given (ADR-0012 Amendment 11). So a claimed range costs the
    /// sweep the one entry that shows it has begun, and none of the rest. A
    /// store that lists from the start whatever it is asked to resume after
    /// costs a reading of each key again, and the sweep still ends: each
    /// resumption is further on than the last.
    /// </remarks>
    /// <param name="store">The store listed.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    private static async IAsyncEnumerable<ObjectEntry> UnclaimedAsync(
        IObjectStore store, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? after = null;
        while (true)
        {
            string? past = null;
            var options = after is null ? ListOptions.Default : new ListOptions { ResumeAfter = after };
            await foreach (var entry in store.ListAsync(ObjectPrefix.All, options, cancellationToken).ConfigureAwait(false))
            {
                var key = entry.Key.Value;
                if (after is not null && string.CompareOrdinal(key, after) <= 0)
                {
                    continue;
                }

                if (ClaimedThrough(key) is { } end)
                {
                    past = end;
                    break;
                }

                yield return entry;
            }

            if (past is null)
            {
                yield break;
            }

            after = past;
        }
    }

    /// <summary>
    /// Where the range of keys that claims a key ends, as a point to resume
    /// after, or null where no named phase or staging prefix claims it.
    /// </summary>
    /// <param name="key">A key the catch-all's listing met.</param>
    private static string? ClaimedThrough(string key)
    {
        foreach (var prefixes in (ReadOnlySpan<string[]>)[PhasePrefixes, StagingOnlyPrefixes])
        {
            foreach (var prefix in prefixes)
            {
                if (Matches(key, prefix))
                {
                    return prefix.EndsWith('/') ? prefix + AboveEveryKeyCharacter : key;
                }
            }
        }

        return null;
    }

    /// <summary>Whether this phase is left out under this scope.</summary>
    /// <param name="phase">The phase prefix.</param>
    /// <param name="scope">What the caller asked for.</param>
    private static bool Skip(string phase, CopyScope scope) =>
        phase.Length == 0 && scope == CopyScope.Incremental;

    /// <summary>
    /// What the destination holds under one phase, read in step with the
    /// source's listing of it, or null for the catch-all phase, whose
    /// membership is answered one candidate at a time.
    /// </summary>
    /// <remarks>
    /// Neither side's keys are gathered: at scale M one phase's are nearly
    /// the archive's (ADR-0056 Amendment 2), so a pass that held a phase
    /// would hold the archive. The catch-all phase is excluded: the objects it
    /// finds are, by construction, ones no phase expects, so there are
    /// normally none to ask about, and its listing costs a request for each
    /// named range.
    /// </remarks>
    /// <param name="destination">The store being filled.</param>
    /// <param name="phase">The phase prefix.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    private static InStepListing? HeldUnder(
        IObjectStore destination, string phase, CancellationToken cancellationToken) =>
        phase.Length == 0 ? null : new InStepListing(destination, phase, cancellationToken);

    /// <summary>
    /// Whether the destination already holds a key: from the phase's listing
    /// where there is one, and by asking about that object alone where there
    /// is not.
    /// </summary>
    /// <param name="destination">The store being filled.</param>
    /// <param name="held">The phase's listing, or null for the catch-all phase.</param>
    /// <param name="key">The object in question.</param>
    /// <param name="cancellationToken">Stops the probe.</param>
    private static async ValueTask<bool> HoldsAsync(
        IObjectStore destination, InStepListing? held, ObjectKey key, CancellationToken cancellationToken) =>
        held is not null
            ? await held.ListsAsync(key.Value).ConfigureAwait(false)
            : (await destination.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false)).Found;

    private static bool StagingOnly(string key) =>
        StagingOnlyPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

    private static bool InPhase(string key, string phase) => phase switch
    {
        // The catch-all: anything no named phase claims.
        "" => !PhasePrefixes.Any(prefix => prefix.Length > 0 && Matches(key, prefix)),
        _ => Matches(key, phase),
    };

    private static bool Matches(string key, string prefix) =>
        prefix.EndsWith('/') ? key.StartsWith(prefix, StringComparison.Ordinal)
        : string.Equals(key, prefix, StringComparison.Ordinal);

    /// <summary>
    /// One store's listing under a phase, read only as far as the keys asked
    /// of it reach, and opened on the first.
    /// </summary>
    /// <remarks>
    /// Every store lists in ordinal key order (IObjectStore.ListAsync, held
    /// for each provider by the shared contract suite), and the keys asked
    /// come from the other store's listing in the same order. So one pass
    /// over each answers them all, and nothing of either is kept but the key
    /// the listing stands at. A key asked out of order is answered as not
    /// listed. That costs a put of an object the destination already holds,
    /// or keeps an object the drop half could have let go, and never deletes
    /// one the source does not list.
    /// </remarks>
    /// <param name="store">The store whose listing is read.</param>
    /// <param name="phase">The phase prefix the listing is opened under.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    private sealed class InStepListing(IObjectStore store, string phase, CancellationToken cancellationToken)
        : IAsyncDisposable
    {
        private IAsyncEnumerator<ObjectEntry>? _entries;
        private string? _at;
        private bool _ended;

        /// <summary>Whether the listing holds a key, reading on to it if it has not reached it yet.</summary>
        /// <param name="key">The key, no lower than any asked before it.</param>
        public async ValueTask<bool> ListsAsync(string key)
        {
            _entries ??= PhaseListing(store, phase, cancellationToken).GetAsyncEnumerator(cancellationToken);

            // A listing not yet begun stands below every key: CompareOrdinal
            // orders null first.
            while (!_ended && string.CompareOrdinal(_at, key) < 0)
            {
                if (await _entries.MoveNextAsync().ConfigureAwait(false))
                {
                    _at = _entries.Current.Key.Value;
                }
                else
                {
                    _ended = true;
                }
            }

            return string.Equals(_at, key, StringComparison.Ordinal);
        }

        public ValueTask DisposeAsync() => _entries?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
