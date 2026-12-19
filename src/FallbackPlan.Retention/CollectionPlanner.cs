using System.Globalization;
using Bodu;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Retention.Resources;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>One blob the plan would delete whole.</summary>
/// <param name="StoreKey">The blob's store key.</param>
/// <param name="BlobId">Its writer-allocated identity — what a tombstone names (spec 11 §3).</param>
/// <param name="Records">How many records it holds — all unreachable, or it would not be here.</param>
/// <param name="Reason">
/// Why, in specification 11 §3's closed vocabulary. The reason is inside the
/// tombstone's signed bytes, so it is an attested claim about why data was
/// destroyed rather than a comment — which is why it is derived here, where
/// the two ways a record can be dead are already distinguished, instead of
/// being a constant the sweep supplies.
/// </param>
public sealed record DeletableBlob(
    ObjectKey StoreKey, BlobId BlobId, long Records, TombstoneReason Reason);

/// <summary>
/// What one collection pass would do — produced before anything is done,
/// because the dry-run report is mandatory (FR-GC-005). The pass itself
/// deletes: a blob with a live minority stays whole and is reported as the
/// compaction backlog, and a blob compaction has already drained is garbage
/// here like any other, because every record it holds now resolves
/// elsewhere (ADR-0067).
/// </summary>
/// <param name="ProtectedSnapshots">The snapshots treated as protected, with the planner's reasons.</param>
/// <param name="ExpiredSnapshotKeys">The standalone snapshot objects the pass would remove.</param>
/// <param name="DeletableBlobs">Blobs holding nothing reachable <em>here</em> and nothing intent-covered — including one compaction drained, whose records the index now resolves into another blob.</param>
/// <param name="PartlyLiveBlobs">Blobs kept whole for a live minority — the compaction backlog, named rather than counted so a pass can act on it (ADR-0067).</param>
/// <param name="Vetoes">
/// Conditions that force this pass to delete nothing at all: an undecodable
/// snapshot, an unwalkable manifest, a blob the reader had to skip. Damage
/// means the object graph cannot be trusted to say what is garbage.
/// </param>
public sealed record CollectionPlan(
    IReadOnlyList<SnapshotKeep> ProtectedSnapshots,
    IReadOnlyList<ObjectKey> ExpiredSnapshotKeys,
    IReadOnlyList<DeletableBlob> DeletableBlobs,
    IReadOnlyList<CompactableBlob> PartlyLiveBlobs,
    IReadOnlyList<string> Vetoes)
{
    /// <summary>Whether the pass may delete anything at all.</summary>
    public bool Deletable => Vetoes.Count == 0;
}

/// <summary>
/// Steps 1–5 of the collection algorithm (architecture 07 §3): mark from the
/// protected snapshots, add every blob an unretired write intent covers
/// (step 4 — ADR-0009's reason to exist), and plan the difference, counting
/// a record as living in a blob only while the index still sends readers
/// there. Anything doubtful vetoes the whole pass rather than narrowing
/// it: a collector that guesses is the failure mode this design was built
/// against.
/// </summary>
public static class CollectionPlanner
{
    /// <summary>Builds the plan.</summary>
    /// <param name="survey">The store's snapshots (the set's archive is the only place this runs — ADR-0009 Amendment 4).</param>
    /// <param name="selection">The policy's verdict over those snapshots.</param>
    /// <param name="gate">The replication gate's verdict over the expire-set (FR-GC-009).</param>
    /// <param name="reader">The footer-truth reader, blobs loaded.</param>
    /// <param name="reachable">The mark set from <see cref="StagingMark.MarkAsync"/>.</param>
    /// <param name="unwalkable">Objects the mark could not read — each one a veto.</param>
    /// <param name="intents">The journal's live-intent survey — step 4's input.</param>
    /// <param name="listingConsistency">
    /// What the store promises about listing freshness
    /// ([ADR-0012](../../docs/adr/0012-storage-provider-contract.md)).
    /// Anything but <see cref="ListingConsistency.Strong"/> vetoes the pass,
    /// because every condemnation here rests on absence.
    /// </param>
    /// <param name="resolveLocation">
    /// Where the index says an object now lives, or null when it has no
    /// opinion. Supplying it is what lets a pass condemn a blob compaction
    /// drained: a record whose bytes are still here but whose <b>location</b>
    /// is another blob is dead here, and a blob every one of whose records is
    /// dead here is garbage like any other (07 §3, ADR-0067). Omit it and the
    /// planner behaves as it did before compaction existed — conservatively,
    /// since a drained blob then simply stays.
    /// </param>
    /// <returns>The plan, never yet an action.</returns>
    public static CollectionPlan Plan(
        SnapshotSurvey survey,
        RetentionSelection selection,
        GateResult gate,
        RepositoryReader reader,
        HashSet<ObjectId> reachable,
        IReadOnlyList<string> unwalkable,
        IntentSurvey intents,
        ListingConsistency listingConsistency,
        Func<ObjectId, BlobId?>? resolveLocation = null)
    {
        ThrowHelper.ThrowIfNull(survey);
        ThrowHelper.ThrowIfNull(selection);
        ThrowHelper.ThrowIfNull(gate);
        ThrowHelper.ThrowIfNull(reader);
        ThrowHelper.ThrowIfNull(reachable);
        ThrowHelper.ThrowIfNull(unwalkable);
        ThrowHelper.ThrowIfNull(intents);

        var vetoes = Vetoes(listingConsistency, survey.Undecodable, unwalkable, reader.SkippedBlobs);

        // Only snapshots BOTH expired by policy AND released by the gate go;
        // a held snapshot's whole closure was already marked reachable by the
        // caller walking keep ∪ held.
        var expirable = gate.Expirable.Select(fact => fact.SnapshotId).ToHashSet(StringComparer.Ordinal);
        var expiredKeys = survey.Snapshots
            .Where(snapshot => expirable.Contains(snapshot.Fact.SnapshotId))
            .Select(snapshot => snapshot.StoreKey)
            .ToList();

        // A supersession may only condemn a record here if the blob the index
        // sends readers to is one this reader actually opened. Trusting an
        // entry that names a blob nobody holds would delete the last copy of
        // a record on the strength of a pointer into nothing — ADR-0025 exit
        // criterion 12, inverted and fatal.
        var present = reader.Blobs.Select(blob => blob.BlobId).ToHashSet();

        var deletable = new List<DeletableBlob>();
        var partlyLive = new List<CompactableBlob>();
        foreach (var (storeKey, blobId, records) in reader.Blobs)
        {
            // Step 4: an unretired intent's coverage is reachability, no
            // exceptions, no heuristics (FR-GC-003). A blob a live intent
            // covers is never a compaction candidate either — another writer
            // may still be appending to it (ADR-0008).
            if (intents.IsCovered(blobId))
            {
                continue;
            }

            var live = records.Where(record => LivesHere(record, blobId)).ToList();
            if (live.Count == records.Count)
            {
                continue;
            }

            if (live.Count > 0)
            {
                // Stored lengths, summed: what a rewrite would carry and what
                // it would leave behind. The footer and the per-record framing
                // go with the old blob either way, so they are not counted on
                // either side of the trade.
                var liveBytes = live.Sum(record => (long)record.StoredLength);
                var allBytes = records.Sum(record => (long)record.StoredLength);
                partlyLive.Add(new CompactableBlob(
                    storeKey, blobId, live, liveBytes, allBytes - liveBytes, records.Count - live.Count));
                continue;
            }

            // Reason 3 rather than reason 1 when the index moved these records
            // somewhere that still exists: the blob was drained by a rewrite,
            // which is what "compacted" names (ADR-0067). One relocated record
            // is enough — a compactor carries the live records and leaves the
            // rest, so whatever it did not carry was already unreachable.
            deletable.Add(new DeletableBlob(
                storeKey,
                blobId,
                records.Count,
                records.Any(record => Relocated(record, blobId))
                    ? TombstoneReason.Compacted
                    : TombstoneReason.Unreferenced));
        }

        return new CollectionPlan(
            selection.Keep,
            expiredKeys,
            deletable,
            partlyLive,
            vetoes);

        bool LivesHere(RecordTableEntry record, BlobId blobId) =>
            reachable.Contains(record.ObjectId) && !Relocated(record, blobId);

        // The second of the two ways a record here can be dead, and the one
        // that names a rewrite: it is still reached by a protected snapshot,
        // but the index resolves it into a DIFFERENT blob that is PRESENT.
        // The presence check is load-bearing — a supersession into a blob
        // nobody holds must condemn nothing (ADR-0025 exit criterion 12,
        // inverted and fatal), and it must not relabel anything either.
        bool Relocated(RecordTableEntry record, BlobId blobId) =>
            reachable.Contains(record.ObjectId)
            && resolveLocation?.Invoke(record.ObjectId) is { } winner
            && !winner.Equals(blobId)
            && present.Contains(winner);
    }

    /// <summary>
    /// The conditions that force a pass to delete nothing at all, each one
    /// line of the report and of the log.
    /// </summary>
    /// <param name="listingConsistency">What the store promises about listing freshness.</param>
    /// <param name="undecodable">Snapshot objects that would not parse or authenticate.</param>
    /// <param name="unwalkable">Objects the mark could not read.</param>
    /// <param name="skipped">Blobs the reader had to skip.</param>
    /// <returns>The vetoes, none when the pass may delete.</returns>
    public static IReadOnlyList<string> Vetoes(
        ListingConsistency listingConsistency,
        IReadOnlyList<string> undecodable,
        IReadOnlyList<string> unwalkable,
        IReadOnlyList<SkippedBlob> skipped)
    {
        ThrowHelper.ThrowIfNull(undecodable);
        ThrowHelper.ThrowIfNull(unwalkable);
        ThrowHelper.ThrowIfNull(skipped);

        var vetoes = new List<string>();

        // Every condemnation rests on absence: a blob is garbage because
        // nothing reachable names it, and what is reachable is what the
        // survey could enumerate. A store whose listings may lag cannot
        // distinguish "there is no such snapshot" from "I cannot see it yet",
        // so absence is not a fact there and a pass has no authority to act
        // on it (architecture 05 §1; ADR-0012). The plan is still built and
        // still reported — the dry run is worth having, because it says what
        // a strongly-consistent store would have collected — and nothing may
        // be deleted from it.
        if (listingConsistency != ListingConsistency.Strong)
        {
            vetoes.Add(listingConsistency == ListingConsistency.Eventual
                ? Strings.CollectionPlanner_ListingEventual
                : Strings.CollectionPlanner_ListingUnstated);
        }

        foreach (var name in undecodable)
        {
            vetoes.Add(Strings.FormatCollectionPlanner_SnapshotUndecodable(name));
        }

        foreach (var failure in unwalkable)
        {
            vetoes.Add(Strings.FormatCollectionPlanner_ClosureUnwalkable(failure));
        }

        foreach (var blob in skipped)
        {
            vetoes.Add(Strings.FormatCollectionPlanner_BlobUnopened(blob.Key, blob.Reason));
        }

        return vetoes;
    }

    /// <summary>The dry-run report, in the order a human reads it (FR-GC-005).</summary>
    /// <param name="plan">The plan to describe.</param>
    /// <param name="held">The gate's held snapshots, laggards named.</param>
    /// <returns>Report lines.</returns>
    public static IReadOnlyList<string> Describe(CollectionPlan plan, IReadOnlyList<HeldSnapshot> held)
    {
        ThrowHelper.ThrowIfNull(plan);
        ThrowHelper.ThrowIfNull(held);

        var lines = new List<string>
        {
            Strings.FormatCollectionPlanner_Protected(Count(plan.ProtectedSnapshots.Count)),
        };

        foreach (var keep in plan.ProtectedSnapshots)
        {
            lines.Add(SubLine + Strings.FormatCollectionPlanner_Keep(Short(keep.Snapshot), string.Join(", ", keep.Reasons)));
        }

        foreach (var holding in held)
        {
            var awaiting = string.Join(", ", holding.AwaitingDestinations);
            lines.Add(SubLine + (holding.DeletionPending
                ? Strings.FormatCollectionPlanner_HeldForDeletion(Short(holding.Snapshot), awaiting)
                : holding.DeferralExceeded
                    ? Strings.FormatCollectionPlanner_HeldPastDeferral(Short(holding.Snapshot), awaiting)
                    : Strings.FormatCollectionPlanner_HeldAwaiting(Short(holding.Snapshot), awaiting)));
        }

        lines.Add(Strings.FormatCollectionPlanner_WouldDelete(
            Count(plan.ExpiredSnapshotKeys.Count), Count(plan.DeletableBlobs.Count)));
        lines.Add(Strings.FormatCollectionPlanner_KeptWhole(
            Count(plan.PartlyLiveBlobs.Count),
            plan.PartlyLiveBlobs.Sum(blob => blob.DeadBytes).ToString("N0", CultureInfo.InvariantCulture)));

        foreach (var veto in plan.Vetoes)
        {
            lines.Add(Strings.FormatCollectionPlanner_NoDeletion(veto));
        }

        return lines;
    }

    // A sub-line's indent is the report's layout, not its words, so it stays
    // out of the resource a translation replaces.
    private const string SubLine = "  ";

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    private static string Short(SnapshotFact snapshot) => snapshot.SnapshotId[..12];
}
