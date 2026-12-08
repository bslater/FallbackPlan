using System.Globalization;
using Bodu;
using FallbackPlan.Application;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Domain.Identifiers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>One retention pass's report.</summary>
/// <param name="Lines">The dry-run report, always produced (FR-GC-005).</param>
/// <param name="Held">The gate's holds, for the caller to raise deferral warnings from.</param>
/// <param name="TombstonesWritten">Tombstones written this pass — 0 on a dry run.</param>
/// <param name="Swept">The sweep outcome — null on a dry run.</param>
/// <param name="CompactionCandidates">
/// The blobs this pass would rewrite (ADR-0067), chosen here rather than by
/// the caller so that the dry run and the act cannot be computed twice and
/// disagree. This runner takes a store and a repository and deliberately
/// cannot write a blob, so performing them is the caller's — but deciding
/// which they are is planning, and planning is this runner's.
/// </param>
public sealed record RetentionReport(
    IReadOnlyList<string> Lines,
    IReadOnlyList<HeldSnapshot> Held,
    int TombstonesWritten,
    SweepOutcome? Swept,
    IReadOnlyList<CompactableBlob> CompactionCandidates)
{
    /// <summary>
    /// The snapshots this pass kept because their capture time is implausible
    /// (FR-GC-012), for the caller to raise a notice from as it does from
    /// <see cref="Held"/>.
    /// </summary>
    public IReadOnlyList<ImplausibleCapture> Implausible { get; init; } = [];

    /// <summary>
    /// Whether the kept backups' closure would not walk: a reference led to
    /// something the pass could not read, so it vetoed itself and let nothing
    /// go. The report names what it failed on; a caller that knows why the
    /// archive cannot read it says so beside it.
    /// </summary>
    public bool ClosureWouldNotWalk { get; init; }
}

/// <summary>
/// One set's retention pass, whole (architecture 07): survey the store,
/// select by policy, gate on replication, mark the protected closure, plan
/// against footers and live intents — and, only when asked and only when
/// nothing vetoed, tombstone the condemned and sweep what an earlier pass
/// condemned whose grace has run. The dry-run report is produced either way,
/// because it is mandatory before any destructive pass (FR-GC-005).
/// </summary>
public static class RetentionRunner
{
    /// <summary>Runs one pass against one staging archive.</summary>
    /// <param name="store">The staging archive's store.</param>
    /// <param name="repository">The opened archive.</param>
    /// <param name="policy">The set's retention policy — absent means nothing expires.</param>
    /// <param name="destinations">The set's declared destination references, overrides included (FR-GC-010).</param>
    /// <param name="syncRecordFor">The sync-ledger row for a destination (FR-GC-009's input).</param>
    /// <param name="trimVerificationFor">How each destination's holdings can be verified for the staging trim (ADR-0034 §6).</param>
    /// <param name="writerId">This device's writer identity, for tombstones.</param>
    /// <param name="apply">False: report only. True: tombstone, sweep and trim under the full gate.</param>
    /// <param name="nowUnixMilliseconds">The clock — policy windows and informational stamps only.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <param name="setName">The set's name, for the log alone — the runner is handed a store, not a set.</param>
    /// <param name="logger">Where the pass reports what it kept and what it took.</param>
    /// <param name="reclaim">
    /// This run's authority to author deletions (ADR-0055 §6). A set
    /// declaring <c>reclaim-authority</c> needs one; null is for a dry run,
    /// and for a repository written before the feature.
    /// </param>
    /// <param name="resolveLocation">Where the index says an object now lives — what lets this pass condemn a blob compaction drained (ADR-0067). Null plans as it did before compaction existed.</param>
    /// <param name="compactionPolicy">Which of the compaction backlog a pass would rewrite; <see cref="CompactionPolicy.Default"/> when omitted.</param>
    /// <param name="clockSkewMargin">
    /// The installation's clock skew margin, added to a write intent's declared
    /// duration before it may expire (specification 08 §7), and how far a
    /// capture time may stray from its writer's publication order before it is
    /// implausible (FR-GC-012); a day when omitted, as a configuration that
    /// states none means.
    /// </param>
    /// <param name="requestsOnly">
    /// Carry out a person's deletion and nothing else (FR-GC-013): every
    /// snapshot is kept but the requested ones, whatever the policy says, the
    /// trim and compaction are not planned, and a tombstone this narrower plan
    /// cannot judge is left for an ordinary pass. What only the requested
    /// snapshots held is still condemned, because it is garbage under any
    /// policy once they have gone.
    /// </param>
    /// <param name="backupInFlight">
    /// Whether the caller knows a backup of this set is queued, running or
    /// parked beside the pass (ADR-0009 Amendment 8). The journal shows a
    /// backup's intent only while the time it declared runs, and a run parked
    /// outside its window can outlive that; the service that holds the run
    /// knows it is there whatever its intent shows.
    /// </param>
    /// <param name="relocationStands">
    /// Whether relocating an object would stand, which the compaction pass
    /// decides before it starts (ADR-0017 Amendment 2). The plan leaves a blob
    /// the pass would decline out of the candidates and says why. Null offers
    /// every blob past the threshold.
    /// </param>
    /// <param name="restoreInFlight">
    /// Whether the caller knows a restore of this set is under way beside the
    /// pass (ADR-0172 Amendment 3). It reads the blobs of the snapshot it
    /// restores as it goes, and nothing in the store says so, so the pass
    /// holds every blob while one is, as beside a backup.
    /// </param>
    /// <param name="locationSource">
    /// Where the catalogue says each object is, which the walk reads a record
    /// from before the blobs the listing loaded (ADR-0232 §3); null reads from
    /// the listing alone.
    /// </param>
    /// <param name="readFrom">
    /// The store the walk reads records through, where it differs from
    /// <paramref name="store"/>: a direct-ship set's archive as a reader sees
    /// it, which finds a metadata blob kept on this machine (ADR-0232 §3).
    /// What is listed, condemned and swept is still <paramref name="store"/>'s.
    /// </param>
    /// <param name="trimsStaging">
    /// Whether <paramref name="store"/> is a staging archive the trim may take
    /// historic blobs from (ADR-0034 §6). A direct-ship set's store is its
    /// destinations, through the sink: a delete there takes the copies the
    /// trim is licensed by, so its pass plans no trim.
    /// </param>
    /// <returns>The report.</returns>
    /// <exception cref="NewerFormatException">An apply in a repository at a format newer than this build writes.</exception>
    public static async ValueTask<RetentionReport> RunAsync(
        IObjectStore store,
        OpenedRepository repository,
        RetentionConfiguration? policy,
        IReadOnlyList<SetDestinationReference> destinations,
        Func<string, DestinationSyncRecord?> syncRecordFor,
        Func<string, TrimVerification> trimVerificationFor,
        WriterId writerId,
        bool apply,
        ulong nowUnixMilliseconds,
        CancellationToken cancellationToken,
        string? setName = null,
        ILogger? logger = null,
        ReclaimAuthority? reclaim = null,
        Func<ObjectId, BlobId?>? resolveLocation = null,
        CompactionPolicy? compactionPolicy = null,
        TimeSpan? clockSkewMargin = null,
        bool requestsOnly = false,
        bool backupInFlight = false,
        Func<ObjectId, bool>? relocationStands = null,
        bool restoreInFlight = false,
        Func<ObjectId, Repository.Catalogue.ResolvedLocation?>? locationSource = null,
        IObjectStore? readFrom = null,
        bool trimsStaging = true)
    {
        var log = logger ?? NullLogger.Instance;
        var set = setName ?? "the set";
        var margin = clockSkewMargin ?? TimeSpan.FromHours(ClientConfiguration.DefaultClockSkewMarginHours);

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(destinations);
        ThrowHelper.ThrowIfNull(syncRecordFor);
        ThrowHelper.ThrowIfNull(trimVerificationFor);
        ArgumentOutOfRangeException.ThrowIfLessThan(margin, TimeSpan.Zero, nameof(clockSkewMargin));

        // What is live is read off an index whose newest format this build
        // has never seen, so it condemns nothing on that reading; a dry run
        // writes nothing and still reports (specification 11 §5.3).
        if (apply)
        {
            NewerFormatException.ThrowIfNewer(repository.EffectiveFormatVersion);
        }

        // The journal before the snapshots (11 §3.2 step 3): the grace clock
        // and the live intents are read first, and the snapshot set every
        // condemnation is revalidated against after them. Read the other way
        // round, a backup that published in between would count towards the
        // grace and be missing from the world that decides.
        var sealingGeneration = Math.Max(
            repository.CurrentDataGeneration.Value, repository.CurrentMetadataGeneration.Value);
        IReadOnlyList<JournalRecord> records;
        int unparseable;
        using (var journal = new JournalReader(store, repository.RepositoryId, repository.Credential))
        {
            (records, unparseable, _) = await journal.LoadAsync(sealingGeneration, cancellationToken)
                .ConfigureAwait(false);
        }

        var intents = IntentSurveyor.Survey(
            records, unparseable, sealingGeneration, nowUnixMilliseconds, (ulong)margin.TotalMilliseconds);
        Log.IntentsSurveyed(log, new LogLabel(set), intents.LiveIntents.Count, sealingGeneration, margin);

        var survey = await StagingMark.SurveyAsync(store, repository, cancellationToken).ConfigureAwait(false);

        Log.PlanningRetention(log, new LogLabel(set), survey.Snapshots.Count);

        using var reader = new RepositoryReader(repository.RepositoryId, repository.Keys, readFrom ?? store);
        await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

        // A listing says what the destinations hold, and a copy kept on this
        // machine is never in one, so a set whose archive lists no destination
        // outside a run has its trees read where the catalogue locates them
        // (ADR-0232 §3). The listing stays the fallback, and what the sweep
        // condemns is still drawn from it alone.
        if (locationSource is not null)
        {
            reader.UseLocationSource(locationSource);
        }

        // A policy with no rule keeps everything, so under it the requests are
        // all that expires.
        var now = DateTimeOffset.FromUnixTimeMilliseconds((long)nowUnixMilliseconds);
        var setPolicy = requestsOnly ? new RetentionConfiguration() : policy ?? new RetentionConfiguration();

        // Which neighbours lost a path (FR-GC-014), compared once for every
        // policy that reads the answer: the set's own and each destination's.
        // A pass carrying out requests alone expires nothing else, and no
        // keep-set holds a requested snapshot, so it compares nothing.
        var deletedFiles = requestsOnly
            ? DeletedFiles.Unknown
            : await DeletedFileSurvey.SurveyAsync(
                reader, survey.Snapshots,
                [setPolicy, .. destinations.Select(reference => reference.Retention ?? policy)],
                now, cancellationToken, margin).ConfigureAwait(false);

        var selection = RetentionPlanner.Select(
            [.. survey.Snapshots.Select(snapshot => snapshot.Fact)], setPolicy, now, margin, deletedFiles);

        // Per-destination keep-awareness (FR-GC-010): a destination whose own
        // policy drops a snapshot never holds it, so it never holds up its
        // expiry from staging either. Each override's keep-set is computed
        // over the same facts the set-level selection used — through the
        // shared helper, so the gate and the converge spare cannot disagree.
        var facts = survey.Snapshots.Select(snapshot => snapshot.Fact).ToList();
        var keptByDestination = DestinationConvergence.KeepSetsByDestination(
            facts, destinations, policy, now, margin, deletedFiles);

        var gate = ReplicationGate.Apply(
            selection.Expire,
            [.. destinations.Select(reference => reference.Ref)],
            syncRecordFor,
            keptBy: (name, snapshot) =>
                keptByDestination.GetValueOrDefault(name) is not { } kept || kept.Contains(snapshot.SnapshotId),
            policy?.DeferralDays,
            nowUnixMilliseconds);

        // The mark walks keep ∪ held: a snapshot the gate is holding must
        // keep its whole closure — it is still the only copy somewhere.
        var protectedIds = selection.Keep.Select(keep => keep.Snapshot.SnapshotId)
            .Concat(gate.Held.Select(held => held.Snapshot.SnapshotId))
            .ToHashSet(StringComparer.Ordinal);
        var protectedSnapshots = survey.Snapshots
            .Where(snapshot => protectedIds.Contains(snapshot.Fact.SnapshotId))
            .ToList();

        var (reachable, unwalkable) = await StagingMark.MarkAsync(reader, protectedSnapshots, cancellationToken)
            .ConfigureAwait(false);
        var closureWouldNotWalk = unwalkable.Count > 0;

        var plan = CollectionPlanner.Plan(
            survey, selection, gate, reader, reachable, unwalkable, intents,
            store.Capabilities.ListingConsistency, resolveLocation);
        var lines = new List<string>(CollectionPlanner.Describe(plan, gate.Held));

        Log.RetentionPlanned(log, new LogLabel(set), selection.Keep.Count, selection.Expire.Count);

        // A veto stops the whole pass, not part of it: damage means the object
        // graph cannot be trusted to say what is garbage, and a collector that
        // guesses is the failure this design exists to prevent. Every reason is
        // named, because "nothing was deleted" without one is indistinguishable
        // from a pass that simply had nothing to do.
        if (!plan.Deletable)
        {
            var vetoes = string.Join("; ", plan.Vetoes);
            Log.RetentionHeld(log, new LogLabel(set), vetoes);
        }

        // Compaction is planned either way and never done here: a vetoed
        // plan selects nothing, because a collector that cannot say what is
        // garbage cannot say what is worth rewriting either.
        var compaction = plan.Deletable && !requestsOnly
            ? (compactionPolicy ?? CompactionPolicy.Default).Select(
                repository.EffectiveFormatVersion, plan.PartlyLiveBlobs, relocationStands)
            : new CompactionSelection([], []);
        lines.AddRange(compaction.Lines);

        // The trim decides either way — the dry run must say what would go
        // (FR-GC-005) — and deletes only under apply, after the sweep.
        var trim = requestsOnly || !trimsStaging
            ? new TrimPlan([], 0, 0, [])
            : await StagingTrim.PlanAsync(
                store, reader, survey, policy, destinations, trimVerificationFor, syncRecordFor, intents,
                now, cancellationToken, margin, deletedFiles)
                .ConfigureAwait(false);
        lines.AddRange(trim.Lines);

        if (!apply)
        {
            return new RetentionReport(lines, gate.Held, 0, null, compaction.Candidates)
            {
                Implausible = selection.Implausible,
                ClosureWouldNotWalk = closureWouldNotWalk,
            };
        }

        // The grace clock: the single writer's highest published sequence.
        var publicationSequence = records.Count == 0 ? 0 : records.Max(record => record.Sequence);

        // A publication in flight may have built on a blob this plan
        // condemns, and its snapshot is in no survey yet, so revalidation
        // could not save that blob. Beside one, no blob is tombstoned or
        // deleted, by the sweep or the trim; snapshots still are (ADR-0009
        // Amendment 8). A restore under way reads blobs no survey names as
        // read, and is held for the same way (ADR-0172 Amendment 3).
        var inFlight = intents.PublicationsInFlight;
        var besideABackup = backupInFlight || inFlight.Count > 0;
        var holdBlobs = besideABackup || restoreInFlight;

        var written = 0;
        if (plan.Deletable && (plan.DeletableBlobs.Count > 0 || plan.ExpiredSnapshotKeys.Count > 0))
        {
            written = await StagingSweep.TombstoneAsync(
                store, repository, writerId, plan, survey, publicationSequence, nowUnixMilliseconds,
                cancellationToken, reclaim, holdBlobs)
                .ConfigureAwait(false);
            lines.Add($"tombstoned: {written} object(s), eligible after the next publication");
        }

        // The sweep acts only on tombstones whose grace has run — this
        // pass's own tombstones never qualify, and earlier passes' are
        // revalidated against the world just computed (11 §3.2 step 3).
        var swept = await StagingSweep.SweepAsync(
            store, repository, plan, survey, publicationSequence, cancellationToken, reclaim, requestsOnly,
            reader, holdBlobs)
            .ConfigureAwait(false);
        lines.Add(
            $"swept: {swept.Deleted} deleted, {swept.NotYetEligible} awaiting grace, "
            + $"{swept.TombstonesCleared} tombstone(s) cleared"
            + (swept.Deferred > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $", {swept.Deferred} deferred ({swept.DeferredBytes:N0} byte(s) not reclaimed)")
                : string.Empty)
            + (swept.HeldForStanding > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $", {swept.HeldForStanding} blob(s) held behind them ({swept.HeldForStandingBytes:N0} byte(s) not reclaimed)")
                : string.Empty));
        lines.AddRange(swept.Findings);

        if (holdBlobs)
        {
            var notTombstoned = plan.Deletable ? plan.DeletableBlobs.Count : 0;
            var held = $"{notTombstoned} blob(s) not tombstoned, {swept.HeldBlobs} not deleted "
                + (trim.Eligible.Count > 0 ? $"and {trim.Eligible.Count} not trimmed " : string.Empty);
            if (besideABackup)
            {
                lines.Add(
                    $"held beside a backup: {held}"
                    + (inFlight.Count > 0
                        ? $"while write intent {string.Join(", ", inFlight.Select(intent => intent.Sequence))} is in flight; "
                        : "while a backup of the set is queued, running or parked; ")
                    + "the next pass takes them up");
            }

            if (restoreInFlight)
            {
                lines.Add($"held beside a restore: {held}while a restore of the set is under way; the next pass takes them up");
            }
        }

        // The trim runs last: direct deletes of historic data blobs every
        // entitled destination verifiably holds (ADR-0034 §6). A blob the
        // sweep already removed counts nothing here.
        var trimmedBlobs = 0;
        var trimmedBytes = 0L;
        if (trim.Eligible.Count > 0 && !holdBlobs)
        {
            var (trimmed, bytes, refused) = await StagingTrim.ExecuteAsync(
                store, trim, trimVerificationFor, syncRecordFor, cancellationToken)
                .ConfigureAwait(false);
            lines.Add($"trimmed: {trimmed} historic data blob(s), {bytes} byte(s)");
            lines.AddRange(refused);
            trimmedBlobs = trimmed;
            trimmedBytes = bytes;
        }

        Log.CollectionComplete(
            log, swept.Deleted, swept.NotYetEligible, swept.TombstonesCleared, trimmedBlobs, trimmedBytes);

        return new RetentionReport(lines, gate.Held, written, swept, compaction.Candidates)
        {
            Implausible = selection.Implausible,
            ClosureWouldNotWalk = closureWouldNotWalk,
        };
    }
}
