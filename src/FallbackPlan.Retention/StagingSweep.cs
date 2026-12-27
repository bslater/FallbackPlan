using System.Globalization;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Retention.Resources;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>What one sweep pass did — and, as loudly, what it refused.</summary>
/// <param name="Deleted">Objects removed after the full 11 §3.2 gate.</param>
/// <param name="NotYetEligible">Tombstones whose grace generation has not arrived.</param>
/// <param name="TombstonesCleared">Tombstones removed once their object was gone and the generation past their eligibility.</param>
/// <param name="Findings">
/// Security, damage and deferral findings: a signature that failed, a
/// tombstone for an object revalidation still reaches, a store that would not
/// release a file. Each one names why nothing was deleted.
/// </param>
/// <remarks>
/// The counters count what the store confirmed. A delete that threw, that
/// reported nothing to delete, or that was refused increments none of them and
/// leaves a finding instead — a report claiming reclaimed space is worth
/// nothing if a failed delete can produce one.
/// </remarks>
public sealed record SweepOutcome(
    int Deleted, int NotYetEligible, int TombstonesCleared, IReadOnlyList<string> Findings)
{
    /// <summary>
    /// The snapshots this pass deleted, as the survey knew them, so a caller
    /// can forget each from what it caches (FR-GC-006, FR-GC-013). One whose
    /// delete did not happen is not among them: it is still there.
    /// </summary>
    public IReadOnlyList<SnapshotFact> DeletedSnapshots { get; init; } = [];

    /// <summary>
    /// The blobs this pass deleted, so a caller can stop counting what was in
    /// them (ADR-0232 §5). One whose delete did not happen is not among them.
    /// </summary>
    public IReadOnlyList<BlobId> DeletedBlobs { get; init; } = [];

    /// <summary>
    /// Blobs whose grace had run and which this pass left in place: beside a
    /// publication in flight, or for a snapshot whose delete did not happen
    /// (ADR-0009 Amendment 8). Their tombstones stand for the next pass.
    /// </summary>
    public int HeldBlobs { get; init; }

    /// <summary>
    /// The blobs among <see cref="HeldBlobs"/> held for a snapshot whose
    /// delete did not happen and which reaches them, or for every such
    /// snapshot where one will not walk (ADR-0009 Amendment 8). They go once
    /// that snapshot does.
    /// </summary>
    public int HeldForStanding { get; init; }

    /// <summary>
    /// How many bytes <see cref="HeldForStanding"/> holds, as the store sized
    /// each when the pass looked for it (ADR-0171 Amendment 6): the space a
    /// refused snapshot keeps beneath it, beside what
    /// <see cref="DeferredBytes"/> says the refusal itself keeps.
    /// </summary>
    public long HeldForStandingBytes { get; init; }

    /// <summary>
    /// Snapshots and blobs this pass tried to delete and the store would not,
    /// so they stand (the prior-art review's T-12): a write-once policy, a
    /// permission, a sharing violation. Their tombstones stand for the next
    /// pass.
    /// </summary>
    public int Deferred { get; init; }

    /// <summary>
    /// How many bytes <see cref="Deferred"/> holds, as the store sized each
    /// once it had refused: the space this pass could not reclaim. The blobs
    /// held behind a standing snapshot are not in it; they are
    /// <see cref="HeldForStandingBytes"/>.
    /// </summary>
    public long DeferredBytes { get; init; }
}

/// <summary>
/// The destructive half (architecture 07 §3 steps 10–13, deletion-only):
/// tombstone what the plan condemned, wait out the grace in generations,
/// revalidate against a world read after the generation check, and only then
/// delete — in that order, resumable at every step, with the first
/// production caller of <see cref="IObjectStore.DeleteAsync"/> at the end
/// (FR-GC-006, ADR-0012).
/// </summary>
public static class StagingSweep
{
    /// <summary>
    /// Writes one signed tombstone per condemned object (spec 11 §3). The
    /// grace is the next generation: a delete may proceed only after the
    /// repository has visibly advanced past the decision, which no clock can
    /// fake. Idempotent — a tombstone already present is a resume, not a
    /// conflict.
    /// </summary>
    /// <param name="store">The set's archive's store.</param>
    /// <param name="repository">The opened archive.</param>
    /// <param name="writerId">This device's writer identity.</param>
    /// <param name="plan">The pass's plan — must carry no veto.</param>
    /// <param name="survey">The survey the plan was built from, for snapshot identities.</param>
    /// <param name="currentPublicationSequence">
    /// The writer's highest journal sequence in the store now. A per-set
    /// archive is single-writer (ADR-0034), so this is the one
    /// per-publication monotonic every participant sees — the grace counts
    /// in it: the delete becomes eligible only after the writer has
    /// visibly published past the decision (spec 11 §3.1's posture,
    /// realised in the sequence space until multi-writer archives exist).
    /// </param>
    /// <param name="nowUnixMilliseconds">Informational stamp only (11 §3.1).</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <param name="reclaim">
    /// The run's authority to author deletions (ADR-0055 §6). A repository
    /// declaring <c>reclaim-authority</c> cannot derive it and will throw
    /// without one, which is the intended refusal: a service that cannot be
    /// granted the authority must not quietly fall back to the key it
    /// publishes with. Null only for a repository written before the feature,
    /// whose tombstones still sign under the signing key.
    /// </param>
    /// <param name="holdBlobs">
    /// Whether a publication is in flight beside this pass (ADR-0009
    /// Amendment 8). It may have built on a blob the plan condemns, and its
    /// snapshot is not one the plan could see, so no blob is tombstoned; the
    /// snapshots still are.
    /// </param>
    /// <returns>Tombstones written (or already present).</returns>
    public static async ValueTask<int> TombstoneAsync(
        IObjectStore store,
        OpenedRepository repository,
        WriterId writerId,
        CollectionPlan plan,
        SnapshotSurvey survey,
        ulong currentPublicationSequence,
        ulong nowUnixMilliseconds,
        CancellationToken cancellationToken,
        ReclaimAuthority? reclaim = null,
        bool holdBlobs = false)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(plan);
        ThrowHelper.ThrowIfNull(survey);

        if (!plan.Deletable)
        {
            // A vetoed plan tombstones nothing: the vetoes say the object
            // graph cannot be trusted to name garbage.
            throw new InvalidOperationException(Strings.StagingSweep_VetoedPlanAuthorisesNothing);
        }

        var eligible = currentPublicationSequence + 1;
        var written = 0;

        // Snapshots before the blobs they reach. A pass that stops between the
        // two leaves a snapshot condemned and its blobs not yet, which the next
        // pass finishes. The other way round, the next pass would tombstone the
        // snapshot a generation later than its blobs, and the blobs' grace
        // would run while the snapshot was still listed.
        var expiredKeys = plan.ExpiredSnapshotKeys.ToHashSet();
        foreach (var snapshot in survey.Snapshots.Where(candidate => expiredKeys.Contains(candidate.StoreKey)))
        {
            var tombstone = new Tombstone(
                (byte)ObjectType.SnapshotManifest, snapshot.ManifestObjectId.ToArray(),
                TombstoneReason.Unreferenced, writerId.ToArray(), nowUnixMilliseconds, eligible);
            written += await WriteAsync(store, repository, writerId, tombstone, reclaim, cancellationToken)
                .ConfigureAwait(false);
        }

        if (holdBlobs)
        {
            return written;
        }

        foreach (var blob in plan.DeletableBlobs)
        {
            var tombstone = new Tombstone(
                Tombstone.BlobTypeCode, blob.BlobId.ToArray(), blob.Reason,
                writerId.ToArray(), nowUnixMilliseconds, eligible);
            written += await WriteAsync(store, repository, writerId, tombstone, reclaim, cancellationToken)
                .ConfigureAwait(false);
        }

        return written;
    }

    /// <summary>
    /// The delete gate, run per tombstone (spec 11 §3.2): the signature
    /// verifies, the generation has arrived, and the object is revalidated as
    /// still condemned against the fresh plan the caller computed <b>after</b>
    /// this pass began. Deletes in bounded order; every refusal is a finding,
    /// including one the store itself raises — a refusal never stops the walk,
    /// because abandoning it would abandon everything sorting after it too.
    /// </summary>
    /// <remarks>
    /// Snapshots go before blobs, and a snapshot whose delete was refused
    /// holds back the blobs it reaches (ADR-0009 Amendment 8). It is still
    /// listed, so it must still restore until its own delete succeeds; the
    /// blobs it alone reached go on the pass after it does. Tombstones are
    /// opened and judged, and their snapshots deleted, eight at a time; then
    /// the blobs, eight at a time. What each finds is told in the order its
    /// tombstone was listed ([ADR-0247](../../docs/adr/0247-a-sweep-deletes-eight-condemned-blobs-at-a-time.md)
    /// and its Amendment 2).
    /// </remarks>
    /// <param name="store">The set's archive's store.</param>
    /// <param name="repository">The opened archive.</param>
    /// <param name="freshPlan">A plan recomputed now — the revalidation world.</param>
    /// <param name="freshSurvey">The survey that fresh plan was built from.</param>
    /// <param name="currentPublicationSequence">The writer's highest journal sequence now — the grace clock.</param>
    /// <param name="cancellationToken">Cancels the sweep.</param>
    /// <param name="reclaim">
    /// The run's authority to author deletions (ADR-0055 §6). A repository
    /// declaring <c>reclaim-authority</c> cannot derive it and will throw
    /// without one, which is the intended refusal: a service that cannot be
    /// granted the authority must not quietly fall back to the key it
    /// publishes with. Null only for a repository written before the feature,
    /// whose tombstones still sign under the signing key.
    /// </param>
    /// <param name="requestsOnly">
    /// Whether the fresh plan was made to carry out a person's deletion and
    /// nothing else (FR-GC-013): every snapshot kept but the requested ones.
    /// A tombstone such a plan does not condemn is left for the next ordinary
    /// pass to revalidate under the set's own policy, rather than reported as
    /// damage the narrower plan cannot judge.
    /// </param>
    /// <param name="reader">
    /// The fresh plan's reader, blobs loaded: how the sweep tells which blobs a
    /// snapshot whose delete was refused still reaches. Without one, every
    /// blob waits for such a snapshot.
    /// </param>
    /// <param name="holdBlobs">
    /// Whether a publication is in flight beside this pass (ADR-0009
    /// Amendment 8): no blob is deleted, whatever its grace says.
    /// </param>
    /// <returns>What was deleted, deferred, cleared and found.</returns>
    public static async ValueTask<SweepOutcome> SweepAsync(
        IObjectStore store,
        OpenedRepository repository,
        CollectionPlan freshPlan,
        SnapshotSurvey freshSurvey,
        ulong currentPublicationSequence,
        CancellationToken cancellationToken,
        ReclaimAuthority? reclaim = null,
        bool requestsOnly = false,
        RepositoryReader? reader = null,
        bool holdBlobs = false)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(freshPlan);
        ThrowHelper.ThrowIfNull(freshSurvey);

        var deriver = new StoreBlobKeyDeriver(repository.Credential.KeyIdKey.ToArray());

        var condemnedBlobs = freshPlan.DeletableBlobs.Select(blob => blob.BlobId).ToHashSet();
        var condemnedSnapshots = freshPlan.ExpiredSnapshotKeys.ToHashSet();
        var snapshotsByObjectId = freshSurvey.Snapshots.ToDictionary(
            snapshot => snapshot.ManifestObjectId, snapshot => snapshot);

        var deleted = 0;
        var notYet = 0;
        var cleared = 0;
        var findings = new List<string>();
        var deferrals = new Deferrals();
        var deletedSnapshots = new List<SnapshotFact>();
        var deletedBlobs = new List<BlobId>();

        // Blob tombstones wait until every snapshot has been tried, so the
        // blobs a refused snapshot still reaches are known before any goes.
        // Each tombstone is opened, judged and acted on in a judgement of its
        // own, up to eight at once, and what each found is taken here in the
        // order the tombstones are listed; the blob half starts only once
        // every judgement has answered.
        var blobTombstones = new List<(ObjectKey Key, DecodedTombstone Tombstone)>();
        var standing = new List<SurveyedSnapshot>();
        var judgement = new TombstoneJudgement(
            store,
            repository,
            reclaim,
            currentPublicationSequence,
            snapshotsByObjectId,
            freshPlan.Deletable ? condemnedSnapshots : null,
            requestsOnly);

        await foreach (var swept in ListingReadAhead.FetchAsync(
            store.ListAsync(ObjectPrefix.Parse("tombstones/"), ListOptions.Default, cancellationToken),
            (entry, token) => SweepTombstoneAsync(judgement, entry.Key, token),
            ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight,
            release: null,
            cancellationToken).ConfigureAwait(false))
        {
            findings.AddRange(swept.Findings);
            deferrals.Add(swept.Deferrals);
            switch (swept.Verdict)
            {
                case TombstoneVerdict.NotYet:
                    notYet++;
                    break;

                case TombstoneVerdict.OfABlob:
                    blobTombstones.Add((swept.Key, swept.Tombstone!));
                    break;

                case TombstoneVerdict.TombstoneCleared:
                    cleared++;
                    break;

                case TombstoneVerdict.SnapshotDeleted:
                    deleted++;
                    deletedSnapshots.Add(swept.Snapshot!.Fact);
                    break;

                case TombstoneVerdict.SnapshotStands:
                    standing.Add(swept.Snapshot!);
                    break;
            }
        }

        var held = 0;
        var heldForStanding = 0;
        var heldForStandingBytes = 0L;
        if (holdBlobs)
        {
            held = blobTombstones.Count;
        }
        else
        {
            // Each blob's keys are derived here, in listing order, so the
            // deriver is never asked from two judgements at once.
            var judged = blobTombstones.ToDictionary(
                item => item.Key,
                item =>
                {
                    var blobId = BlobId.FromBytes(item.Tombstone.Value.ObjectId.Span);
                    return new CondemnedBlob(
                        item.Key,
                        item.Tombstone,
                        blobId,
                        BlobStoreKeys.ForBlob(BlobClass.Data, deriver.Derive(blobId)),
                        BlobStoreKeys.ForBlob(BlobClass.Metadata, deriver.Derive(blobId)));
                });
            var context = new BlobJudgement(
                store,
                currentPublicationSequence,
                freshPlan.Deletable ? condemnedBlobs : null,
                requestsOnly,
                standing.Count == 0
                    ? null
                    : new Lazy<Task<(HashSet<BlobId>? Reached, bool Unknown)>>(
                        () => ReachedByAsync(reader, standing, cancellationToken).AsTask()));

            await foreach (var outcome in ListingReadAhead.FetchAsync(
                blobTombstones.Select(item => new ObjectEntry(item.Key, 0, item.Key.Value)).ToAsyncEnumerable(),
                (entry, token) => SweepBlobAsync(context, judged[entry.Key], token),
                ListingReadAhead.DefaultInFlight,
                release: null,
                cancellationToken).ConfigureAwait(false))
            {
                findings.AddRange(outcome.Findings);
                deferrals.Add(outcome.Deferrals);
                switch (outcome.Verdict)
                {
                    case BlobVerdict.TombstoneCleared:
                        cleared++;
                        break;

                    case BlobVerdict.Deleted:
                        deleted++;
                        deletedBlobs.Add(outcome.BlobId);
                        break;

                    case BlobVerdict.HeldForStanding:
                        heldForStanding++;
                        heldForStandingBytes += outcome.Length;
                        break;
                }
            }
        }

        if (heldForStanding > 0)
        {
            var bytes = heldForStandingBytes.ToString("N0", CultureInfo.InvariantCulture);
            findings.Add(Strings.FormatStagingSweep_HeldForStanding(
                heldForStanding.ToString(CultureInfo.InvariantCulture),
                bytes,
                standing.Count.ToString(CultureInfo.InvariantCulture)));
        }

        return new SweepOutcome(deleted, notYet, cleared, findings)
        {
            DeletedSnapshots = deletedSnapshots,
            DeletedBlobs = deletedBlobs,
            HeldBlobs = held + heldForStanding,
            HeldForStanding = heldForStanding,
            HeldForStandingBytes = heldForStandingBytes,
            Deferred = deferrals.Count,
            DeferredBytes = deferrals.Bytes,
        };
    }

    /// <summary>
    /// Opens one tombstone and judges it: counts one whose grace has not run,
    /// hands a blob's back for the blob half, clears one whose snapshot is
    /// gone and whose grace has passed, and deletes a snapshot the fresh plan
    /// still condemns. Up to eight are judged at once, so what each finds is
    /// gathered here and told by the caller in the order the tombstones were
    /// listed.
    /// </summary>
    private static async Task<SweptTombstone> SweepTombstoneAsync(
        TombstoneJudgement context, ObjectKey key, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var deferrals = new Deferrals();
        var store = context.Store;

        var opened = await OpenTombstoneAsync(store, context.Repository, key, cancellationToken, context.Reclaim)
            .ConfigureAwait(false);
        if (opened is not { } tombstone)
        {
            findings.Add(Strings.FormatStagingSweep_TombstoneUnverified(key));
            return new SweptTombstone(key, TombstoneVerdict.None, null, null, findings, deferrals);
        }

        if (context.CurrentPublicationSequence < tombstone.Value.EligibleGeneration)
        {
            return new SweptTombstone(key, TombstoneVerdict.NotYet, tombstone, null, findings, deferrals);
        }

        if (tombstone.Value.ObjectTypeCode == Tombstone.BlobTypeCode)
        {
            return new SweptTombstone(key, TombstoneVerdict.OfABlob, tombstone, null, findings, deferrals);
        }

        if (tombstone.Value.ObjectTypeCode != (byte)ObjectType.SnapshotManifest)
        {
            findings.Add(Strings.FormatStagingSweep_TombstoneOfAnotherType(key));
            return new SweptTombstone(key, TombstoneVerdict.None, tombstone, null, findings, deferrals);
        }

        var objectId = ObjectId.FromBytes(tombstone.Value.ObjectId.Span);
        if (!context.SnapshotsByObjectId.TryGetValue(objectId, out var snapshot))
        {
            var cleared = context.CurrentPublicationSequence >= tombstone.Value.EligibleGeneration + 1
                && await TryDeleteAsync(store, key, Condemned.Tombstone, key.ToString(), findings, cancellationToken)
                    .ConfigureAwait(false) == Removal.Deleted;
            return new SweptTombstone(
                key, cleared ? TombstoneVerdict.TombstoneCleared : TombstoneVerdict.None, tombstone, null, findings, deferrals);
        }

        if (context.CondemnedSnapshots?.Contains(snapshot.StoreKey) != true)
        {
            // A person's request is never protected again: the planner
            // expires it every pass, so one the plan does not condemn is one
            // the gate holds for a copy not yet converged, and the plan's held
            // line names it (FR-GC-013). Under requests alone, an expiry's
            // tombstone is left for the next ordinary pass to judge.
            var heldOrLeft = (context.CondemnedSnapshots is not null && tombstone.Value.Reason == TombstoneReason.Requested)
                || context.RequestsOnly;
            if (!heldOrLeft)
            {
                findings.Add(Strings.FormatStagingSweep_SnapshotProtectedAgain(snapshot.Fact.SnapshotId[..12]));
            }

            return new SweptTombstone(key, TombstoneVerdict.None, tombstone, snapshot, findings, deferrals);
        }

        var removal = await TryDeleteAsync(
            store, snapshot.StoreKey, Condemned.Snapshot, snapshot.Fact.SnapshotId[..12], findings, cancellationToken,
            deferrals)
            .ConfigureAwait(false);
        var verdict = removal switch
        {
            Removal.Deleted => TombstoneVerdict.SnapshotDeleted,
            Removal.Stands => TombstoneVerdict.SnapshotStands,
            _ => TombstoneVerdict.None,
        };
        return new SweptTombstone(key, verdict, tombstone, snapshot, findings, deferrals);
    }

    /// <summary>
    /// What every tombstone judgement in one sweep shares.
    /// <paramref name="CondemnedSnapshots"/> is null where the fresh plan is
    /// vetoed, which condemns nothing.
    /// </summary>
    private sealed record TombstoneJudgement(
        IObjectStore Store,
        OpenedRepository Repository,
        ReclaimAuthority? Reclaim,
        ulong CurrentPublicationSequence,
        Dictionary<ObjectId, SurveyedSnapshot> SnapshotsByObjectId,
        HashSet<ObjectKey>? CondemnedSnapshots,
        bool RequestsOnly);

    /// <summary>
    /// What judging one tombstone came to, and what it found on the way:
    /// the tombstone where it opened, and the listed snapshot it names, if
    /// any.
    /// </summary>
    private sealed record SweptTombstone(
        ObjectKey Key,
        TombstoneVerdict Verdict,
        DecodedTombstone? Tombstone,
        SurveyedSnapshot? Snapshot,
        List<string> Findings,
        Deferrals Deferrals);

    /// <summary>What a tombstone judgement did.</summary>
    private enum TombstoneVerdict
    {
        /// <summary>Nothing it counts: left for a later pass, or found and told.</summary>
        None,

        /// <summary>Its grace has not run.</summary>
        NotYet,

        /// <summary>It names a blob, which the blob half judges once every snapshot has answered.</summary>
        OfABlob,

        /// <summary>Its snapshot was gone, and its grace had passed, so the tombstone went.</summary>
        TombstoneCleared,

        /// <summary>The snapshot it names went.</summary>
        SnapshotDeleted,

        /// <summary>The snapshot it names is condemned, but its delete was refused, so it still stands.</summary>
        SnapshotStands,
    }

    /// <summary>
    /// Judges one condemned blob's tombstone and acts on it: clears a
    /// tombstone whose blob is gone and whose grace has passed, holds a blob a
    /// standing snapshot reaches, and deletes the rest. Up to eight are judged
    /// at once, so what each finds is gathered here and told by the
    /// caller in the order the tombstones were listed.
    /// </summary>
    private static async Task<SweptBlob> SweepBlobAsync(
        BlobJudgement context, CondemnedBlob blob, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var deferrals = new Deferrals();
        var store = context.Store;

        var (present, length) = await LengthOfAsync(store, blob.DataKey, cancellationToken).ConfigureAwait(false)
                is { } dataLength
            ? ((ObjectKey?)blob.DataKey, dataLength)
            : await LengthOfAsync(store, blob.MetaKey, cancellationToken).ConfigureAwait(false) is { } metaLength
                ? (blob.MetaKey, metaLength)
                : (null, 0L);

        if (present is null)
        {
            // The object is gone. The tombstone stays until the generation
            // passes its eligibility, counted from there because nothing
            // records when the delete happened, and is never cleared by the
            // pass that deleted the object (11 §3.2).
            var cleared = context.CurrentPublicationSequence >= blob.Tombstone.Value.EligibleGeneration + 1
                && await TryDeleteAsync(
                    store, blob.TombstoneKey, Condemned.Tombstone, blob.TombstoneKey.ToString(), findings, cancellationToken)
                    .ConfigureAwait(false) == Removal.Deleted;
            return new SweptBlob(blob.BlobId, cleared ? BlobVerdict.TombstoneCleared : BlobVerdict.None, 0, findings, deferrals);
        }

        if (context.CondemnedBlobs?.Contains(blob.BlobId) != true)
        {
            // Under requests alone, a blob condemned by a pass under the
            // set's own policy, reached by a snapshot only that policy
            // expires. Otherwise revalidation disagrees with the tombstone: a
            // snapshot published since the decision reaches this blob, or the
            // fresh world is vetoed. Damage finding; never delete (11 §3.2
            // step 3).
            if (!context.RequestsOnly)
            {
                findings.Add(Strings.FormatStagingSweep_BlobStillReachable(blob.BlobId));
            }

            return new SweptBlob(blob.BlobId, BlobVerdict.None, 0, findings, deferrals);
        }

        if (context.ReachedByStanding is { } reach)
        {
            // Awaited whole, not given up on this judgement's token: the walk
            // runs on the sweep's own token, and a sweep returns only once
            // every judgement it sent has, so the walk never outlives it.
            var (reached, unknown) = await reach.Value.ConfigureAwait(false);
            if (unknown || reached?.Contains(blob.BlobId) == true)
            {
                return new SweptBlob(blob.BlobId, BlobVerdict.HeldForStanding, length, findings, deferrals);
            }
        }

        var removal = await TryDeleteAsync(
            store, present.Value, Condemned.Blob, blob.BlobId.ToString(), findings, cancellationToken, deferrals)
            .ConfigureAwait(false);
        return new SweptBlob(
            blob.BlobId, removal == Removal.Deleted ? BlobVerdict.Deleted : BlobVerdict.None, length, findings, deferrals);
    }

    /// <summary>A blob tombstone a sweep will judge, with the two keys its blob may be stored under.</summary>
    private sealed record CondemnedBlob(
        ObjectKey TombstoneKey, DecodedTombstone Tombstone, BlobId BlobId, ObjectKey DataKey, ObjectKey MetaKey);

    /// <summary>
    /// What every blob judgement in one sweep shares.
    /// <paramref name="CondemnedBlobs"/> is null where the fresh plan is
    /// vetoed, which condemns nothing, and <paramref name="ReachedByStanding"/>
    /// null where no snapshot's delete stood.
    /// </summary>
    private sealed record BlobJudgement(
        IObjectStore Store,
        ulong CurrentPublicationSequence,
        HashSet<BlobId>? CondemnedBlobs,
        bool RequestsOnly,
        Lazy<Task<(HashSet<BlobId>? Reached, bool Unknown)>>? ReachedByStanding);

    /// <summary>What judging one blob's tombstone came to, and what it found on the way.</summary>
    private sealed record SweptBlob(
        BlobId BlobId, BlobVerdict Verdict, long Length, List<string> Findings, Deferrals Deferrals);

    /// <summary>What a blob judgement did.</summary>
    private enum BlobVerdict
    {
        /// <summary>Nothing it counts: left for a later pass, or found and told.</summary>
        None,

        /// <summary>The blob was gone, and its tombstone's grace had passed, so the tombstone went.</summary>
        TombstoneCleared,

        /// <summary>The blob went.</summary>
        Deleted,

        /// <summary>A snapshot whose delete stood reaches the blob, or might, so it stays with it.</summary>
        HeldForStanding,
    }

    /// <summary>
    /// The blobs the snapshots in <paramref name="standing"/> reach, and
    /// whether that could be told at all. A snapshot whose closure will not
    /// walk, or a sweep handed no reader, cannot say which blobs it needs, so
    /// all of them wait.
    /// </summary>
    private static async ValueTask<(HashSet<BlobId>? Reached, bool Unknown)> ReachedByAsync(
        RepositoryReader? reader, IReadOnlyList<SurveyedSnapshot> standing, CancellationToken cancellationToken)
    {
        if (reader is null)
        {
            return (null, true);
        }

        var (reachable, unwalkable) = await StagingMark.MarkAsync(reader, standing, cancellationToken)
            .ConfigureAwait(false);
        if (unwalkable.Count > 0)
        {
            return (null, true);
        }

        return (
            reader.Blobs
                .Where(blob => blob.Records.Any(record => reachable.Contains(record.ObjectId)))
                .Select(blob => blob.BlobId)
                .ToHashSet(),
            false);
    }

    /// <summary>What the deletes a pass made and the store would not held, counted as they stand.</summary>
    private sealed class Deferrals
    {
        public int Count { get; private set; }

        public long Bytes { get; private set; }

        /// <summary>Adds what one tombstone or blob judgement counted.</summary>
        public void Add(Deferrals other)
        {
            Count += other.Count;
            Bytes += other.Bytes;
        }

        /// <summary>
        /// Counts one object that stands, at the length the store gives it
        /// now, or none where it will not say: a store that refuses a delete
        /// still answers a read.
        /// </summary>
        public async ValueTask CountAsync(IObjectStore store, ObjectKey key, CancellationToken cancellationToken)
        {
            Count++;
            try
            {
                Bytes += (await store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false)).Metadata?.Length ?? 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Sized where the store will say, as the refusal before it
                // was reported rather than propagated.
            }
        }
    }

    /// <summary>What a delete left behind it.</summary>
    private enum Removal
    {
        /// <summary>The store says the object went.</summary>
        Deleted,

        /// <summary>The store had nothing to delete: gone already, by an earlier pass or another.</summary>
        AlreadyGone,

        /// <summary>The delete threw or was refused, and the object is still there.</summary>
        Stands,
    }

    /// <summary>What a delete was for, which the finding for one that fails names.</summary>
    private enum Condemned
    {
        /// <summary>A tombstone whose object is gone.</summary>
        Tombstone,

        /// <summary>A snapshot object.</summary>
        Snapshot,

        /// <summary>A blob.</summary>
        Blob,
    }

    /// <summary>
    /// Deletes one object, reporting rather than propagating whatever stops
    /// it, and saying whether the object went, was already gone, or stands.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two failures hide here and neither is exotic. A store that throws —
    /// Windows holding a sharing violation over a blob something is reading,
    /// a permission changed under a running collector — would otherwise
    /// abandon every object sorting after this one in the listing, and take
    /// the pass's counters and findings with it. And a store answering
    /// <see cref="DeleteOutcome.NotFound"/> or
    /// <see cref="DeleteOutcome.PreconditionFailed"/> has not deleted
    /// anything, so counting the call as a deletion produces a report that
    /// claims space nobody reclaimed.
    /// </para>
    /// <para>
    /// A refusal is a deferral, never a withdrawal: the tombstone stands, its
    /// grace clock keeps running, and the next pass re-plans and tries again.
    /// Cancellation is deliberately <em>not</em> absorbed — a stop request
    /// must not read as a completed pass.
    /// </para>
    /// </remarks>
    private static async ValueTask<Removal> TryDeleteAsync(
        IObjectStore store,
        ObjectKey key,
        Condemned condemned,
        string name,
        List<string> findings,
        CancellationToken cancellationToken,
        Deferrals? deferrals = null)
    {
        var removal = await DeleteAsync(store, key, condemned, name, findings, cancellationToken).ConfigureAwait(false);
        if (removal == Removal.Stands && deferrals is not null)
        {
            await deferrals.CountAsync(store, key, cancellationToken).ConfigureAwait(false);
        }

        return removal;
    }

    private static async ValueTask<Removal> DeleteAsync(
        IObjectStore store,
        ObjectKey key,
        Condemned condemned,
        string name,
        List<string> findings,
        CancellationToken cancellationToken)
    {
        DeleteResult result;
        try
        {
            result = await store.DeleteAsync(key, DeleteConditions.None, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Any fault type, not a list of today's: IObjectStore leaves fault
            // exceptions implementation-defined, and a catch sized to the
            // local filesystem would let the first remote store's timeout
            // escape the loop and abort the pass. A refusal is always
            // deferrable — the tombstone stands — so deferring is safe for
            // every fault, while cancellation must keep escaping.
            findings.Add(condemned switch
            {
                Condemned.Tombstone => Strings.FormatStagingSweep_TombstoneNotDeleted(name, exception.Message),
                Condemned.Snapshot => Strings.FormatStagingSweep_SnapshotNotDeleted(name, exception.Message),
                _ => Strings.FormatStagingSweep_BlobNotDeleted(name, exception.Message),
            });
            return Removal.Stands;
        }

        switch (result.Outcome)
        {
            case DeleteOutcome.Deleted:
                return Removal.Deleted;

            case DeleteOutcome.NotFound:
                // Already gone is the goal, and a concurrent pass or an
                // interrupted earlier one reaches here honestly. Nothing was
                // deleted by this call, so nothing is counted.
                return Removal.AlreadyGone;

            default:
                var outcome = result.Outcome.ToString();
                findings.Add(condemned switch
                {
                    Condemned.Tombstone => Strings.FormatStagingSweep_TombstoneRefused(name, outcome),
                    Condemned.Snapshot => Strings.FormatStagingSweep_SnapshotRefused(name, outcome),
                    _ => Strings.FormatStagingSweep_BlobRefused(name, outcome),
                });
                return Removal.Stands;
        }
    }

    /// <summary>The object's length, as the store gives it, or null where it is not there.</summary>
    private static async ValueTask<long?> LengthOfAsync(
        IObjectStore store, ObjectKey key, CancellationToken cancellationToken)
    {
        var metadata = await store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        return metadata.Metadata?.Length;
    }

    private static ulong SealingGeneration(OpenedRepository repository) =>
        Math.Max(repository.CurrentDataGeneration.Value, repository.CurrentMetadataGeneration.Value);

    /// <summary>
    /// Whether a grant is this repository's
    /// ([ADR-0055](../../docs/adr/0055-reclaim-authority.md) §6): proved
    /// against the reclaim public key its credential carries, and against a
    /// tombstone it already holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The public key settles it before anything is read, so a wrong grant is
    /// caught on an archive with no tombstone yet (ADR-0055 Amendment 3).
    /// Without that check the wrong grant would write the first tombstone, and
    /// every true grant after it would be refused for disagreeing. A tombstone
    /// already on disk was signed under the real reclaim key, so a grant that
    /// verifies it is the real one; for a credential written before the
    /// reclaim decision, which carries no public key, that is the whole proof.
    /// </para>
    /// <para>
    /// Checked before the run authors anything, because the alternative
    /// failure is silent and late: a wrong grant would write tombstones
    /// nothing can verify, and the next sweep would report them as forgeries —
    /// an alarm about an attack that never happened, raised at whoever reads
    /// the notices rather than at whoever sent the wrong envelope.
    /// </para>
    /// </remarks>
    /// <param name="store">The repository's store.</param>
    /// <param name="repository">The opened repository.</param>
    /// <param name="reclaim">The grant to prove.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async ValueTask<bool> GrantProvesOutAsync(
        IObjectStore store, OpenedRepository repository, ReclaimAuthority reclaim,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(reclaim);

        if (!repository.Credential.ReclaimPublicKey.IsEmpty
            && !reclaim.IsKeyOf(repository.Credential.ReclaimPublicKey))
        {
            return false;
        }

        await foreach (var entry in store.ListAsync(
            ObjectPrefix.Parse("tombstones/"), ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            var opened = await OpenTombstoneAsync(
                store, repository, entry.Key, cancellationToken, reclaim, verify: false).ConfigureAwait(false);
            if (opened is null)
            {
                // Unreadable for some other reason — damage, a key generation
                // this service cannot open. Not this grant's fault, so keep
                // looking rather than condemning it.
                continue;
            }

            return reclaim.Verifies(
                opened.SignedBytes.Span, opened.Signature.Span,
                new KeyGeneration((uint)SealingGeneration(repository)));
        }

        return true;
    }

    /// <summary>
    /// The key a tombstone signs and verifies under
    /// ([ADR-0055](../../docs/adr/0055-reclaim-authority.md) §1, §4).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tombstone's signature is the <em>authorisation</em> to delete
    /// (specification 11 §3), which is a different claim from a publication's
    /// signature and now carries a different key. A repository that declares
    /// <c>reclaim-authority</c> signs here with the reclaim key; one that does
    /// not keeps the signing key, and that branch is the compatibility rule the
    /// whole migration rests on — every repository written before this decision
    /// has tombstones on disk that must still verify.
    /// </para>
    /// <para>
    /// The descriptor decides, never the tombstone. A per-object discriminator
    /// would let whoever writes the object choose the weaker key.
    /// </para>
    /// </remarks>
    private static RepositorySigner TombstoneSigner(
        OpenedRepository repository, KeyGeneration generation, ReclaimAuthority? granted)
    {
        if (!repository.Descriptor.RequiredFeatures.Contains(
            RepositoryDescriptorCodec.FeatureReclaimAuthority))
        {
            return RepositorySigner.Create(repository.Credential, generation);
        }

        // The grant is the only source of this key: a repository's credential
        // cannot derive it at all (ADR-0055 §2, §6). A collection reaching
        // here without one is a caller bug — the handler refuses an apply
        // without a grant by name before a sweep starts — and is refused
        // again here rather than allowed to sign under the wrong key.
        if (granted is null)
        {
            throw new InvalidOperationException(
                Strings.StagingSweep_TombstoneNeedsReclaimAuthority);
        }

        var seed = granted.SeedFor(generation);
        try
        {
            return RepositorySigner.FromSeed(seed, generation);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>
    /// Signs, seals and writes one tombstone at its key, unless one is there
    /// already. Returns 1 when one is there now, written or found, and 0 when
    /// the store refused it.
    /// </summary>
    internal static async ValueTask<int> WriteAsync(
        IObjectStore store,
        OpenedRepository repository,
        WriterId writerId,
        Tombstone tombstone,
        ReclaimAuthority? reclaim,
        CancellationToken cancellationToken)
    {
        // The SEALING generation stays the key generation — that is what
        // derives the metadata and signing keys. Only the grace arithmetic
        // lives in the writer's sequence space.
        var keyGeneration = new KeyGeneration((uint)SealingGeneration(repository));
        byte[] encoded;
        using (var signer = TombstoneSigner(repository, keyGeneration, reclaim))
        {
            encoded = TombstoneCodec.Encode(
                tombstone, signer.Sign(TombstoneCodec.EncodeForSigning(tombstone)));
        }

        var contentIdKey = repository.Credential.ContentIdKey.ToArray();
        var objectId = new ObjectIdDeriver(contentIdKey).Derive(
            ObjectType.Tombstone, ContentHasher.Hash(encoded));

        var metadataKey = repository.Credential.DeriveMetadataKey(keyGeneration);
        byte[] sealedObject;
        try
        {
            sealedObject = StandaloneRecordCipher.Seal(
                repository.RepositoryId, metadataKey, keyGeneration, writerId,
                counter: 0, ObjectType.Tombstone, objectId, encoded);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
        }

        var key = TombstoneKeys.For(tombstone.ObjectTypeCode, tombstone.ObjectId.Span);
        var put = await store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);

        // Already present is a resume: the earlier pass's decision stands and
        // its grace clock, already running, is the honest one.
        return put.Outcome is PutOutcome.Created or PutOutcome.PreconditionFailed ? 1 : 0;
    }

    private static async ValueTask<DecodedTombstone?> OpenTombstoneAsync(
        IObjectStore store, OpenedRepository repository, ObjectKey key, CancellationToken cancellationToken,
        ReclaimAuthority? reclaim = null, bool verify = true)
    {
        if (await ReadTombstoneAsync(store, repository, key, cancellationToken).ConfigureAwait(false)
            is not { } read)
        {
            return null;
        }

        // The signature is the authorisation (11 §3): verified against the
        // signing key for the generation the record was sealed under, and a
        // failure is a security finding the caller reports — an unsigned
        // tombstone is an attempt to have someone else delete data.
        if (!verify)
        {
            // The grant proof reads a tombstone to check the grant AGAINST
            // it, so it must not first ask the grant to authorise the read —
            // that would answer its own question.
            return read.Tombstone;
        }

        using var signer = TombstoneSigner(repository, read.Generation, reclaim);
        return signer.Verify(read.Tombstone.SignedBytes.Span, read.Tombstone.Signature.Span) ? read.Tombstone : null;
    }

    /// <summary>
    /// Reads and decodes the tombstone at <paramref name="key"/>, signature
    /// unchecked, with the key generation its record was sealed under; null
    /// when it is absent or will not open or decode.
    /// </summary>
    internal static async ValueTask<(DecodedTombstone Tombstone, KeyGeneration Generation)?> ReadTombstoneAsync(
        IObjectStore store, OpenedRepository repository, ObjectKey key, CancellationToken cancellationToken)
    {
        byte[] bytes;
        using (var read = await store.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false))
        {
            if (read.Outcome != OpenReadOutcome.Found)
            {
                return null;
            }

            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            bytes = memory.ToArray();
        }

        return DecodeTombstone(repository, bytes);
    }

    /// <summary>
    /// Decodes a tombstone record's <paramref name="bytes"/>, signature
    /// unchecked, with the key generation it was sealed under; null when it
    /// will not open or decode.
    /// </summary>
    internal static (DecodedTombstone Tombstone, KeyGeneration Generation)? DecodeTombstone(
        OpenedRepository repository, byte[] bytes)
    {
        try
        {
            var record = StandaloneRecordFraming.Parse(bytes);
            var metadataKey = repository.Credential.DeriveMetadataKey(record.KeyGeneration);
            try
            {
                return StandaloneRecordCipher.TryOpen(record, repository.RepositoryId, metadataKey, out var plaintext)
                    ? (TombstoneCodec.Decode(plaintext), record.KeyGeneration)
                    : null;
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
