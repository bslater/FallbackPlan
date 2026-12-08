using System.Globalization;
using Bodu;
using FallbackPlan.Application;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Replication;
using FallbackPlan.Repository.Index;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Agent;

/// <summary>
/// Converges one backup set's declared destinations from its archive
/// (ADR-0034 §3) — the staging archive, or, for a direct-ship set, the
/// catch-up pass behind bytes the ship sink already sent (ADR-0046): the
/// copy runs on the transfer lane, at most one queued or
/// running sync per <c>(set, destination)</c>, and every outcome — success,
/// unreachable, refused, not-yet-served — lands in the sync ledger the status
/// surface reads (FR-DEST-002/003/004).
/// </summary>
/// <remarks>
/// Availability is probed by attempting: a local-path destination whose
/// configured directory does not exist is recorded <see cref="DestinationSyncState.Unavailable"/>
/// and the next pass retries under back-off, closing the gap without operator
/// action when the drive returns (FR-DEST-003). The configured directory is
/// deliberately never created — creating it would write a "removable drive"'s
/// bytes onto whatever disk holds the mount point.
/// </remarks>
public static class FanOut
{
    /// <summary>What a source demands of a destination that must prove itself (FR-VER-006).</summary>
    /// <remarks>
    /// Shared with the admission probe so the probe cannot report a
    /// destination as viable that a sync would then refuse at negotiation.
    /// </remarks>
    internal static readonly string[] VerificationRequirement =
        [Protocol.PeerSessionNegotiation.DestinationVerificationFeature];

    /// <summary>
    /// Keys one read-back's rotation asks about: blobs opened at a peer, and
    /// samples challenged at a local path or a store. A property rather than a
    /// constant so the test that watches the rotation's cursor move can
    /// narrow it below the handful of blobs a fixture ships; the service
    /// never sets it. A value set belongs to the flow that set it and to the
    /// work that flow starts afterwards, so a test sets it before starting its
    /// runtime and runs beside any other: a read-back run anywhere else still
    /// opens the default.
    /// </summary>
    internal static int ReadBackBudget
    {
        get => ReadBackBudgetInFlow.Value ?? DestinationConfiguration.DefaultRotationSample;
        set => ReadBackBudgetInFlow.Value = value;
    }

    private static readonly AsyncLocal<int?> ReadBackBudgetInFlow = new();

    /// <summary>
    /// The most of the newest backup's blobs one pass proves at a destination
    /// that states no share of its own (ADR-0199). A property for the same
    /// reason as <see cref="ReadBackBudget"/>, and scoped the same way: a test
    /// narrows it to watch a proof carried over passes.
    /// </summary>
    internal static int NewBackupProofBudget
    {
        get => NewBackupProofBudgetInFlow.Value ?? DestinationConfiguration.DefaultNewBackupProofShare;
        set => NewBackupProofBudgetInFlow.Value = value;
    }

    private static readonly AsyncLocal<int?> NewBackupProofBudgetInFlow = new();

    /// <summary>
    /// The most of the newest backup's blobs one pass proves at
    /// <paramref name="destination"/>: its own share where it states one
    /// (ADR-0199 Amendment 13), otherwise <see cref="NewBackupProofBudget"/>.
    /// </summary>
    /// <param name="destination">The destination the pass proves the backup at; null for one no longer declared.</param>
    internal static int NewBackupProofShareAt(DestinationConfiguration? destination) =>
        destination?.NewBackupProofShare ?? NewBackupProofBudget;

    /// <summary>
    /// How many keys a pass's rotating sample asks about at
    /// <paramref name="destination"/>: its own where it states one (ADR-0035
    /// Amendment 4), otherwise <see cref="ReadBackBudget"/>.
    /// </summary>
    /// <param name="destination">The destination the pass verifies.</param>
    private static int RotationSampleAt(DestinationConfiguration destination) =>
        destination.RotationSample ?? ReadBackBudget;

    /// <summary>The coalescing identity: one active sync per (set, destination).</summary>
    /// <param name="setId">The set's 32-hex identity.</param>
    /// <param name="destinationName">The declared destination name.</param>
    public static string JobIdFor(string setId, string destinationName) => $"sync-{setId}-{destinationName}";

    /// <summary>
    /// Queues one sync per declared destination of the set. A pair whose sync
    /// is already queued or running is skipped — the backlog coalesces.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set whose archive to fan out.</param>
    /// <param name="now">The pass clock.</param>
    /// <param name="userInitiated">Whether a person is waiting.</param>
    /// <returns>One task per queued sync; awaiting them is the caller's choice.</returns>
    public static IReadOnlyList<Task> EnqueueAll(
        ServiceRuntime runtime, BackupSetConfiguration set, DateTimeOffset now, bool userInitiated)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);

        var queued = new List<Task>();
        foreach (var reference in set.Destinations)
        {
            if (Enqueue(runtime, set, reference.Ref, now, userInitiated) is { } task)
            {
                queued.Add(task);
            }
        }

        return queued;
    }

    /// <summary>
    /// Queues one (set, destination) sync on the transfer lane, or returns
    /// null when one is already queued or running.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set whose archive to fan out.</param>
    /// <param name="destinationName">The declared destination.</param>
    /// <param name="now">The pass clock.</param>
    /// <param name="userInitiated">Whether a person is waiting.</param>
    /// <returns>
    /// A task completing when the sync has run, cancelled when the queue
    /// stopped before it ran (ADR-0029 Amendment 8), or null when coalesced
    /// away.
    /// </returns>
    public static Task? Enqueue(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        DateTimeOffset now, bool userInitiated)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);
        ThrowHelper.ThrowIfNullOrWhiteSpace(destinationName);

        // The destination's declared priority, overridable per set
        // (ADR-0047): among waiting transfers, the higher-priority
        // destination ships first.
        var priority = SetDestinationReference.EffectivePriority(
            set.Destinations.FirstOrDefault(reference =>
                string.Equals(reference.Ref, destinationName, StringComparison.Ordinal)),
            runtime.Configuration.FindDestination(destinationName));

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failure = null;
        var accepted = runtime.Queue.Enqueue(new QueuedJob(
            JobIdFor(set.Id, destinationName),
            JobLane.Transfer,
            userInitiated,
            $"sync {set.Name} -> {destinationName}",
            async cancellationToken =>
            {
                try
                {
                    await RunAsync(
                            runtime, set, destinationName, (ulong)now.ToUnixTimeMilliseconds(), userInitiated,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    failure = exception;
                    throw;
                }
            },
            Priority: priority,
            // Answered once the queue has let the pair go, not as the run
            // returns: whoever is told this sync is over may ask for the
            // pair's next one at once, and must be queued rather than
            // coalesced into the run that has just ended.
            OnSettled: () =>
            {
                if (failure is null)
                {
                    completion.SetResult();
                }
                else
                {
                    completion.SetException(failure);
                }
            },
            // The stop's own answer (ADR-0029 Amendment 8): a cancel command
            // leaves the sync to run with its token cancelled, and its runner
            // settles that, but a stopping queue runs nothing it had not
            // started, so nothing else would answer whoever waits.
            OnStoppedBeforeStart: () => completion.SetCanceled(runtime.Queue.StoppingToken)));

        if (accepted)
        {
            return completion.Task;
        }

        // A stopped queue refuses every job, and is not a pair whose sync is
        // under way: its asker is answered cancelled, not as coalesced.
        return runtime.Queue.HasStopped ? Task.FromCanceled(runtime.Queue.StoppingToken) : null;
    }

    /// <summary>
    /// Proves a sample of the peer's blobs by reading them back through the
    /// retrieval session and authenticating a record in each
    /// ([ADR-0058](../../docs/adr/0058-peer-write-adapter.md) §8).
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a set with a second copy the wire challenge is cheaper and is what
    /// runs; this is for the set that has none, where the alternative is no
    /// proof at all. It costs a second dialled session and a few ranged reads
    /// per sampled blob, paid on the verification cadence rather than per
    /// pass.
    /// </para>
    /// <para>
    /// The sample is drawn from the keys the spoke itself declared, which is
    /// not the examined party choosing the questions: the declaration is also
    /// the push's diff, so a key omitted to avoid being asked about is a key
    /// this same session has already re-shipped.
    /// </para>
    /// <para>
    /// A dial that fails is not a finding. The peer proved nothing and is
    /// accused of nothing; the pass falls through to recording an unproven
    /// sync, exactly as it would for a peer that offers no retrieval at all.
    /// </para>
    /// </remarks>
    /// <param name="runtime">The service, for the ledger and the dial.</param>
    /// <param name="set">The set being verified.</param>
    /// <param name="destination">The peer destination.</param>
    /// <param name="archive">The set's archive, for the repository keys.</param>
    /// <param name="outcome">The push that just finished, for what the spoke declared holding.</param>
    /// <param name="newestSnapshot">The newest backup's record key the push carried, whose blobs are proven beside the rotation.</param>
    /// <param name="nowMs">The clock.</param>
    /// <param name="pace">What a background sync to the destination is paced by — its transfer limit and the CPU limit — or null.</param>
    /// <param name="cancellationToken">Cancels the read-back.</param>
    /// <param name="convergedAt">Where the push converged the peer while a deletion was pending, or null (FR-GC-013).</param>
    /// <returns>Whether this recorded the pair's outcome.</returns>
    private static async ValueTask<bool> ReadBackAsync(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        DestinationConfiguration destination,
        ArchiveHandle archive,
        ReplicationInitiator.PushOutcome outcome,
        string? newestSnapshot,
        ulong nowMs,
        Application.BackgroundPace? pace,
        CancellationToken cancellationToken,
        ulong? convergedAt = null)
    {
        if (outcome.HeldKeys is not { Count: > 0 } held)
        {
            return false;
        }

        var blobs = held
            .Where(key => key.StartsWith("blobs/", StringComparison.Ordinal))
            .ToList();
        if (blobs.Count == 0)
        {
            return false;
        }

        // The same rotation the local path walks, over the keys the peer
        // declared: a cursor carried on the ledger so successive passes reach
        // every blob and a blob the byte budget left comes round again, with
        // a peer's reservoir share so the peer cannot predict every question.
        // And the newest backup's own blobs beside it, found among the keys
        // the peer declared (ADR-0199 Amendment 1).
        var ledger = runtime.DestinationSync;
        var previous = ledger.Find(set.Id, destination.Name);
        var newBackup = NewBackupProof.Request(
            runtime, set, destination.Name, archive, newestSnapshot, previous, NewBackupProofShareAt(destination));
        var plan = VerificationSampler.Rotate(
            blobs, previous?.SampleCursor, RotationSampleAt(destination), VerificationSampler.PeerReservoirShare, newBackup);
        var sample = WithNewBackup(plan).Select(chosen => chosen.Key).ToList();

        var log = runtime.LoggerFor(typeof(FanOut));
        Replication.VerificationOutcome verification;
        try
        {
            await using var client = await PeerRetrievalClient.DialAsync(
                runtime, destination, archive.Repository.RepositoryId.ToArray(), cancellationToken)
                .ConfigureAwait(false);

            // Read on a connection of the sync's own: the set's backup may be
            // writing through the archive's while this runs (ADR-0010
            // Amendment 5).
            using var commitments = archive.OpenReadCatalogue();

            // The catalogue's signed digests feed the digest tier, which is
            // what proves a write-only set's sealed data plane at a peer: the
            // whole blob read back over retrieval and hashed here, under the
            // peer budget. The bytes crossing the wire are the proof — a
            // digest the peer computed of its own copy would be a claim
            // (ADR-0058 §8).
            // And, where both ends can, the chunk tier ahead of it: the
            // peer hashes its own copy to build a path but sends back one
            // leaf's bytes, so a mebibyte crosses the link instead of a
            // blob. The path is not the proof — the bytes are, checked
            // against the root the writer signed (07 §2.3) — which is what
            // makes this a proof rather than the self-report ADR-0058
            // refuses. A peer that does not offer the feature falls to the
            // whole-blob read, which costs it more and proves no less.
            var replica = PacedObjectStore.Over(new PeerRetrievalObjectStore(client), pace);
            verification = await Replication.ReplicaVerifier.ProveSealedAsync(
                replica, sample, archive.Repository,
                cancellationToken,
                commitments.SignedDigestOf, Replication.ReplicaVerifier.PeerDigestByteBudget,
                commitments.SignedMerkleRootOf,
                client.SupportsChunkPossession ? ChunkProverFor(client) : null)
                .ConfigureAwait(false);

            // The newest backup's own record, which no blob proof reaches and
            // which a restore of the newest recovery point opens first, is in
            // every sample (FR-VER-002). Its bytes are here: a set that ships
            // only to peers keeps every metadata object it ships
            // (ADR-0232), so the peer's copy is held to that one. A record
            // that differs fails the pass; one that matches proves no file
            // content, so it adds nothing to what the pass counts as proven.
            if (newestSnapshot is not null
                && await archive.Store.GetMetadataAsync(
                        Storage.Abstractions.ObjectKey.Parse(newestSnapshot), cancellationToken)
                    .ConfigureAwait(false) is { Metadata: { } kept })
            {
                var record = await Replication.ReplicaVerifier.VerifyAsync(
                    archive.Store, replica,
                    [Replication.VerificationSampler.RangeFor(
                        newestSnapshot, kept.Length, Protocol.VerificationChallenge.MaximumLength)],
                    cancellationToken).ConfigureAwait(false);
                verification = verification with { Failed = [.. verification.Failed, .. record.Failed] };
            }
        }
        catch (Exception exception) when (
            exception is IOException or Protocol.PeerProtocolException or UnauthorizedAccessException)
        {
            // The replica could not be read back at all. That is this pass
            // failing to prove, not the destination failing a proof.
            Log.ReadBackUnavailable(log, new LogLabel(destination.Name), exception.Message);
            return false;
        }

        if (verification.Failed.Count > 0)
        {
            RecordVerificationFailure(
                runtime, set, destination.Name, verification, sample.Count, nowMs,
                RecordFailedProof(
                    runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan, verification,
                    [.. verification.Proved, .. verification.Archived], nowMs));
            return true;
        }

        if (!verification.ProvedSomething)
        {
            // Every sampled blob was a sealed data plane this service cannot
            // open and had no signed digest on record to check it against —
            // a write-only set (FR-WOR-003) whose deltas carried none. The
            // containers held; the payloads were not examined, and claiming
            // them would be a claim nobody checked.
            return false;
        }

        RecordNewBackupProof(
            runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan,
            [.. verification.Proved, .. verification.Archived], nowMs);
        var (syncedSequence, _) = await StagingPublicationSequenceAsync(archive, cancellationToken)
            .ConfigureAwait(false);
        ledger.RecordSuccess(
            set.Id, destination.Name, outcome.Committed, nowMs, syncedSequence,
            verified: ProofOf(verification, plan.Population, syncedSequence, plan.NextCursor),
            convergedSequence: Converged(outcome, convergedAt));
        return true;
    }

    /// <summary>
    /// The rotation's samples and the newest backup's blobs beside them, each
    /// key asked once (ADR-0199).
    /// </summary>
    private static List<Replication.VerificationSample> WithNewBackup(VerificationSampler.SamplePlan plan)
    {
        var rotated = plan.Samples.Select(sample => sample.Key).ToHashSet(StringComparer.Ordinal);
        return [.. plan.Samples, .. plan.NewBackup.Where(sample => !rotated.Contains(sample.Key))];
    }

    /// <summary>
    /// The journal head a peer's push converged it at, for the ledger
    /// (FR-GC-013): none when the push was a whole copy, which it is when the
    /// peer's inventory showed this archive rolled back and the keep-set was
    /// set aside for the session.
    /// </summary>
    private static ulong? Converged(ReplicationInitiator.PushOutcome outcome, ulong? convergedAt) =>
        outcome.ConvergenceWithheld ? null : convergedAt;

    /// <summary>
    /// The wire half of the chunk tier: one challenge, one proof, over the
    /// retrieval session the read-back already holds.
    /// </summary>
    private static Replication.SealedChunkProver ChunkProverFor(PeerRetrievalClient client) =>
        async (storeKey, leafIndex, token) =>
        {
            var proof = await client.ChallengeChunkAsync(storeKey, leafIndex, token).ConfigureAwait(false);
            return new Replication.ChunkAnswer(proof.Held, proof.Leaf, proof.Path);
        };

    /// <summary>Whether the store can answer for anything under a prefix.</summary>
    /// <param name="store">The store to ask.</param>
    /// <param name="prefix">The namespace prefix.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    internal static async ValueTask<bool> HoldsAnyAsync(
        Storage.Abstractions.IObjectStore store, string prefix, CancellationToken cancellationToken)
    {
        await foreach (var _ in store
            .ListAsync(
                Storage.Abstractions.ObjectPrefix.Parse(prefix),
                new Storage.Abstractions.ListOptions { PageSizeHint = 1 },
                cancellationToken)
            .ConfigureAwait(false))
        {
            return true;
        }

        return false;
    }

    /// <summary>Runs one (set, destination) sync and records what happened.</summary>
    private static async ValueTask RunAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        ulong nowMs, bool userInitiated, CancellationToken cancellationToken)
    {
        var ledger = runtime.DestinationSync;
        var destination = runtime.Configuration.FindDestination(destinationName);
        if (destination is null)
        {
            ledger.RecordFailure(
                set.Id, destinationName, DestinationSyncState.Failed,
                $"destination '{destinationName}' is no longer declared", nowMs);
            return;
        }

        ArchiveHandle? archive;
        try
        {
            archive = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The staging archive itself refused to open — damage, or a
            // passphrase that no longer matches. The pair's row carries the
            // reason; a sync failure must never take the pass down with it.
            ledger.RecordFailure(set.Id, destinationName, DestinationSyncState.Failed, exception.Message, nowMs);
            return;
        }

        if (archive is null)
        {
            // Nothing captured yet: nothing to converge, nothing to record.
            return;
        }

        // The set gate (ADR-0029 Amendment 2): a retention apply may be
        // mutating this set's staging, and a convergence computed against a
        // moving staging archive can conspire with the trim to delete a
        // blob's last copy. The sync waits — retention passes are minutes.
        var gate = runtime.SetGate(set.Id);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A background sync moves through the destination's transfer limit
            // (NFR-PERF-013, ADR-0074), both ways; a person's never does.
            var pace = userInitiated ? null : runtime.Pacing.PaceFor(runtime.Configuration, destination);
            switch (destination.Kind)
            {
                case DestinationKind.LocalPath:
                    await CopyToLocalPathAsync(
                            runtime, set, destination, archive, nowMs, pace, userInitiated, cancellationToken)
                        .ConfigureAwait(false);
                    return;

                case DestinationKind.Peer:
                    await PushToPeerAsync(
                            runtime, set, destination, archive, nowMs, cancellationToken, pace: pace,
                            userInitiated: userInitiated)
                        .ConfigureAwait(false);
                    return;

                case DestinationKind.S3 or DestinationKind.AzureBlob:
                    await CopyToObjectStoreAsync(
                            runtime, set, destination, archive, nowMs, pace, userInitiated, cancellationToken)
                        .ConfigureAwait(false);
                    return;

                default:
                    // The reserved cloud kinds (FR-DEST-005): configuration models
                    // them, the runtime does not serve them yet.
                    ledger.RecordFailure(
                        set.Id, destinationName, DestinationSyncState.NotSupported,
                        $"destination kind '{destination.Kind}' is not yet supported", nowMs);
                    return;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Pushes the set's archive to a paired peer over the replication
    /// exchange (peer-protocol 03), driven by the hub (ADR-0034 §3) — the
    /// `sync` verb rides this same path on demand. The endpoint comes
    /// from the configuration and the key from the grant: the address book
    /// and the trust decision live in different places on purpose
    /// (FR-DEST-006, ADR-0030).
    /// </summary>
    private static async ValueTask PushToPeerAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, ulong nowMs, CancellationToken cancellationToken,
        Func<byte[], byte[]>? grantedSigner = null, ReceiptFate? receiptFate = null,
        Application.BackgroundPace? pace = null, bool userInitiated = false,
        IReadOnlyCollection<string>? retire = null)
    {
        var ledger = runtime.DestinationSync;

        // What the peer declared at an earlier push stops standing for what
        // it holds as soon as another begins, however this one ends.
        runtime.PeerDeclarations.Forget(set.Id, destination.Name);

        // Shared with the admission probe, so "declared but unreachable" is
        // one judgement worded one way rather than two that drift.
        if (!PeerAddress.TryResolve(runtime, destination, out var address, out var unreachable))
        {
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Failed, unreachable!, nowMs);
            return;
        }

        var (grants, grant, host, port) = address!;

        try
        {
            using var keypair = Protocol.PeerKeypairStore.Open(runtime.Options.StateDirectory);
            await using var connection = await Protocol.PeerTlsConnection.DialAsync(
                host, port, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            // A destination that will not prove possession is refused at
            // negotiation, before a byte crosses (04 §1, FR-VER-006): the
            // mitigation T-8 names cannot be one the defended-against party
            // declines in silence. Excusing it takes the acknowledged word in
            // the configuration.
            var session = await Protocol.PeerSessionDriver.DialAsync(
                connection, keypair, grants, grant.Identity, "fallbackplan-agent", terms: null,
                requiredFeatures: destination.RequiresVerification ? VerificationRequirement : null,
                cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            // The destination's hello carries its current terms; they are
            // adopted as the ones in force, and a narrowing is told to the
            // human before the first refusal arrives rather than after
            // (peer-protocol 05 §6).
            if (session.TheirTerms is { } offered && grants.ApplyTerms(grant.Identity, offered))
            {
                ReportTermsNarrowed(runtime, destination, offered, nowMs);
            }

            // Read before the push begins, same as the local-path copy: the
            // gate's claim is "everything at or before this sequence is
            // there" (FR-GC-009).
            var (syncedSequence, newestSnapshot) = await StagingPublicationSequenceAsync(archive, cancellationToken)
                .ConfigureAwait(false);

            // The push reads a source that holds the newest backup whole, as
            // the copy to a path or a store does (ADR-0198).
            await using var source = await SyncSource.ComposeAsync(
                runtime, set, destination, archive, syncedSequence, userInitiated, cancellationToken)
                .ConfigureAwait(false);
            if (source.Refusal is { } unreadable)
            {
                ledger.RecordBehind(set.Id, destination.Name, unreadable, nowMs);
                return;
            }

            var readFrom = source.Store!;

            // A peer under a retention policy converges like a local path
            // does (FR-GC-010): the hub computes the keep filter, pushes only
            // what it keeps, and instructs the spoke to drop the rest — when
            // the spoke offers the feature, and never past its floor.
            //
            // Three different situations end in a whole push, and they used to
            // be spelled identically: no policy is configured, the spoke does
            // not offer the retention feature, and the staging graph would not
            // walk. Only the third is a fault, and it is the one that leaves
            // the spoke holding history it was told to drop until somebody
            // repairs staging — so it is named.
            var effective = set.Destinations
                .FirstOrDefault(reference => string.Equals(reference.Ref, destination.Name, StringComparison.Ordinal))
                ?.Retention ?? set.Retention;

            // The commander signs each retention page under the reclaim key
            // (ADR-0055 §5) so the spoke can tell an authorised deletion from
            // one sent by whoever merely holds this session. A service cannot
            // derive that key, and holds it only as the grant of a collection
            // run (ADR-0055 §6) — so a pass without one instructs nothing
            // rather than sending a page the spoke will refuse whole, and
            // says why.
            var reclaimSigner = grantedSigner;
            var awaitsGrantKey = $"convergence-awaits-grant:{set.Id}:{destination.Name}";

            // A person's deletion converges a peer with no rules too, under the
            // grant (FR-GC-013). The journal head is read before the keep-set,
            // as the local-path pass reads it.
            var deletion = await PendingDeletionAsync(archive, cancellationToken).ConfigureAwait(false);

            Func<string, bool>? keeps = null;
            Func<string, bool>? vouches = null;
            var pushOnly = false;
            if ((Retention.DestinationConvergence.HasRules(effective) || deletion is not null)
                && session.Supports(Protocol.PeerSessionNegotiation.RetentionInstructionFeature))
            {
                if (reclaimSigner is null)
                {
                    if (Retention.DestinationConvergence.HasRules(effective))
                    {
                        runtime.Notices.Raise(
                            awaitsGrantKey,
                            $"destination '{destination.Name}' of set '{set.Name}' received a whole copy instead of its "
                            + "retention keep-set: a deletion instruction needs the reclaim grant a retention run "
                            + "carries (ADR-0055 §6). It converges on the next `retention --apply`.",
                            nowMs);
                    }

                    // No authority to delete, so no drop is instructed. But a
                    // whole copy must not carry what a person asked to delete
                    // to a peer that lacks it: the push leaves out what only
                    // the requested snapshots hold, and keeps everything else.
                    if (deletion is not null)
                    {
                        var (withheld, _) = await PeerKeepsAsync(
                            runtime, set, archive, new RetentionConfiguration(), nowMs,
                            runtime.Configuration.EffectiveClockSkewMargin, cancellationToken).ConfigureAwait(false);
                        keeps = withheld.Keeps;
                        pushOnly = true;
                    }
                }
                else
                {
                    var (convergence, vouched) = await PeerKeepsAsync(
                        runtime, set, archive, effective ?? new RetentionConfiguration(), nowMs,
                        runtime.Configuration.EffectiveClockSkewMargin, cancellationToken).ConfigureAwait(false);
                    keeps = convergence.Keeps;
                    vouches = vouched is null ? null : vouched.Contains;
                    ReportConvergence(
                        runtime, set, destination.Name, archive.Repository.EffectiveFormatVersion,
                        convergence.Refusal, nowMs);
                    ImplausibleCaptureNotice.Report(runtime.Notices, set, convergence.Implausible, nowMs);
                    runtime.Notices.Resolve(awaitsGrantKey, nowMs);
                }
            }

            var convergedAt = keeps is not null && !pushOnly ? deletion : null;

            // Samples are drawn from the pre-push listing under the set gate:
            // every key listed here is carried by the push that follows, so a
            // failed proof afterwards can only mean the destination's copy is
            // wrong — never that the sample raced a publication.
            //
            // The rotation resumes where the last passed challenge stopped, so
            // coverage accumulates instead of re-drawing the same objects for
            // the life of the destination (FR-VER-002). A peer keeps part of
            // its budget random: it answers the challenge itself, so a wholly
            // predictable rotation would tell it exactly which objects it can
            // afford to lose.
            var previous = ledger.Find(set.Id, destination.Name);

            // A challenge is answered by the peer and judged against bytes this
            // side reads for itself, so a source with no content plane of its
            // own can only ever challenge metadata — and a stamp drawn from
            // that population would report a verified replica while the part a
            // restore actually needs went unexamined. That is the emptiness
            // slice 3.3 found in the local-path path, arriving here by a new
            // road: a direct-ship set (ADR-0046) whose only destination is this
            // peer holds no blob anywhere else, so the sink can offer none
            // ([ADR-0058](../../docs/adr/0058-peer-write-adapter.md)).
            //
            // The pass therefore challenges nothing rather than challenging the
            // part that is cheap to hold, and says so where a human will see
            // it. A set with a local sibling is unaffected: the sink answers
            // blob reads from the sibling, which is a genuinely independent
            // copy.
            var contentSampleable = await HoldsAnyAsync(readFrom, "blobs/", cancellationToken)
                .ConfigureAwait(false);

            // The newest backup's own blobs ride with the challenge, asked
            // beside the rotation (ADR-0199 Amendment 1), where the pass can
            // challenge at all.
            var challenged = contentSampleable
                && session.Supports(Protocol.PeerSessionNegotiation.DestinationVerificationFeature);
            var newBackup = challenged
                ? NewBackupProof.Request(
                    runtime, set, destination.Name, archive, newestSnapshot, previous, NewBackupProofShareAt(destination))
                : null;
            var plan = challenged
                ? await VerificationSampler.SampleAsync(
                    readFrom, keeps, newestSnapshot, previous?.SampleCursor,
                    RotationSampleAt(destination), VerificationSampler.PeerReservoirShare,
                    Protocol.VerificationChallenge.MaximumLength, cancellationToken, newBackup: newBackup)
                    .ConfigureAwait(false)
                : new VerificationSampler.SamplePlan([], 0, previous?.SampleCursor);

            var priorSuccess = previous?.LastSuccessAt is not null;
            // The reclaim public key travels with every offer and is kept by
            // the destination at first attribution (ADR-0055 §5): read off
            // the write credential, so a set whose service cannot derive the
            // private half at all still tells its peers which key to check
            // deletion instructions against.
            var reclaimPublicKey = archive.Repository.Credential.ReclaimPublicKey.ToArray();

            // The claim public key rides the same offer (ADR-0053 §1) and
            // takes no generation: the destination records it once and never
            // replaces it, so a key that turned over would go stale with no
            // way to say so.
            var claimPublicKey = archive.Repository.Credential.ClaimPublicKey.ToArray();

            // The binding rides only to a spoke that says it verifies over one
            // (peer-protocol 02 §6): a current commander talking to an older
            // spoke signs the encoding that spoke can check, rather than having
            // every page refused. The reverse has no such accommodation and
            // must not — a spoke that accepted both encodings would be
            // accepting the replayable one.
            var sessionBinding =
                session.Supports(Protocol.PeerSessionNegotiation.SessionBoundRetentionFeature)
                    ? session.Binding
                    : default;

            // The peer as the rollback witness (ADR-0062 Amendment 1). The
            // inventory the peer declares at the start of the push names
            // every journal key it holds, so the question the local-path
            // pass asks with a listing is answered here from strings already
            // in hand: the allocator is offered the peer's head for this
            // writer and only ever rises. A rollback is the one case the
            // filter must be set aside — computed from rolled-back metadata
            // it would condemn the history the peer is keeping — and the
            // hook's answer is what sets it aside for the session.
            var attested = 0UL;
            SequenceAdoption.Adopted? ahead = null;
            IReadOnlyList<string> peerCheckpoints = [];

            // The newest backup's files at this peer (ADR-0088 Amendment 1),
            // counted from the inventory it declares and then as the push
            // sends their content.
            using var count = SyncCount.Start(runtime, set, destination.Name, archive, Owed(newestSnapshot, keeps));
            bool OnInventory(IReadOnlyCollection<string> held)
            {
                count?.Seed(held);
                attested = ObservedHead.JournalHeadOf(held, runtime.Writer);
                peerCheckpoints = ObservedHead.CheckpointsAmong(held);
                ahead = archive.Sequence.AdoptObservedHead(attested) as SequenceAdoption.Adopted;
                return ahead is null;
            }

            // The wire is what the limit governs: every byte of the push and
            // the challenge crosses the peer's link, and nothing else here
            // does. The session outlives the wrapper, so it is left open.
            await using var wire = pace is null
                ? null
                : new Application.PacedStream(session.Stream, pace, leaveOpen: true);
            var outcome = await ReplicationInitiator.PushAndConvergeAsync(
                readFrom, archive.Repository.RepositoryId.ToArray(), (Stream?)wire ?? session.Stream, keeps,
                cancellationToken,
                reclaimPublicKey, reclaimSigner,
                session.Supports(Protocol.PeerSessionNegotiation.PartialObjectResumeFeature),
                runtime.LoggerFor(typeof(ReplicationInitiator)),
                sessionBinding,
                claimPublicKey,
                OnInventory,
                new ReplicationInitiator.ReceiptExpectation(
                    grant.Identity, session.Binding, keypair.Identity.PublicKey.ToArray()),
                pushOnly,
                count is null ? null : count.Holds,
                session.Supports(Protocol.PeerSessionNegotiation.RetentionInstructionFeature) ? retire : null,
                count is null ? null : count.Withholds,
                vouches)
                .ConfigureAwait(false);

            // The receipt is dealt with before anything else is judged: the
            // deletion it attests has already happened, whatever the rest of
            // this pass concludes (ADR-0063).
            RecordReceipt(runtime, set, destination, outcome, receiptFate, nowMs);
            RecordReplicationReceipt(runtime, set, destination, outcome, ledger, nowMs);
            KeepDeclaredBlobs(runtime, set, destination, outcome);

            // A checkpoint draws its number after the run's delta, so a state
            // directory imaged between the two has neither the checkpoint nor
            // its number, and the peer's journal keys stop below it. The
            // inventory names the checkpoint by a key that names no writer;
            // its prefix, read over the retrieval session, says whose number
            // it is (ADR-0008 Amendment 6). Nothing deletes a checkpoint, so
            // an archive that is not behind lacks none and no session is
            // dialled, and nor is one for a checkpoint whose prefix an
            // earlier pass read at this peer (Amendment 7). The keep filter
            // judges blobs and snapshots alone, so a checkpoint the archive
            // lacks put nothing at the peer at risk in the push it rode.
            var lacked = await ObservedHead.CheckpointsLackedAsync(peerCheckpoints, archive.Store, cancellationToken)
                .ConfigureAwait(false);
            var read = archive.CheckpointPrefixesAt(destination.Id);
            if (read.Unread(lacked).Count > 0)
            {
                await ReadPeerCheckpointsAsync(runtime, set, destination, archive, lacked, read, pace, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (read.HeadOf(lacked, runtime.Writer) is var drew && drew > attested)
            {
                attested = drew;
                if (archive.Sequence.AdoptObservedHead(attested) is SequenceAdoption.Adopted raised)
                {
                    ahead = raised;
                }
            }

            // The heal, for a set whose archive is behind the peer: over the
            // retrieval session, dialled only for this, and keyed on the
            // metadata plane so a heal that failed is retried on every pass
            // until it succeeds. A staging set gets its content back too —
            // the closure of the history it lacks, one chunk in memory at a
            // time — because the peer keeps what staging no longer lists
            // (ADR-0034 §6), and a heal is exactly reading it back.
            ServiceRuntime.HealOutcome? heal = null;
            if (attested > await ObservedHead.JournalHeadAsync(archive.Store, runtime.Writer, cancellationToken)
                    .ConfigureAwait(false))
            {
                heal = await HealFromPeerAsync(runtime, set, destination, archive, pace, cancellationToken)
                    .ConfigureAwait(false);
                LogHeal(runtime, set, destination, archive, heal);
            }

            if (ahead is not null)
            {
                ReportDestinationAhead(
                    runtime, set, destination.Name, ahead, staging: archive.ShipSink is null, heal, nowMs,
                    peer: true);
            }

            if (heal?.Failure is { } peerHealFailure)
            {
                ledger.RecordFailure(
                    set.Id, destination.Name, DestinationSyncState.Failed,
                    HealFailureForLedger(archive, peerHealFailure), nowMs);
                return;
            }

            ReportShortfall(
                runtime, set, destination.Name, priorSuccess, replicaRootMissing: false,
                outcome.HeldAtStart, outcome.Committed, nowMs);
            ReportHeadroom(runtime, destination, session.TheirTerms?.QuotaBytes ?? 0, outcome.Headroom, nowMs);

            // A key a deep sweep found damaged at this peer, which the peer
            // did not declare holding when this push began, has been removed
            // there — the remedy the finding named — and this push sent it
            // again whole if the peer is still owed it. Either way the damage
            // is no longer held there (ADR-0035 Amendment 2).
            if (ledger.Find(set.Id, destination.Name)?.DamagedKeys is { Count: > 0 } damagedHere
                && outcome.HeldKeys is { } declared)
            {
                var gone = damagedHere.Where(key => !declared.Contains(key)).ToList();
                if (gone.Count > 0)
                {
                    ledger.RecordDamage(set.Id, destination.Name, unrepaired: [], gone, nowMs);
                }
            }

            // The repair sync's half at a peer (ADR-0100). A key it still
            // declares is still the damaged object: found when no copy here
            // was sound, by a restore that read around it, or while the peer
            // took no repair. Each sync offers it a copy proven sound here,
            // which the peer takes only where its own check of its copy agrees,
            // and which is proven again where it landed before it is cleared.
            // Offered first and read only after, so a key the peer refuses
            // costs its link the offer and nothing more.
            if (ledger.Find(set.Id, destination.Name)?.DamagedKeys is { Count: > 0 } stillHeld
                && session.Supports(Protocol.PeerSessionNegotiation.ReplicaRepairFeature))
            {
                await using var repairer = ReplicaRepairer.ForPeer(runtime, set, destination.Name, archive, userInitiated);
                await using var target = new PeerRepairTarget(
                    runtime, destination, archive.Repository.RepositoryId.ToArray(), pace, landed: null);
                var repairs = await repairer.RepairAsync(target, stillHeld, cancellationToken).ConfigureAwait(false);
                var resolved = repairs.Where(repair => repair.Repaired || repair.Gone).Select(repair => repair.Key).ToList();
                if (resolved.Count > 0)
                {
                    ledger.RecordDamage(set.Id, destination.Name, unrepaired: [], resolved, nowMs);
                }
            }

            if (LeftShort(runtime, set, destination.Name, count, nowMs))
            {
                return;
            }

            var samples = WithNewBackup(plan);
            if (samples.Count > 0)
            {
                // Challenges ride after the acknowledgement and after any
                // retention exchange (peer-protocol 04 §1): what this proves
                // is what the session leaves behind, not what it deletes.
                var verification = await ReplicationInitiator.ChallengeAsync(
                    readFrom, archive.Repository.RepositoryId.ToArray(), (Stream?)wire ?? session.Stream,
                    samples,
                    cancellationToken).ConfigureAwait(false);
                if (verification.Failed.Count > 0)
                {
                    RecordVerificationFailure(
                        runtime, set, destination.Name, verification, samples.Count, nowMs,
                        RecordFailedProof(
                            runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan, verification,
                            verification.Proved, nowMs));
                    return;
                }

                RecordNewBackupProof(
                    runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan, verification.Proved, nowMs);

                // A pass that proved nothing — every sample skipped because
                // staging could not read its own ground truth — is not a
                // destination fault, so the sync stands; but it is not proof
                // either, so it carries no stamp and the trim gate stays shut
                // until one does.
                ledger.RecordSuccess(
                    set.Id, destination.Name, outcome.Committed, nowMs, syncedSequence,
                    verified: ProofOf(verification, plan.Population, syncedSequence, plan.NextCursor),
                    convergedSequence: Converged(outcome, convergedAt));
                return;
            }

            // No ground truth to challenge against, but the replica can be
            // opened where it sits (ADR-0058 §8): a record read back through
            // the retrieval session authenticates under the repository's own
            // key, which this peer has never held, so nothing here needs a
            // second copy. This is the whole of a peer-only direct-ship set's
            // proof, and without it such a set is never checked at all.
            if (!contentSampleable)
            {
                if (session.Supports(Protocol.PeerSessionNegotiation.RetrievalFeature)
                    && await ReadBackAsync(
                            runtime, set, destination, archive, outcome, newestSnapshot, nowMs, pace, cancellationToken,
                            convergedAt)
                        .ConfigureAwait(false))
                {
                    return;
                }

                // The read-back is this set's only route to a proof, so a peer
                // that will not serve it — or that could not be reached to try
                // — leaves the content unexamined. Said where a human will see
                // it, because the alternative is a set that is quietly never
                // checked and looks no different from one that is.
                runtime.Notices.Raise(
                    $"content-unverifiable:{set.Id}:{destination.Name}",
                    $"Set '{set.Name}' keeps its file content only at peer '{destination.Name}', and that "
                    + "peer would not serve the read-back this installation uses to prove it — so the "
                    + "content is unchecked. The replica is whole and restores; what is missing is the "
                    + "proof. Upgrade that peer, or add a second destination.",
                    nowMs);
            }

            // Excused from proving (04 §1's acknowledged opt-out), or nothing
            // eligible to sample: the sync stands, unproven, and says so.
            ledger.RecordSuccess(
                set.Id, destination.Name, outcome.Committed, nowMs, syncedSequence,
                convergedSequence: Converged(outcome, convergedAt));
        }
        catch (Protocol.PeerProtocolException refusal)
        {
            var (state, line) = PeerRefused(runtime, set, destination, refusal, nowMs);
            ledger.RecordFailure(set.Id, destination.Name, state, line, nowMs);
        }
        catch (Exception exception) when (exception
            is System.Net.Sockets.SocketException or IOException or System.Security.Authentication.AuthenticationException)
        {
            // Could not be reached: the gap closes itself when the peer
            // returns (FR-DEST-003).
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Unavailable, exception.Message, nowMs);
        }
    }

    /// <summary>
    /// The archive's highest snapshot publication sequence — the
    /// replication gate's currency (FR-GC-009) — and the store key of the
    /// snapshot carrying it, which every verification sample includes so the
    /// newest recovery point is the best-verified one (FR-VER-002). Read
    /// from the standalone snapshot records' cleartext counters: the one
    /// per-publication monotonic a single-writer archive has — staging or
    /// direct-ship — needing no keys and no catalogue.
    /// </summary>
    /// <summary>
    /// The keep-set rendering of a destination whose policy keeps everything.
    /// </summary>
    /// <remarks>
    /// A value rather than null, because the ledger reads null as "this pass
    /// computed none" and carries the last one forward (ADR-0056). Keeping
    /// everything is a keep-set, and a destination whose policy is removed has
    /// to be able to say so.
    /// </remarks>
    private const string KeepsEverything = "keeps-all";

    /// <summary>What a pass held beside a restore folds into its keep fingerprint (ADR-0172 Amendment 4).</summary>
    private const string HeldBesideARestore = "held-beside-a-restore";

    /// <summary>
    /// Whether a person's deletion is pending in the set's archive
    /// (FR-GC-013), and if so the archive's journal head now: the point a
    /// converge that starts after this began at, which the ledger records so
    /// the replication gate can tell a copy brought in line since the request
    /// from one that was not. Null when nothing is requested.
    /// </summary>
    /// <summary>
    /// A peer's keep-set under <paramref name="policy"/>. A direct-ship set's
    /// archive lists no blob outside a run, so its walk reads where the
    /// catalogue places each record, through the archive as a reader sees it,
    /// and the keep-set keeps every blob the catalogue places what it reaches
    /// in (ADR-0232 §3). A staging archive lists all it holds.
    /// </summary>
    /// <returns>
    /// The keep-set, and for a direct-ship set that names no local path the
    /// key of every blob its catalogue places something in, which the peer
    /// may drop beside what this machine lists (ADR-0232 Amendment 6); null
    /// for any other set.
    /// </returns>
    private static async ValueTask<(Retention.ConvergencePlan Plan, HashSet<string>? Vouched)> PeerKeepsAsync(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        ArchiveHandle archive,
        RetentionConfiguration policy,
        ulong nowMs,
        TimeSpan clockSkewMargin,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds((long)nowMs);
        if (archive.ShipSink is not { } sink)
        {
            return (await Retention.DestinationConvergence.ComputeKeepsAsync(
                archive.Store, archive.Repository, policy, now, cancellationToken, clockSkewMargin)
                .ConfigureAwait(false), null);
        }

        // A connection of the pass's own: the set's backup may be writing
        // through the archive's (ADR-0010 Amendment 5).
        using var catalogue = archive.OpenReadCatalogue();

        // Read before the keep-set: a blob a backup lands after this read is
        // not vouched for, so the keep-set never judges less than is vouched.
        var vouched = DestinationShipSink.NamesNoLocalPath(runtime.Configuration, set)
            ? VouchedBlobKeys(catalogue, archive)
            : null;
        var plan = await Retention.DestinationConvergence.ComputeKeepsAsync(
            archive.Store, archive.Repository, policy, now, cancellationToken, clockSkewMargin,
            everyLocation: catalogue.LiveLocations,
            locationSource: catalogue.WinningLocation,
            readFrom: sink.ForReading()).ConfigureAwait(false);
        return (plan, vouched);
    }

    /// <summary>
    /// The key of every blob the catalogue places something in, under both
    /// classes, as the keep-set keeps a location's blob: a location names no
    /// class, and a blob is held under one key or the other, never both.
    /// </summary>
    private static HashSet<string> VouchedBlobKeys(Repository.Catalogue.Catalogue catalogue, ArchiveHandle archive)
    {
        using var deriver = new Repository.Crypto.StoreBlobKeyDeriver(archive.Repository.Keys.KeyIdKey);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var blob in catalogue.LocatedBlobKeys())
        {
            var storeBlobKey = blob.StoreBlobKey ?? deriver.Derive(blob.BlobId);
            keys.Add(Repository.Packing.BlobStoreKeys.ForBlob(Domain.BlobClass.Data, storeBlobKey).Value);
            keys.Add(Repository.Packing.BlobStoreKeys.ForBlob(Domain.BlobClass.Metadata, storeBlobKey).Value);
        }

        return keys;
    }

    private static async ValueTask<ulong?> PendingDeletionAsync(ArchiveHandle archive, CancellationToken cancellationToken)
    {
        var requests = await Retention.SnapshotDeletion.ReadRequestsAsync(archive.Store, archive.Repository, cancellationToken)
            .ConfigureAwait(false);
        return requests.Count == 0
            ? null
            : await Retention.SnapshotDeletion.PublicationSequenceAsync(archive.Store, archive.Repository, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>
    /// Whether <paramref name="set"/>'s staging archive is still on disk: a
    /// direct-ship set keeps it as the read-only seed of its migration until
    /// retirement (ADR-0046 §3).
    /// </summary>
    internal static bool StagingRemains(ServiceRuntime runtime, BackupSetConfiguration set) =>
        File.Exists(Path.Combine(runtime.ArchivePath(set.Id), Repository.RepositoryLifecycle.DescriptorKey.Value));

    private static async ValueTask<(ulong Sequence, string? NewestSnapshotKey)> StagingPublicationSequenceAsync(
        ArchiveHandle archive, CancellationToken cancellationToken)
    {
        var survey = await PublicationSurveyAsync(archive.Store, cancellationToken).ConfigureAwait(false);
        return (survey.Sequence, survey.NewestSnapshotKey);
    }

    /// <summary>
    /// What a repository's snapshot objects say about its publication head,
    /// read from the standalone record framing alone — no key involved: the
    /// highest counter, which object carries it, and how many there are.
    /// The ledger's synced watermark is seeded from it, and archive
    /// discovery (ADR-0061) reports it.
    /// </summary>
    internal static async ValueTask<(ulong Sequence, string? NewestSnapshotKey, int SnapshotObjects)> PublicationSurveyAsync(
        Storage.Abstractions.IObjectStore store, CancellationToken cancellationToken)
    {
        var highest = 0UL;
        string? newestKey = null;
        var objects = 0;
        await foreach (var entry in store.ListAsync(
            Storage.Abstractions.ObjectPrefix.Parse("snapshots/"),
            Storage.Abstractions.ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            objects++;
            using var read = await store.OpenReadAsync(entry.Key, range: null, cancellationToken)
                .ConfigureAwait(false);
            if (read.Outcome != Storage.Abstractions.OpenReadOutcome.Found)
            {
                continue;
            }

            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            try
            {
                var counter = Repository.Format.Records.StandaloneRecordFraming.Parse(memory.ToArray()).Counter;
                if (newestKey is null || counter > highest)
                {
                    highest = Math.Max(highest, counter);
                    newestKey = entry.Key.Value;
                }
            }
            catch (FormatException)
            {
                // An unparseable snapshot object claims nothing here; the
                // collector's survey will veto deletion over it anyway.
            }
        }

        return (highest, newestKey, objects);
    }

    /// <summary>
    /// The snapshot a pass carries, where the destination is owed it: a keep
    /// filter that drops the newest backup, as a person's deletion of it
    /// does, leaves the destination nothing of it to hold.
    /// </summary>
    private static string? Owed(string? newestSnapshot, Func<string, bool>? keeps) =>
        newestSnapshot is not null && (keeps is null || keeps(newestSnapshot)) ? newestSnapshot : null;

    /// <summary>
    /// Records a pass that leaves its destination short of the backup it
    /// carried as failed, its watermark where the last whole pass left it
    /// (ADR-0198 Amendment 2). A copy carries only what its source lists, so
    /// a source short of a blob leaves the destination short of it, and the
    /// watermark would otherwise let staging drop a backup the destination
    /// cannot restore (FR-GC-009).
    /// </summary>
    /// <returns>Whether the pass was recorded failed for it.</returns>
    private static bool LeftShort(
        ServiceRuntime runtime, BackupSetConfiguration set, string destination, SyncCount? count, ulong nowMs)
    {
        if (count?.Shortfall() is not { } shortfall)
        {
            return false;
        }

        var (lacking, first) = count.Lacking;
        var log = runtime.LoggerFor(typeof(FanOut));
        Log.SyncLeftShort(log, new LogLabel(set.Name), new LogLabel(destination), lacking, new LogLabel(first ?? string.Empty));
        runtime.DestinationSync.RecordFailure(set.Id, destination, DestinationSyncState.Failed, shortfall, nowMs);
        return true;
    }

    private static async ValueTask CopyToLocalPathAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, ulong nowMs, Application.BackgroundPace? pace, bool userInitiated,
        CancellationToken cancellationToken)
    {
        var ledger = runtime.DestinationSync;

        // A declaration the product itself calls defective (a relative path,
        // hand-edited into the file) must not reach Directory.Exists and
        // Path.Combine below — those resolve against the process working
        // directory, which is how a replica tree once appeared beside the
        // logs. Failed rather than Unavailable: this needs a person to fix
        // the declaration, not a retry.
        if (destination.AddressDefect is { } addressDefect)
        {
            ledger.RecordFailure(set.Id, destination.Name, DestinationSyncState.Failed, addressDefect, nowMs);
            return;
        }

        if (!Directory.Exists(destination.Path))
        {
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Unavailable,
                $"destination path '{destination.Path}' does not exist", nowMs);
            return;
        }

        try
        {
            // The archive lands under its repository id, the same shape a peer
            // responder gives replicas — the destination directory can hold
            // several sets' archives side by side, each independently
            // restorable by pointing the recovery tool at it.
            var replicaRoot = Path.Combine(destination.Path!, archive.Repository.RepositoryId.ToString());

            // Asked BEFORE the directory is created, which is the only moment
            // the answer exists. A replica root that has gone since a recorded
            // success is unambiguous loss — and it catches the case
            // Directory.Exists on the parent cannot: a different drive mounted
            // at the same point, where the destination path is present and the
            // archive under it is somebody else's.
            var replicaRootMissing = !Directory.Exists(replicaRoot);
            Directory.CreateDirectory(replicaRoot);

            // Paced for a background sync, both ways: the copy's writes and the
            // read-back's reads are the bytes the destination's limit governs.
            Storage.Abstractions.IObjectStore replica = new LocalFileSystemObjectStore(replicaRoot);
            replica = runtime.Options.ReplicaStoreDecorator?.Invoke(destination.Name, replica) ?? replica;
            await CopyToReplicaAsync(
                    runtime, set, destination, archive,
                    PacedObjectStore.Over(replica, pace),
                    replicaRootMissing,
                    () => DestinationCapacity.FloorShortfall(replicaRoot, AvailableBytesOn(replicaRoot)),
                    nowMs, userInitiated, cancellationToken)
                .ConfigureAwait(false);
            ResolveQuotaNoticeOnceInSync(runtime, set, destination, nowMs);
        }
        catch (Storage.Abstractions.StoreUnavailableException unavailable)
        {
            // A drive that filled part way through, as the floor turns one
            // away before a copy starts: a gap that closes itself once room
            // is made (FR-QUOTA-001).
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Unavailable, unavailable.Message, nowMs);
        }
        catch (Storage.Abstractions.StoreQuotaExceededException quota)
        {
            RecordQuotaRefusal(runtime, set, destination, quota, nowMs);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Failed, exception.Message, nowMs);
        }
    }

    /// <summary>
    /// Copies the set's archive to an object-store destination, an
    /// S3-compatible bucket (ADR-0091) or an Azure Blob container (ADR-0093):
    /// the local path's sync over the provider's store, under the
    /// destination's prefix and the repository's id. What differs is only
    /// what a store cannot be asked: whether a directory exists, which is
    /// whether the prefix holds anything; and how much room is left, which a
    /// store does not say and does not run out of the way a disk does.
    /// </summary>
    /// <remarks>
    /// A store that does not answer is <see cref="DestinationSyncState.Unavailable"/>,
    /// a gap that closes itself (FR-DEST-003). A store that answers and refuses
    /// — a signature, a bucket or container that is not there — is failed,
    /// because waiting does not change its answer; so is a destination with no
    /// credential stored, or one whose shared access signature has lapsed,
    /// which is sent nothing.
    /// </remarks>
    private static async ValueTask CopyToObjectStoreAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, ulong nowMs, Application.BackgroundPace? pace, bool userInitiated,
        CancellationToken cancellationToken)
    {
        var ledger = runtime.DestinationSync;

        Storage.Abstractions.IPrefixedObjectStore? store;
        string? refusal;
        try
        {
            store = StoreComposition.OpenObjectStore(
                runtime, destination, archive.Repository.RepositoryId.ToString(), out refusal);
        }
        catch (Domain.ClientStateException damaged)
        {
            ledger.RecordFailure(set.Id, destination.Name, DestinationSyncState.Failed, damaged.Message, nowMs);
            return;
        }

        if (store is null)
        {
            ledger.RecordFailure(set.Id, destination.Name, DestinationSyncState.Failed, refusal!, nowMs);
            return;
        }

        try
        {
            var replicaRootMissing = !await HoldsAnyAsync(store, string.Empty, cancellationToken).ConfigureAwait(false);
            await CopyToReplicaAsync(
                    runtime, set, destination, archive, PacedObjectStore.Over(store, pace), replicaRootMissing,
                    shortOfSpace: null, nowMs, userInitiated, cancellationToken)
                .ConfigureAwait(false);
            await LookAtMetadataAsync(runtime, set, destination.Name, store, nowMs, cancellationToken).ConfigureAwait(false);
            ResolveQuotaNoticeOnceInSync(runtime, set, destination, nowMs);
        }
        catch (Storage.Abstractions.StoreUnavailableException unavailable)
        {
            // Not reached, too busy to serve, or out of room: each a gap that
            // closes itself when the store recovers (FR-DEST-003), told apart
            // by what the message says a person can do (FR-QUOTA-001).
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Unavailable, unavailable.Message, nowMs);
        }
        catch (Storage.Abstractions.StoreQuotaExceededException quota)
        {
            RecordQuotaRefusal(runtime, set, destination, quota, nowMs);
        }
        catch (IOException exception)
        {
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Failed, exception.Message, nowMs);
        }
    }

    /// <summary>The notice a destination's refusal under a quota raises, one a destination.</summary>
    private static string QuotaNoticeKey(DestinationConfiguration destination) => $"quota-exceeded:{destination.Name}";

    /// <summary>
    /// A destination refused the set's objects under a quota, an object
    /// store's or the volume's under a local one: a limit its owner set,
    /// which holds until a person raises it or keeps less there. A failure,
    /// with a notice for that person, as a peer's refused terms are
    /// (FR-QUOTA-001).
    /// </summary>
    private static void RecordQuotaRefusal(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        Storage.Abstractions.StoreQuotaExceededException quota, ulong nowMs)
    {
        runtime.DestinationSync.RecordFailure(set.Id, destination.Name, DestinationSyncState.Failed, quota.Message, nowMs);
        runtime.Notices.Raise(
            QuotaNoticeKey(destination),
            $"Destination '{destination.Name}' refused set '{set.Name}': {quota.Message}",
            nowMs);
    }

    /// <summary>
    /// The store took this set's objects again: a quota it refused them under
    /// has been raised, or room made beneath it, so its notice is resolved.
    /// </summary>
    private static void ResolveQuotaNoticeOnceInSync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination, ulong nowMs)
    {
        if (runtime.DestinationSync.Find(set.Id, destination.Name) is { State: DestinationSyncState.InSync })
        {
            runtime.Notices.Resolve(QuotaNoticeKey(destination), nowMs);
        }
    }

    /// <summary>
    /// Asks an object store whether it holds the replica's format only in an
    /// archival tier, and the object last found so, if another (FR-DEST-020,
    /// ADR-0112): a head each. The format is the first object any opening of
    /// the replica reads and the oldest it holds, so the first a lifecycle rule
    /// that moves objects past an age moves.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set.</param>
    /// <param name="destinationName">The destination.</param>
    /// <param name="store">The replica's store.</param>
    /// <param name="nowMs">The clock.</param>
    /// <param name="cancellationToken">Cancels the heads.</param>
    private static async ValueTask LookAtMetadataAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, Storage.Abstractions.IObjectStore store,
        ulong nowMs, CancellationToken cancellationToken)
    {
        var ledger = runtime.DestinationSync;
        var format = Repository.RepositoryLifecycle.DescriptorKey.Value;
        string[] keys = ledger.Find(set.Id, destinationName)?.MetadataArchivedKey is { } standing && standing != format
            ? [standing, format]
            : [format];
        try
        {
            DestinationSyncRecord? row = null;
            foreach (var key in keys)
            {
                var head = await store.GetMetadataAsync(Storage.Abstractions.ObjectKey.Parse(key), cancellationToken)
                    .ConfigureAwait(false);
                row = head.Metadata is { Archived: true }
                    ? ledger.RecordMetadataArchived(set.Id, destinationName, key, nowMs)
                    : ledger.RecordMetadataServed(set.Id, destinationName, key, nowMs);
            }

            ArchivedMetadataNotice.Reflect(runtime, set, destinationName, row!, nowMs);
        }
        catch (IOException)
        {
            // The copy has landed: a store that did not answer the look leaves
            // what was recorded as it stood, and the next pass asks again.
        }
    }

    /// <summary>
    /// Brings one replica level with the set's archive and proves it, over
    /// whatever store holds it (ADR-0012 Amendment 2): the heal from a
    /// destination that is ahead, the keep-set a retention policy or a
    /// person's deletion gives it, the copy or the converge, the repair of
    /// what a sweep found damaged, and a sample read back before the pair is
    /// called in sync. A local path and an object store are this one pass
    /// behind their own opening.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set.</param>
    /// <param name="destination">The destination.</param>
    /// <param name="archive">The set's archive.</param>
    /// <param name="replica">The replica's store, paced as the caller decided.</param>
    /// <param name="replicaRootMissing">Whether the replica held nothing when the pass began.</param>
    /// <param name="shortOfSpace">Why the destination has no room for the copy, or null; none for a store that cannot say.</param>
    /// <param name="nowMs">The clock.</param>
    /// <param name="userInitiated">Whether a person is waiting.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    private static async ValueTask CopyToReplicaAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, Storage.Abstractions.IObjectStore replica, bool replicaRootMissing,
        Func<string?>? shortOfSpace, ulong nowMs, bool userInitiated, CancellationToken cancellationToken)
    {
        var ledger = runtime.DestinationSync;

        // Read before this pass writes over it: "did we believe this
        // destination held our data a moment ago" is the question the
        // shortfall check rests on, and the rotation cursor below is the
        // other half of the same before-picture.
        var previous = ledger.Find(set.Id, destination.Name);
        var priorSuccess = previous?.LastSuccessAt is not null;

        // The destination as the rollback witness (ADR-0062). A state
        // directory restored from an older copy rolls the catalogue, the
        // sequence file, this ledger and a direct-ship set's metadata
        // store back together, so nothing local can notice — but the
        // destination still holds what was published, and its journal
        // keys carry this writer's sequence in the clear, as does the
        // prefix of a checkpoint the archive lacks (ADR-0008 Amendment 5).
        // The allocator is the detector: numbers are handed out before
        // anything is written, so a destination attesting a number the
        // writer has not yet allocated is a rollback of the allocation
        // state and nothing else. Per writer, so a second device writing
        // the same repository never reads as this one's rollback. Asked
        // before the gate below, which reads a ledger that rolled back too.
        var rolledBack = false;
        if (!replicaRootMissing)
        {
            var attested = await ObservedHead.WitnessHeadAsync(
                replica, archive.Store, runtime.Writer, archive.CheckpointPrefixesAt(destination.Id), cancellationToken)
                .ConfigureAwait(false);
            var ahead = archive.Sequence.AdoptObservedHead(attested) as SequenceAdoption.Adopted;
            rolledBack = ahead is not null;

            // The heal: the destination's metadata copied back — and,
            // for a staging set, the content the newer history needs,
            // blobs before the manifests that reference them — the
            // catalogue rebuilt in place, the writer moved past what the
            // healed archive attests. Triggered by the metadata plane
            // rather than by the allocator, so a heal that failed is
            // retried on every pass until it succeeds — the sequence
            // moved durably the first time and would never ask again.
            // It runs before the keep-set is computed, which is what
            // keeps a converging pass from trimming the destination to a
            // history the archive has not yet got back (ADR-0062
            // Amendment 2).
            ServiceRuntime.HealOutcome? heal = null;
            if (attested > await ObservedHead.JournalHeadAsync(archive.Store, runtime.Writer, cancellationToken)
                    .ConfigureAwait(false))
            {
                heal = await runtime.HealFromDestinationAsync(set.Id, archive, replica, cancellationToken)
                    .ConfigureAwait(false);
                LogHeal(runtime, set, destination, archive, heal);
            }

            if (ahead is not null)
            {
                ReportDestinationAhead(
                    runtime, set, destination.Name, ahead, staging: archive.ShipSink is null, heal, nowMs,
                    peer: false);
            }

            if (heal?.Failure is { } healFailure)
            {
                // Nothing at the destination is touched and the ledger is
                // not advanced: the next pass finds the archive still
                // behind and heals again.
                ledger.RecordFailure(
                    set.Id, destination.Name, DestinationSyncState.Failed,
                    HealFailureForLedger(archive, healFailure), nowMs);
                return;
            }
        }

        // The sequence is read BEFORE the copy starts — and after the
        // heal, so it is the healed archive's: a success then proves the
        // destination holds everything published at or before it, which
        // is what the replication gate compares snapshots to (FR-GC-009).
        // A snapshot publishing mid-copy may or may not have crossed, so
        // the claim stops at the pre-copy sequence.
        var (syncedSequence, newestSnapshot) = await StagingPublicationSequenceAsync(archive, cancellationToken)
            .ConfigureAwait(false);

        // Filling a destination volume to zero is a harm to the machine,
        // not just to this backup: logs stop, temp files fail, and on the
        // source's own volume the next capture cannot even stage. The copy
        // is held off before it starts rather than after it has taken the
        // last of the space.
        if (shortOfSpace?.Invoke() is { } shortfall)
        {
            // Unavailable, not Failed: deleting something frees the space
            // and the next pass simply succeeds (FR-DEST-003). Nothing
            // here needs a human's decision, only room.
            ledger.RecordFailure(
                set.Id, destination.Name, DestinationSyncState.Unavailable, shortfall, nowMs);
            return;
        }

        // A destination under a retention policy holds exactly its
        // keep-set's closure, converged in one operation with the copy so
        // fan-out and retention cannot disagree (FR-GC-010). One without a
        // policy gets the conservative whole copy — and so does a pass
        // whose staging graph will not walk, but that second case is a
        // fault rather than a choice and now says so.
        var effective = set.Destinations
            .FirstOrDefault(reference => string.Equals(reference.Ref, destination.Name, StringComparison.Ordinal))
            ?.Retention ?? set.Retention;
        Func<string, bool>? keeps = null;

        // "Keeps everything" is a keep-set and has a rendering of its own:
        // null would mean "nobody computed one", which is what the ledger
        // carries forward rather than compares (ADR-0056).
        // A keep-set computed from rolled-back metadata would converge
        // the destination down to the history the rollback can see,
        // deleting the newest backup from the only place that holds it.
        // The detecting pass therefore keeps everything: CopyAsync never
        // deletes, only ConvergeAsync does, and no keeps means no
        // converge (and no spares, which only a keep-set needs).
        var keepFingerprint = KeepsEverything;

        // A person's deletion converges a destination with no rules too
        // (FR-GC-013): its whole copy would otherwise keep the snapshot,
        // and staging holds the snapshot until every copy has let it go.
        // With no rule the keep-set is everything but what was requested.
        // The journal head is read before the keep-set, so the converge
        // recorded below began after every request it was computed from.
        var deletion = rolledBack ? null : await PendingDeletionAsync(archive, cancellationToken).ConfigureAwait(false);
        if (!rolledBack && (Retention.DestinationConvergence.HasRules(effective) || deletion is not null))
        {
            var convergence = await Retention.DestinationConvergence.ComputeKeepsAsync(
                archive.Store, archive.Repository, effective ?? new RetentionConfiguration(),
                DateTimeOffset.FromUnixTimeMilliseconds((long)nowMs), cancellationToken,
                runtime.Configuration.EffectiveClockSkewMargin).ConfigureAwait(false);
            keeps = convergence.Keeps;
            keepFingerprint = convergence.Fingerprint ?? KeepsEverything;
            ReportConvergence(
                runtime, set, destination.Name, archive.Repository.EffectiveFormatVersion,
                convergence.Refusal, nowMs);
            ImplausibleCaptureNotice.Report(runtime.Notices, set, convergence.Implausible, nowMs);
        }

        var convergedAt = keeps is not null ? deletion : null;

        // What this pass has to do, decided before it reads anything
        // (ADR-0056). A pair the last pass left level, with nothing
        // published since and its keep-set unmoved, is one this pass can
        // answer from what that pass wrote down — and the reading-through
        // it wrote down expires, so the answer cannot go stale for ever.
        // A migrating direct-ship set keeps its staging archive until
        // retirement, and the ledger cannot speak for the history only
        // that archive holds: its runs record success for what they
        // shipped (ADR-0046 §3). Until the archive is gone, every pass
        // reads through — which is what seeds the destination and what
        // lets retirement establish that nothing would be lost.
        var stagingRemains = archive.ShipSink is not null && StagingRemains(runtime, set);

        // The gate's ledger rolled back with everything else, so its
        // "nothing to look at" would be the rollback's own opinion of
        // itself: a detecting pass reads through.
        var scope = rolledBack
            ? SyncScope.Reconcile
            : ReconciliationGate.Decide(
                previous, syncedSequence, keepFingerprint, nowMs,
                ReconciliationGate.DefaultIntervalMilliseconds, stagingRemains);

        // Samples come from the pre-copy listing, filtered like the copy
        // itself: everything sampled is carried by the copy below, so a
        // mismatch afterwards is the replica's fault, never a race with a
        // publication that had not crossed yet.
        //
        // The rotation resumes after the last passed challenge, so
        // coverage accumulates across syncs (FR-VER-002). A local path takes
        // no reservoir share: this hub reads the replica's bytes off its own
        // disk, so there is nobody on the other side who could arrange to
        // hold only the objects it expects to be asked about. A store at a
        // provider has somebody on the other side, and the rotation is
        // predictable from what was asked before, so it takes the peer's
        // share drawn at random from the whole set (ADR-0091).
        //
        // A pass that skips carries nothing, and one since the last
        // reconciliation may not have found a stray the catch-all phase holds:
        // neither may be asked about what only a reconciling pass carries.
        var copyScope = scope == SyncScope.Reconcile ? CopyScope.Reconcile : CopyScope.Incremental;

        // A copy whose source lacks blobs would carry snapshots without them
        // and claim them all (ADR-0198): it reads a source that holds the
        // newest backup whole, a peer's over the retrieval session if that is
        // the only one, or does not start.
        await using var source = scope == SyncScope.Skip
            ? null
            : await SyncSource.ComposeAsync(
                runtime, set, destination, archive, syncedSequence, userInitiated, cancellationToken, replica)
                .ConfigureAwait(false);
        if (source?.Refusal is { } unreadable)
        {
            ledger.RecordBehind(set.Id, destination.Name, unreadable, nowMs);
            return;
        }

        var readFrom = source?.Store ?? archive.Store;

        // A destination brought current from the metadata here holds blobs
        // nothing here copies, so nothing here can stand as their proof.
        // Otherwise the newest backup's own blobs are asked about beside the
        // rotation, those it needs that the backup last proven there did not
        // (ADR-0199), found by name in the listing the rotation reads.
        var newBackup = source is { ProvesContent: false }
            ? null
            : NewBackupProof.Request(
                runtime, set, destination.Name, archive, newestSnapshot, previous, NewBackupProofShareAt(destination));
        var plan = source is { ProvesContent: false }
            ? new VerificationSampler.SamplePlan([], 0, previous?.SampleCursor)
            : await VerificationSampler.SampleAsync(
                readFrom, keeps, newestSnapshot, previous?.SampleCursor,
                RotationSampleAt(destination),
                destination.Kind == DestinationKind.LocalPath ? 0 : VerificationSampler.PeerReservoirShare,
                Protocol.VerificationChallenge.MaximumLength, cancellationToken, copyScope, newBackup)
                .ConfigureAwait(false);

        // The converge spare (FR-GC-009's direct-ship shape): under
        // direct-ship the replicas are the only holders, so before this
        // destination's policy may drop anything, the closure of every
        // snapshot a sibling is still owed is set aside — a narrow
        // override must not delete the last copy of history a wide
        // sibling has not received yet. A staging set needs none of
        // this: the gate holds the staging copy until every entitled
        // destination provably has its own (FR-GC-009), so a trimmed
        // replica is re-seedable from staging.
        Func<string, bool>? spares = null;
        if (keeps is not null && archive.ShipSink is not null)
        {
            var sparePlan = await Retention.DestinationConvergence.ComputeSparesAsync(
                archive.Store, archive.Repository, set.Destinations, set.Retention,
                name => ledger.Find(set.Id, name), nowMs, cancellationToken,
                runtime.Configuration.EffectiveClockSkewMargin).ConfigureAwait(false);
            spares = sparePlan.Spares;

            // Folded into the fingerprint the gate compares, because a
            // spare set moves when a sibling catches up and nothing about
            // that is published: a pass that skipped over it would keep
            // holding copies whose only reason to exist had been
            // delivered (ADR-0056).
            keepFingerprint = $"{keepFingerprint}/{sparePlan.Fingerprint}";
        }

        // A restore of the set under way reads the blobs of the snapshot it
        // restores, and may read around to this copy's: no blob is dropped
        // here while one is, as none is collected from staging, whether the
        // service runs it or the command line does (ADR-0172 Amendments 3, 4
        // and 6). Folded into the fingerprint the gate compares,
        // or the first pass after the restore would find the pair level and
        // skip, keeping for good what only the restore held.
        if (keeps is not null && runtime.RestoreUnderWayOf(set, archive))
        {
            var spared = spares;
            spares = key => key.StartsWith("blobs/", StringComparison.Ordinal) || (spared?.Invoke(key) ?? false);
            keepFingerprint = $"{keepFingerprint}/{HeldBesideARestore}";
        }

        // Held against owed, in bytes, as the copy discovers it. Kept
        // here rather than returned by the copier because the figure
        // matters most when the pass does NOT finish: a drive pulled
        // halfway leaves a destination genuinely part-full, and a number
        // that only survived success could never say so. Recorded below
        // on every exit, which is why it is captured and not written as
        // it arrives — a ledger write per object would be thousands.
        CopyProgress? completeness = null;
        var counting = new Progress<CopyProgress>(latest => completeness = latest);

        long copied = 0;
        long alreadyHeld = 0;

        // The newest backup's files at this destination, counted as the
        // copy lands their content and read by the status while it runs
        // (ADR-0088 Amendment 1). The ledger's figure moves only once the
        // pass has succeeded, so the count stands until then. The same keys
        // cross off the blobs a restore of the backup this pass carries
        // reads, where the destination is owed it (ADR-0198 Amendment 2).
        using var count = scope == SyncScope.Skip
            ? null
            : await SyncCount.StartAsync(
                runtime, set, destination.Name, archive, replica, Owed(newestSnapshot, keeps), cancellationToken)
                .ConfigureAwait(false);

        if (scope == SyncScope.Skip)
        {
            // Nothing published since this pair was last read through, its
            // keep-set has not moved, and the reading-through is still
            // good: there is nothing a listing could discover, so the pass
            // costs the sequence read that established it. The completeness
            // figures and the shortfall check both belong to a pass that
            // counted something, and this one counted nothing.
            var skipLog = runtime.LoggerFor(typeof(FanOut));
            Log.SyncSkipped(skipLog, new LogLabel(set.Name), new LogLabel(destination.Name), syncedSequence);
            alreadyHeld = previous?.Objects ?? 0;
        }
        else
        {
            try
            {
                if (keeps is not null)
                {
                    var converged = await StoreToStoreCopier.ConvergeAsync(
                        readFrom, replica, keeps, cancellationToken,
                        destination.Name, runtime.LoggerFor(typeof(StoreToStoreCopier)),
                        spares, counting, copyScope, count is null ? null : count.Holds,
                        count is null ? null : count.Withholds).ConfigureAwait(false);
                    copied = converged.Copied;
                    alreadyHeld = converged.AlreadyHeld;
                    ReportRefusedDeletes(runtime, set, destination.Name, converged, nowMs);
                    ReportRetainedDeletes(runtime, set, destination.Name, converged, nowMs);
                }
                else
                {
                    var outcome = await StoreToStoreCopier.CopyAsync(
                        readFrom, replica, cancellationToken,
                        destination.Name, runtime.LoggerFor(typeof(StoreToStoreCopier)),
                        counting, copyScope, count is null ? null : count.Holds,
                        count is null ? null : count.Withholds).ConfigureAwait(false);
                    copied = outcome.Copied;
                    alreadyHeld = outcome.AlreadyHeld;
                }
            }
            finally
            {
                if (completeness is { } counted)
                {
                    ledger.RecordCompleteness(
                        set.Id, destination.Name, counted.HeldBytes, counted.OwedBytes, nowMs);
                }
            }

            ReportShortfall(
                runtime, set, destination.Name, priorSuccess, replicaRootMissing, alreadyHeld, copied, nowMs);
        }

        // The repair sync (ADR-0035 Amendment 1, FR-VER-007): objects a
        // deep sweep found damaged and could not repair are re-read here,
        // after the copy has filled whatever it could, and repaired from
        // whatever sound copy exists now. The pair is not called in sync
        // while any remain — the ledger holds it failed regardless, and
        // recording the failure here backs the next attempt off rather
        // than re-reading the same blobs every pass.
        if (previous?.DamagedKeys is { Count: > 0 } outstanding)
        {
            await using var repairer = new ReplicaRepairer(runtime, set, destination.Name, archive, userInitiated);
            var (resolved, unrepaired) = await repairer.RecheckAsync(
                replica, outstanding,
                key => (keeps?.Invoke(key) ?? true) || (spares?.Invoke(key) ?? false),
                cancellationToken).ConfigureAwait(false);
            var remaining = ledger.RecordDamage(set.Id, destination.Name, unrepaired: [], resolved, nowMs)
                .DamagedKeys;
            if (remaining is { Count: > 0 })
            {
                // The copy answered: what holds the pair now is the damage
                // alone, whatever failure stood before (FR-VER-005).
                ledger.RecordHeldForDamage(
                    set.Id, destination.Name,
                    DestinationSyncStore.DamageStatement(remaining)
                        + (unrepaired.Count > 0 ? $" ({unrepaired[0].Detail})" : string.Empty),
                    nowMs);
                return;
            }
        }

        if (LeftShort(runtime, set, destination.Name, count, nowMs))
        {
            return;
        }

        // Only a pass that read both inventories through may say so: the
        // stamp is what a later pass skips on, and an incremental pass has
        // not looked at the parts it did not walk.
        var reconciled = scope == SyncScope.Reconcile;

        // The newest backup's blobs ride with the rotation's samples, each
        // asked once.
        var samples = WithNewBackup(plan);

        if (samples.Count > 0)
        {
            // The hub-read twin of the peer challenge (peer-protocol 04):
            // every destination kind earns "verified" from bytes read back
            // off the destination itself — its disk, or its store — never
            // from a copy having reported success (FR-VER-001).
            // The repository is handed in so the blob half can be proved
            // at the replica by its own AEAD tags. Without it the only
            // proof is a comparison, and a direct-ship set has nothing
            // independent to compare against — archive.Store reads blobs
            // back from the destinations themselves (ADR-0046), so the
            // comparison would put this replica against itself.
            // The catalogue's signed digests feed the digest tier: a
            // write-only set's data records are sealed to a key this
            // service does not hold, so the whole-blob digest the writer
            // signed into the index is what proves them at the replica.
            // Read on a connection of the sync's own: the set's backup may
            // be writing through the archive's while this runs (ADR-0010
            // Amendment 5).
            Replication.VerificationOutcome verification;
            using (var digests = archive.OpenReadCatalogue())
            {
                verification = await Replication.ReplicaVerifier.VerifyAsync(
                    readFrom, replica, samples, cancellationToken, archive.Repository,
                    digests.SignedDigestOf)
                    .ConfigureAwait(false);
            }

            // A sample the store holds only in an archival tier is no proof
            // and no finding (ADR-0104), and is said.
            if (verification.Archived.Count > 0)
            {
                ArchivedReplicaNotice.Reflect(
                    runtime, set, destination.Name, ledger.RecordArchived(set.Id, destination.Name, nowMs), nowMs);
                ArchivedMetadataNotice.Met(runtime, set, destination.Name, verification.Archived, nowMs);
            }

            if (verification.Failed.Count > 0)
            {
                RecordVerificationFailure(
                    runtime, set, destination.Name, verification, samples.Count, nowMs,
                    RecordFailedProof(
                        runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan, verification,
                        [.. verification.Proved, .. verification.Archived], nowMs));
                return;
            }

            RecordNewBackupProof(
                runtime, set, destination.Name, archive, newestSnapshot, previous, newBackup, plan,
                [.. verification.Proved, .. verification.Archived], nowMs);

            if (!rolledBack && scope != SyncScope.Skip)
            {
                await RetireAtReplicaAsync(runtime, set, destination.Name, archive, replica, cancellationToken)
                    .ConfigureAwait(false);
            }

            ledger.RecordSuccess(
                set.Id, destination.Name, copied, nowMs, syncedSequence,
                keepFingerprint, reconciled, newestSnapshot,
                ProofOf(verification, plan.Population, syncedSequence, plan.NextCursor),
                convergedAt);
            return;
        }

        if (!rolledBack && scope != SyncScope.Skip)
        {
            await RetireAtReplicaAsync(runtime, set, destination.Name, archive, replica, cancellationToken)
                .ConfigureAwait(false);
        }

        if (source is { ProvesContent: false })
        {
            OweNewBackupProof(runtime, set, destination.Name, archive, newestSnapshot, previous, nowMs);
        }

        ledger.RecordSuccess(
            set.Id, destination.Name, copied, nowMs, syncedSequence,
            keepFingerprint, reconciled, newestSnapshot, convergedSequence: convergedAt);
    }

    /// <summary>
    /// Leaves the newest backup's proof owed at a destination a pass brought
    /// current from the metadata here
    /// ([ADR-0199](../../docs/adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md)
    /// Amendment 3). That pass proved nothing, so the backup is recorded as
    /// being proven from its first blob, counted as none proven: the pair is
    /// due until a pass proves it there.
    /// </summary>
    /// <remarks>
    /// A proof of the same backup already under way keeps its place and its
    /// count, and a destination already proven through it owes nothing.
    /// </remarks>
    private static void OweNewBackupProof(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ArchiveHandle archive,
        string? newestSnapshot, DestinationSyncRecord? previous, ulong nowMs)
    {
        // Only what the backup owes is counted here, so no share is asked of it.
        if (string.Equals(previous?.ProvingSnapshot, newestSnapshot, StringComparison.Ordinal)
            || NewBackupProof.Request(
                runtime, set, destinationName, archive, newestSnapshot, previous, NewBackupProofBudget) is not { } owed)
        {
            return;
        }

        runtime.DestinationSync.RecordNewBackupProof(
            set.Id, destinationName, previous?.ProvenSnapshot, newestSnapshot, cursor: null, nowMs,
            blobsProven: 0, blobsLeft: owed.Names.Count);
    }

    /// <summary>
    /// Records where the destination's proof of the newest backup stands after
    /// a pass that proved what it asked about (ADR-0199), when the pass asked.
    /// </summary>
    private static void RecordNewBackupProof(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ArchiveHandle archive,
        string? newestSnapshot, DestinationSyncRecord? previous, VerificationSampler.NewBackupRequest? newBackup,
        VerificationSampler.SamplePlan plan, IReadOnlyCollection<string> answered, ulong nowMs)
    {
        if (newBackup is null || newestSnapshot is null)
        {
            return;
        }

        var asked = plan.NewBackup.Select(sample => sample.Key).ToList();
        var step = NewBackupProof.Advance(
            newestSnapshot, previous?.ProvenSnapshot, previous?.ProvingSnapshot, previous?.ProvingCursor,
            asked, answered.ToHashSet(StringComparer.Ordinal), plan.NewBackupRemaining,
            previous?.ProvingBlobsProven);
        runtime.DestinationSync.RecordNewBackupProof(
            set.Id, destinationName, step.Proven, step.Proving, step.Cursor, nowMs, step.BlobsProven, step.BlobsLeft);
        if (step.Proving is null && !string.Equals(previous?.ProvenSnapshot, step.Proven, StringComparison.Ordinal))
        {
            KeepProvenBlobs(runtime, set, destinationName, archive, newestSnapshot);
        }

        var log = runtime.LoggerFor(typeof(FanOut));
        if (asked.Count > 0)
        {
            Log.NewBackupProved(log, new LogLabel(set.Name), new LogLabel(destinationName), asked.Count, plan.NewBackupRemaining);
        }
    }

    /// <summary>
    /// Keeps the names of the blobs a backup needed at a destination whose
    /// proof of it has just ended
    /// ([ADR-0199](../../docs/adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md)
    /// Amendment 5), so the next backup's proof can subtract them though the
    /// catalogue lets this backup go first.
    /// </summary>
    /// <remarks>
    /// Best effort: names that cannot be kept cost only a fuller proof later,
    /// never this pass.
    /// </remarks>
    private static void KeepProvenBlobs(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ArchiveHandle archive, string backup)
    {
        try
        {
            if (NewBackupProof.NamesNeededBy(archive, set, backup) is { } names)
            {
                new ProvenBlobsStore(runtime.Options.StateDirectory).Keep(set.Id, destinationName, backup, names);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.NewBackupProofUnavailable(
                runtime.LoggerFor(typeof(FanOut)), new LogLabel(set.Name), new LogLabel(destinationName), exception.Message);
        }
    }

    /// <summary>
    /// The deltas a peer's own copies let it retire (ADR-0098 Amendment 1):
    /// judged here, over the retrieval session, by the rule every store
    /// retires on, and named to the peer in a drop list signed under a
    /// person's grant.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A peer cannot be deleted from directly, and a keyless peer cannot open
    /// a checkpoint to see what it carries. So this side reads the peer's
    /// replica as a store and asks of it what <see cref="DeltaRetirer"/> asks
    /// of any store: a checkpoint there whose copy opens and matches the
    /// delta's object there, and a journal key there above that checkpoint's
    /// number. Nothing is taken on the plane's word. The plane only admits:
    /// a delta it still lists would be copied straight back by the next pass.
    /// </para>
    /// <para>
    /// Not paced: a person is waiting, as a deletion's convergence is not
    /// paced. Best effort: a peer that cannot be read, or that serves no
    /// retrieval, retires nothing and holds its deltas until the next grant.
    /// </para>
    /// </remarks>
    /// <returns>The deltas' keys at the peer; empty when nothing may go.</returns>
    private static async ValueTask<IReadOnlyCollection<string>> RetirableAtPeerAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration peer, ArchiveHandle archive,
        CancellationToken cancellationToken)
    {
        // A set a newer build upgraded is that build's to judge (ADR-0066
        // Amendment 1), and a format below 5 has no checkpoint that carries.
        var version = archive.Repository.EffectiveFormatVersion;
        if (!Domain.FormatVersions.HasDeltaCheckpoints(version) || !Domain.FormatVersions.IsWritable(version))
        {
            return [];
        }

        var log = runtime.LoggerFor<DeltaRetirer>();
        try
        {
            var planeDeltas = new HashSet<Domain.Identifiers.DeltaId>();
            await foreach (var entry in archive.Plane.ListAsync(
                Storage.Abstractions.ObjectPrefix.Parse("index/delta/"),
                Storage.Abstractions.ListOptions.Default, cancellationToken).ConfigureAwait(false))
            {
                if (Repository.Packing.MetadataStoreKeys.TryParseIndexDelta(entry.Key, out var deltaId))
                {
                    planeDeltas.Add(deltaId);
                }
            }

            await using var retrieval = await PeerRetrievalClient.DialAsync(
                runtime, peer, archive.Repository.RepositoryId.ToArray(), cancellationToken).ConfigureAwait(false);
            using var retirer = new DeltaRetirer(
                new PeerRetrievalObjectStore(retrieval), archive.Repository.RepositoryId,
                archive.Repository.Credential, log)
            {
                Coverage = archive.CheckpointCoverage,
            };
            var judged = await retirer.JudgeAsync(deltaId => !planeDeltas.Contains(deltaId), cancellationToken)
                .ConfigureAwait(false);
            return [.. judged.Retirable.Select(retirable => retirable.Key.Value)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or IndexFormatException or Protocol.PeerProtocolException or System.Net.Sockets.SocketException
            or System.Security.Authentication.AuthenticationException)
        {
            Log.ReplicaRetirementDeferred(log, new LogLabel(set.Name), new LogLabel(peer.Name), exception);
            return [];
        }
    }

    /// <summary>
    /// Retires at a replica the index deltas its own checkpoints carry and the
    /// set's plane no longer lists (07 §7, FR-MAN-017).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A sync calls it after the copy and its proof, so the replica is level
    /// before anything leaves it, and never in a pass that found the state
    /// directory rolled back; a direct-ship run calls it for the destinations
    /// it has just written, which hold its journal record and so settle its
    /// set's last checkpoint as the plane did. The replica decides from what it
    /// holds itself: a checkpoint there
    /// whose copy opens and matches the delta's object there, and a journal
    /// key there above that checkpoint's number. Nothing is taken on the
    /// plane's word.
    /// </para>
    /// <para>
    /// Only what the plane has already let go, so the replica never retires
    /// ahead of the store it copies from: a delta the plane still lists would
    /// be copied straight back by the next pass. Best effort: a delta left
    /// here is stored twice for a pass longer, and the pair is still in sync.
    /// </para>
    /// </remarks>
    internal static async ValueTask RetireAtReplicaAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        ArchiveHandle archive, Storage.Abstractions.IObjectStore replica, CancellationToken cancellationToken)
    {
        // A set a newer build upgraded is still copied, because copying is a
        // read; which of its objects a reader still needs is the newer
        // build's to say (ADR-0066 Amendment 1).
        var version = archive.Repository.EffectiveFormatVersion;
        if (!Domain.FormatVersions.HasDeltaCheckpoints(version) || !Domain.FormatVersions.IsWritable(version))
        {
            return;
        }

        var log = runtime.LoggerFor<DeltaRetirer>();
        try
        {
            var planeDeltas = new HashSet<Domain.Identifiers.DeltaId>();
            await foreach (var entry in archive.Plane.ListAsync(
                Storage.Abstractions.ObjectPrefix.Parse("index/delta/"),
                Storage.Abstractions.ListOptions.Default, cancellationToken).ConfigureAwait(false))
            {
                if (Repository.Packing.MetadataStoreKeys.TryParseIndexDelta(entry.Key, out var deltaId))
                {
                    planeDeltas.Add(deltaId);
                }
            }

            using var retirer = new DeltaRetirer(
                replica, archive.Repository.RepositoryId, archive.Repository.Credential, log)
            {
                Coverage = archive.CheckpointCoverage,
            };
            await retirer.RetireAsync(deltaId => !planeDeltas.Contains(deltaId), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or IndexFormatException)
        {
            Log.ReplicaRetirementDeferred(log, new LogLabel(set.Name), new LogLabel(destinationName), exception);
        }
    }

    /// <summary>
    /// What the platform says is free on the volume holding a path, or null
    /// when it will not say.
    /// </summary>
    /// <remarks>
    /// Only the measurement lives here; what the number means is
    /// <see cref="DestinationCapacity"/>'s, which is testable without a disk.
    /// A platform that will not answer answers null, and the policy reads that
    /// as room — this guard exists to stop a disk being filled, and must never
    /// be the reason a healthy destination stops receiving backups.
    /// </remarks>
    private static long? AvailableBytesOn(string replicaRoot)
    {
        try
        {
            // ProbeRootFor, not Path.GetPathRoot: on Unix the latter answers
            // "/" for every absolute path, so the floor was measured on the
            // OS volume — precisely wrong for a destination on a different
            // volume, which is a destination's whole job.
            return new DriveInfo(DestinationCapacity.ProbeRootFor(Path.GetFullPath(replicaRoot)))
                .AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// How little of a peer's loan may be left before the operator is told.
    /// </summary>
    /// <remarks>
    /// A tenth, rather than an absolute number of bytes, because the loan
    /// itself is whatever two people agreed: a gigabyte left is comfortable
    /// under a hundred-gigabyte quota and nearly nothing under a hundred
    /// megabytes.
    /// </remarks>
    private const int HeadroomWarningPercent = 10;

    /// <summary>
    /// Warns when a peer's loan is nearly spent, and takes the warning back
    /// when it is not (05 §4).
    /// </summary>
    /// <remarks>
    /// A warning rather than a refusal, deliberately. The boundary stop
    /// already refuses the exact object that would cross the line, with exact
    /// numbers, at the exact moment — and it preserves everything copied
    /// before it, which <c>StoreToStoreCopier</c> is built around. Refusing
    /// the whole session early would throw that partial progress away to say
    /// something less precise, sooner. What was missing was only that nobody
    /// heard about it until it happened.
    /// </remarks>
    private static void ReportHeadroom(
        ServiceRuntime runtime, DestinationConfiguration destination, ulong quota, ulong? headroom, ulong nowMs)
    {
        var key = $"destination-headroom:{destination.Name}";
        if (quota == 0 || headroom is not { } free)
        {
            // No ceiling, or a destination whose build does not say. Neither
            // is a finding, and a resolve here clears a warning left by a
            // quota that has since been lifted.
            runtime.Notices.Resolve(key, nowMs);
            return;
        }

        if (free > quota / HeadroomWarningPercent)
        {
            runtime.Notices.Resolve(key, nowMs);
            return;
        }

        runtime.Notices.Raise(
            key,
            $"Destination '{destination.Name}' has {free} byte(s) left of the {quota} it lends — under "
            + $"{HeadroomWarningPercent}%. Syncs will keep succeeding until the next object does not fit, "
            + "and then stop at exactly that object. Free space there, ask for more, or tighten this "
            + "destination's retention.",
            nowMs);
    }

    /// <summary>
    /// Says that a destination refused deletes its retention asked for
    /// (ADR-0171), and stops saying so after a pass in which it refused none.
    /// </summary>
    private static void ReportRefusedDeletes(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ConvergeOutcome converged,
        ulong nowMs)
    {
        var key = $"destination-deletes-refused:{set.Id}:{destinationName}";
        if (converged.Refused == 0)
        {
            runtime.Notices.Resolve(key, nowMs);
            return;
        }

        runtime.Notices.Raise(
            key,
            $"destination '{destinationName}' of set '{set.Name}' refused {converged.Refused} delete(s) its retention "
            + $"asked for, holding {converged.RefusedBytes.ToString("N0", CultureInfo.InvariantCulture)} byte(s) its "
            + $"policy released, and held back {converged.HeldBack.ToString("N0", CultureInfo.InvariantCulture)} "
            + $"object(s), {converged.HeldBackBytes.ToString("N0", CultureInfo.InvariantCulture)} byte(s), beneath "
            + "them that its policy released too. It still holds what it refused, and everything those may reach, "
            + "so every snapshot it lists still restores. A store under a write-once or object-lock policy, or a "
            + "credential without the right to delete, answers this way; each sync tries again, and one in which "
            + "it refuses nothing drops what was held back.",
            nowMs);
    }

    /// <summary>
    /// Says that a destination keeps what its retention deletes, as earlier
    /// versions of the objects (ADR-0171 Amendment 2), and stops saying so after
    /// a pass whose deletes it kept none of. A pass that deleted nothing says
    /// nothing either way.
    /// </summary>
    private static void ReportRetainedDeletes(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ConvergeOutcome converged,
        ulong nowMs)
    {
        var key = $"destination-deletes-retained:{set.Id}:{destinationName}";
        if (converged.Retained == 0)
        {
            if (converged.Deleted > 0)
            {
                runtime.Notices.Resolve(key, nowMs);
            }

            return;
        }

        runtime.Notices.Raise(
            key,
            $"destination '{destinationName}' of set '{set.Name}' kept {converged.Retained} object(s) its retention "
            + $"deleted, {converged.RetainedBytes.ToString("N0", CultureInfo.InvariantCulture)} byte(s), as earlier "
            + "versions. The store keeps versions, so a delete hides an object rather than removing it. Every "
            + "snapshot it lists still restores and nothing hidden is read again, but the space comes back only by "
            + "the store's own rule for earlier versions, such as a lifecycle rule that expires them. A bucket under "
            + "object lock keeps versions this way.",
            nowMs);
    }

    /// <summary>
    /// A peer's stated refusal as the ledger records it, with the notice the
    /// person who can act on it is owed: one judgement whether the refusal
    /// came to a sync's push or to a run that ships straight to the peer.
    /// </summary>
    /// <param name="runtime">The service, for its notices.</param>
    /// <param name="set">The set the peer refused.</param>
    /// <param name="destination">The peer.</param>
    /// <param name="refusal">The refusal, carrying its normative reason code (peer-protocol 02 §8).</param>
    /// <param name="nowMs">The clock.</param>
    /// <returns>The state and the line the ledger records for the destination.</returns>
    internal static (DestinationSyncState State, string Line) PeerRefused(
        ServiceRuntime runtime,
        BackupSetConfiguration set,
        DestinationConfiguration destination,
        Protocol.PeerProtocolException refusal,
        ulong nowMs)
    {
        if (refusal.Reason == Protocol.PeerRefusalReason.StorageExhausted)
        {
            // The lender's storage is faulty or full — a fault its side
            // fixes, retried under back-off until it does (05 §4/§5).
            return (DestinationSyncState.Unavailable, $"the peer cannot store right now: {refusal.Message}");
        }

        if (refusal.Reason == Protocol.PeerRefusalReason.Revoked)
        {
            // The peer ended the peering while this hub was away — the
            // refusal is the fallback delivery of that fact (ADR-0030
            // Amendment 2), and it must survive until a human sees it.
            runtime.Notices.Raise(
                $"peering-terminated:{destination.Fingerprint}",
                $"Peer '{destination.Name}' ended the peering — this set no longer replicates there. "
                + "Remove or replace the destination in the configuration.",
                nowMs);
        }

        if (refusal.Reason == Protocol.PeerRefusalReason.FeatureUnsupported)
        {
            // The destination cannot prove it holds what it is given, so
            // this hub will not build on it (FR-VER-006). Name both ways
            // out, because the right one is the human's call: fix the
            // destination, or take the unverifiable copy knowingly.
            runtime.Notices.Raise(
                $"verification-unsupported:{set.Id}:{destination.Name}",
                $"Destination '{destination.Name}' cannot answer verification challenges, so set "
                + $"'{set.Name}' is not replicating there: an unprovable copy is not protection. "
                + "Upgrade that peer, or — knowing it can never be proven and can never license "
                + "reclaiming local space — set its `verification` to `acknowledged-none`.",
                nowMs);
        }

        if (refusal.Reason == Protocol.PeerRefusalReason.TermsRefused)
        {
            // The lender's terms said no — a quota exhausted (05 §5) or a
            // retention floor defended (06 §3). The human decides what
            // changes.
            runtime.Notices.Raise(
                $"terms-refused:{destination.Fingerprint}",
                $"Peer '{destination.Name}' refused this set: {refusal.Message}",
                nowMs);
        }

        // Reached and refused — a stated reason, not an outage.
        return (DestinationSyncState.Failed, $"the peer refused replication: {refusal.Reason} — {refusal.Message}");
    }

    /// <summary>
    /// Tells the person a peer's hello carried narrower terms than those on
    /// record, before the first refusal they would otherwise learn it from
    /// (peer-protocol 05 §6).
    /// </summary>
    /// <param name="runtime">The service, for its notices.</param>
    /// <param name="destination">The peer.</param>
    /// <param name="offered">The terms now in force.</param>
    /// <param name="nowMs">The clock.</param>
    internal static void ReportTermsNarrowed(
        ServiceRuntime runtime, DestinationConfiguration destination, Protocol.PeerTerms offered, ulong nowMs) =>
        runtime.Notices.Raise(
            $"terms-narrowed:{destination.Fingerprint}",
            $"Peer '{destination.Name}' narrowed its terms — it now lends "
            + $"{(offered.QuotaBytes > 0 ? $"{offered.QuotaBytes} bytes" : "unbounded space")}. "
            + "Replication continues under the new terms; review retention if they no longer fit.",
            nowMs);

    /// <summary>
    /// The shortfall finding for a local destination of a set that ships
    /// straight (ADR-0035 Amendment 5): its run writes there before this
    /// fan-out asks after the replica root, so the run asks first and says so.
    /// </summary>
    /// <param name="runtime">The service runtime whose notices carry the finding.</param>
    /// <param name="set">The set whose archive the destination lost.</param>
    /// <param name="destinationName">The destination's configured name.</param>
    /// <param name="nowMs">The clock.</param>
    internal static void ReportReplicaRootLost(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ulong nowMs) =>
        runtime.Notices.Raise(
            $"destination-shortfall:{set.Id}:{destinationName}",
            $"destination '{destinationName}' of set '{set.Name}' had lost this set's data — its replica directory "
            + "was gone, though a previous sync had succeeded against it. The pass that found it writes the set's "
            + "archive there again, but it discarded a backup once and may do so again: check the device, the "
            + "filesystem, and anything else that writes there before counting on it.",
            nowMs);

    /// <summary>
    /// Records that a destination was found empty despite having held this
    /// set's data before — it lost what it was given, and the sync that just
    /// ran quietly put it back.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the failure fan-out was blind to. A destination declares what
    /// it holds at the start of every sync, the source pushes the difference,
    /// and the pass reports success — so a destination that was wiped between
    /// passes is simply re-seeded, and the ledger's next row looks exactly
    /// like a healthy one. The evidence was there each time and thrown away:
    /// the peer's inventory count, and the local copier's already-held tally.
    /// </para>
    /// <para>
    /// The signal is that tally collapsing to zero, not "objects were copied
    /// while nothing new was published" — which is what it first looks like it
    /// should be. That version fires on an interrupted sync resuming (the
    /// failure path records nothing, so the sequence has not moved), on a
    /// widened keep-set legitimately re-pushing what convergence dropped, and
    /// on a peer that has just gained the retention feature. All three leave
    /// already-held LARGE. Only an emptied destination reports zero — and a
    /// live replica always holds at least <c>repository-format</c> and
    /// <c>keys/</c>, so zero really does mean nothing is there.
    /// </para>
    /// <para>
    /// The pass is <b>not</b> recorded as a failure. The copy genuinely
    /// succeeded and the data genuinely is there now; marking it failed would
    /// start the back-off that delays the next sync, which is the repair. What
    /// must not be lost is the fact that this destination lost data once —
    /// which is a finding, so it goes in a notice and is deliberately not
    /// resolved when the next sync goes well. A destination that eats backups
    /// does not stop having done so.
    /// </para>
    /// </remarks>
    private static void ReportShortfall(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        bool priorSuccess, bool replicaRootMissing, long heldAtStart, long copied, ulong nowMs)
    {
        if (!priorSuccess || (heldAtStart > 0 && !replicaRootMissing) || copied <= 0)
        {
            return;
        }

        var cause = replicaRootMissing
            ? "its replica directory was gone"
            : "it declared holding nothing";
        runtime.Notices.Raise(
            $"destination-shortfall:{set.Id}:{destinationName}",
            $"destination '{destinationName}' of set '{set.Name}' had lost this set's data — {cause}, though a "
            + $"previous sync had succeeded against it. {copied} object(s) were copied back, so the destination is "
            + "current again, but it discarded a backup once and may do so again: check the device, the filesystem, "
            + "and anything else that writes there before counting on it.",
            nowMs);
    }

    /// <summary>
    /// Says that a destination attests writer history this machine's state
    /// has never heard of (ADR-0062): the state directory was restored from
    /// an older copy or rolled back wholesale. Never auto-resolved, on the
    /// shortfall notice's posture — the next pass is quiet because the
    /// writer moved, not because the rollback did not happen.
    /// </summary>
    /// <summary>
    /// Heals a direct-ship set from a peer's replica over the retrieval
    /// session (ADR-0062 Amendment 1): one dial, the copy-back and the
    /// catalogue rebuild the local-path heal performs, and the session
    /// closed. A peer that will not serve the session, or drops it, is a
    /// heal failure the next pass retries — never a finding.
    /// </summary>
    private static async ValueTask<ServiceRuntime.HealOutcome> HealFromPeerAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, Application.BackgroundPace? pace, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await PeerRetrievalClient.DialAsync(
                runtime, destination, archive.Repository.RepositoryId.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            return await runtime.HealFromDestinationAsync(
                set.Id, archive, PacedObjectStore.Over(new PeerRetrievalObjectStore(client), pace), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or Protocol.PeerProtocolException)
        {
            return new ServiceRuntime.HealOutcome(exception.Message, 0, 0);
        }
    }

    /// <summary>
    /// Reads, over the retrieval session, the prefixes of the checkpoints a
    /// peer holds and the archive lacks that <paramref name="read"/> does not
    /// already hold, and keeps what each names there (ADR-0008 Amendments 6
    /// and 7). A peer that will not serve the session leaves them unread for
    /// this pass, as a prefix that will not read is skipped, and the next
    /// pass asks again.
    /// </summary>
    private static async ValueTask ReadPeerCheckpointsAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, IReadOnlyList<Storage.Abstractions.ObjectKey> checkpoints, CheckpointPrefixes read,
        Application.BackgroundPace? pace, CancellationToken cancellationToken)
    {
        try
        {
            await using var client = await PeerRetrievalClient.DialAsync(
                runtime, destination, archive.Repository.RepositoryId.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            await ObservedHead.ReadCheckpointsAsync(
                PacedObjectStore.Over(new PeerRetrievalObjectStore(client), pace), checkpoints, read, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or Protocol.PeerProtocolException)
        {
            Log.PeerCheckpointsUnread(
                runtime.LoggerFor(typeof(FanOut)), new LogLabel(set.Name), new LogLabel(destination.Name), exception.Message);
        }
    }

    private static void LogHeal(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ArchiveHandle archive, ServiceRuntime.HealOutcome heal)
    {
        var log = runtime.LoggerFor(typeof(FanOut));
        if (heal.Failure is { } failure)
        {
            Log.MetadataHealFailed(log, new LogLabel(set.Name), failure);
        }
        else if (archive.ShipSink is null)
        {
            Log.ContentHealedFromDestination(
                        log, new LogLabel(set.Name), new LogLabel(destination.Name), heal.CopiedObjects, heal.CopiedBytes);
        }
        else
        {
            Log.MetadataHealedFromDestination(log, new LogLabel(set.Name), new LogLabel(destination.Name));
        }
    }

    private static string HealFailureForLedger(ArchiveHandle archive, string failure) =>
        archive.ShipSink is null
            ? $"the set's staging archive is behind this destination and could not be copied back: {failure}"
            : $"the set's metadata is behind this destination and could not be copied back: {failure}";

    /// <summary>
    /// What became of the deletion receipt a peer push brought back, for the
    /// granted run's report: a pass that instructed nothing has none to
    /// expect, a peer older than receipts sends none, and a receipt that
    /// arrived was filed, rejected, or verified but could not be kept.
    /// </summary>
    private sealed class ReceiptFate
    {
        public bool Instructed { get; set; }

        public long Deleted { get; set; }

        public string? FiledPath { get; set; }

        public string? Rejected { get; set; }

        public string? FilingFailure { get; set; }

        public override string ToString() =>
            !Instructed ? "nothing to delete, no receipt"
            : FiledPath is { } path ? $"{Deleted} object(s) deleted, receipt {path}"
            : Rejected is { } rejected ? $"{Deleted} object(s) deleted, receipt rejected: {rejected}"
            : FilingFailure is { } failure ? $"{Deleted} object(s) deleted, receipt verified but not filed: {failure}"
            : $"{Deleted} object(s) deleted, no receipt (the peer predates receipts)";
    }

    /// <summary>
    /// Files a verified deletion receipt under this installation's state
    /// directory, or says why the one that arrived was not believed
    /// ([ADR-0063](../../docs/adr/0063-deletion-receipts.md)). A rejected
    /// receipt is a notice and never a refusal: the peer has already deleted
    /// what it acknowledged, and what is missing is a statement of it that
    /// verifies — which is exactly the kind of thing a human should hear
    /// about once and not have withdrawn by the next clean pass.
    /// </summary>
    private static void RecordReceipt(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ReplicationInitiator.PushOutcome outcome, ReceiptFate? fate, ulong nowMs)
    {
        if (fate is not null)
        {
            fate.Instructed = outcome.Instructed;
            fate.Deleted = outcome.Deleted;
        }

        var log = runtime.LoggerFor(typeof(FanOut));
        if (outcome.ReceiptProblem is { } problem)
        {
            Log.DeletionReceiptRejected(log, new LogLabel(destination.Name), new LogLabel(set.Name), problem);
            runtime.Notices.Raise(
                $"deletion-receipt-invalid:{set.Id}:{destination.Name}",
                $"peer '{destination.Name}' answered set '{set.Name}'s deletion instruction with a receipt this "
                + $"installation will not file: {problem}. The peer acknowledged deleting {outcome.Deleted} "
                + "object(s) and that deletion stands; what is missing is a statement of it under the peer's own "
                + "signature that holds up. A peer that misattests once deserves a look.",
                nowMs);
            if (fate is not null)
            {
                fate.Rejected = problem;
            }

            return;
        }

        if (outcome.Receipt is not { } receipt)
        {
            return;
        }

        try
        {
            var path = Protocol.DeletionReceiptStore.Open(runtime.Options.StateDirectory).File(
                Protocol.DeletionReceiptRole.Commander, receipt.SignedBytes.Span, receipt.Signature.Span,
                receipt.Signer, set.Name, destination.Name);
            if (fate is not null)
            {
                fate.FiledPath = path;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.DeletionReceiptNotFiledByCommander(
                    log, new LogLabel(destination.Name), new LogLabel(set.Name), exception.Message);
            if (fate is not null)
            {
                fate.FilingFailure = exception.Message;
            }
        }
    }

    /// <summary>
    /// Files a verified replication receipt under this installation's state
    /// directory and counts the peer on its strength, or says why the one
    /// that arrived was not believed
    /// ([ADR-0064](../../docs/adr/0064-replication-receipts.md)). The ledger's
    /// completeness figures are written for a peer here and nowhere else:
    /// a source cannot cheaply list a peer's replica, so what it records is
    /// what the peer signed for — everything it was owed, after a push in
    /// which it acknowledged committing everything it lacked. A peer that
    /// sends no receipt stays uncounted, as every peer was before receipts;
    /// a rejected receipt is a notice and never a refusal, because the
    /// objects have already been committed and what is missing is a
    /// statement of it that holds up.
    /// </summary>
    private static void RecordReplicationReceipt(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ReplicationInitiator.PushOutcome outcome, DestinationSyncStore ledger, ulong nowMs)
    {
        var log = runtime.LoggerFor(typeof(FanOut));
        if (outcome.ReplicationReceiptProblem is { } problem)
        {
            Log.ReplicationReceiptRejected(log, new LogLabel(destination.Name), new LogLabel(set.Name), problem);
            runtime.Notices.Raise(
                $"replication-receipt-invalid:{set.Id}:{destination.Name}",
                $"peer '{destination.Name}' acknowledged set '{set.Name}'s push with a receipt this installation "
                + $"will not file: {problem}. The peer acknowledged committing {outcome.Committed} object(s) and "
                + "that stands; what is missing is a statement of what it holds under its own signature that "
                + "holds up, so this peer is not counted complete on this pass. A peer that misattests once "
                + "deserves a look.",
                nowMs);
            return;
        }

        if (outcome.ReplicationReceipt is not { } receipt)
        {
            return;
        }

        try
        {
            Protocol.ReplicationReceiptStore.Open(runtime.Options.StateDirectory).File(
                Protocol.DeletionReceiptRole.Commander, receipt.SignedBytes.Span, receipt.Signature.Span,
                receipt.Signer, set.Name, destination.Name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.ReplicationReceiptNotFiledByCommander(
                    log, new LogLabel(destination.Name), new LogLabel(set.Name), exception.Message);
        }

        // Verified is what counts, filed or not: the attestation was made and
        // checked, and a copy this side could not keep changes nothing about
        // what the peer holds.
        // Less what the push held back, which the receipt cannot stand for
        // (ADR-0198 Amendment 3).
        ledger.RecordCompleteness(
            set.Id, destination.Name, outcome.OwedBytes - outcome.WithheldBytes, outcome.OwedBytes, nowMs);

        // The receipt's stamp against this clock either side of the exchange
        // (NFR-TIME-002): what the set's next capture records in its manifest.
        if (outcome.ObservedClock is { } observed)
        {
            ledger.RecordClockObservation(set.Id, destination.Name, observed);
        }
    }

    /// <summary>
    /// Keeps the blobs a peer holds once a push to it has ended, for the pass
    /// that retires the set's staging archive (ADR-0233 §2): those it declared
    /// and was not told to drop, and those this push sent it. Only a push the
    /// peer answered with a receipt that verified counts, since that is the
    /// one the peer signed for; and only for a set with a staging archive a
    /// pass of this service will retire, since nothing else reads them.
    /// </summary>
    private static void KeepDeclaredBlobs(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination,
        ReplicationInitiator.PushOutcome outcome)
    {
        if (outcome.ReplicationReceipt is null
            || !runtime.Options.ConvertsStagingSets
            || !set.DirectShip
            || !File.Exists(Path.Combine(runtime.ArchivePath(set.Id), Repository.RepositoryLifecycle.DescriptorKey.Value)))
        {
            return;
        }

        var blobs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in (outcome.HeldKeys ?? []).Concat(outcome.SentKeys ?? []))
        {
            if (key.StartsWith("blobs/", StringComparison.Ordinal))
            {
                blobs.Add(key);
            }
        }

        runtime.PeerDeclarations.Record(set.Id, destination.Name, blobs);
    }

    private static void ReportDestinationAhead(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        SequenceAdoption.Adopted ahead, bool staging, ServiceRuntime.HealOutcome? heal, ulong nowMs, bool peer)
    {
        var attested = ahead.To - 1;
        Log.DestinationAhead(
            runtime.LoggerFor(typeof(FanOut)), new LogLabel(set.Name), new LogLabel(destinationName), attested, ahead.From);

        string consequence;
        if (heal?.Failure is { } failure)
        {
            consequence = staging
                ? $"This is a staging set, and its archive is behind the destination as well. The destination's "
                  + $"newer history could not be copied back into the staging archive ({failure}); nothing at the "
                  + "destination was changed, this destination was not recorded as synced, and the next pass "
                  + "tries again."
                : $"The destination's metadata could not be copied back ({failure}); nothing at the "
                  + "destination was changed, this destination was not recorded as synced, and the next pass "
                  + "tries again.";
        }
        else
        {
            consequence = staging
                ? "This is a staging set, and its archive was behind the destination as well. The destination's "
                  + $"newer history — {heal?.CopiedObjects ?? 0} object(s), {heal?.CopiedBytes ?? 0} bytes of content "
                  + "and metadata, blobs before the manifests that need them — was copied back into the staging "
                  + "archive and the catalogue rebuilt from it, so the set is current again and the next converging "
                  + "pass keeps what it keeps everywhere. Anything else kept beside the state directory deserves "
                  + "the same suspicion."
                : "The destination's metadata was copied back into the set's metadata store and the catalogue "
                  + "was rebuilt from it, so the set is current again and the next backup is incremental. "
                  + "Anything else kept beside the state directory deserves the same suspicion.";
        }

        runtime.Notices.Raise(
            $"destination-ahead:{set.Id}:{destinationName}",
            $"destination '{destinationName}' of set '{set.Name}' attests writer sequence {attested}; this machine's "
            + $"state said {ahead.From}. The state directory was restored from an older copy or rolled back "
            + "wholesale, and the destination holds history the local state has never heard of. The writer has "
            + $"moved past {attested}, so the next backup will not collide with it; nothing at the destination was "
            + $"deleted on this pass and its retention policy was not applied. {consequence}",
            nowMs);
    }

    /// <summary>
    /// Says whether this destination's convergence filter could be computed,
    /// and withdraws the notice once it can be again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A destination whose filter cannot be built receives the whole archive
    /// instead of its keep-set. That is the safe answer — a keep decision
    /// resting on a graph nobody can walk would drop objects it merely could
    /// not see — but it is not the *intended* one, and it silently undoes the
    /// destination's retention policy: history it was configured to shed keeps
    /// arriving, and keeps being kept, for as long as staging stays damaged.
    /// Nothing said so, because the code path is shared with the perfectly
    /// ordinary "this destination has no retention rules".
    /// </para>
    /// <para>
    /// This is a notice rather than a status warning because it outlives the
    /// pass that saw it: the next sync may find the graph walking again and
    /// converge normally, leaving no trace that a whole copy was ever taken.
    /// It resolves itself the moment a filter computes, so it names a
    /// condition that is true now, not one that once was (Z0c's rule).
    /// </para>
    /// </remarks>
    /// <summary>
    /// Converges a write-only set's peer destinations under the reclaim grant
    /// of a collection run (ADR-0055 §6): each peer under retention rules is
    /// pushed and instructed with pages signed by <paramref name="reclaim"/>,
    /// inside the run, so the authority to delete outlives it by nothing. The
    /// caller holds the set gate. Returns one report line per peer.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set whose peers converge.</param>
    /// <param name="archive">The set's open archive.</param>
    /// <param name="reclaim">The run's reclaim authority.</param>
    /// <param name="nowMs">The clock, in Unix milliseconds.</param>
    /// <param name="cancellationToken">Cancels the convergence.</param>
    /// <returns>What happened at each peer, from the sync ledger.</returns>
    public static async ValueTask<IReadOnlyList<string>> ConvergePeersAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, ArchiveHandle archive,
        Repository.Crypto.ReclaimAuthority reclaim, ulong nowMs, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);
        ThrowHelper.ThrowIfNull(archive);
        ThrowHelper.ThrowIfNull(reclaim);

        // A peer with no rules converges too while a person's deletion is
        // pending, or its whole copy keeps the snapshot (FR-GC-013), and when
        // its checkpoints carry deltas it may now let go of (ADR-0098
        // Amendment 1): a grant is the only time it can be told to.
        var deletionPending = await PendingDeletionAsync(archive, cancellationToken).ConfigureAwait(false) is not null;

        var lines = new List<string>();
        foreach (var reference in set.Destinations)
        {
            var destination = runtime.Configuration.FindDestination(reference.Ref);
            if (destination is not { Kind: DestinationKind.Peer })
            {
                continue;
            }

            var retire = await RetirableAtPeerAsync(runtime, set, destination, archive, cancellationToken)
                .ConfigureAwait(false);
            if (!deletionPending && retire.Count == 0
                && !Retention.DestinationConvergence.HasRules(reference.Retention ?? set.Retention))
            {
                continue;
            }

            lines.Add(await ConvergePeerAsync(runtime, set, destination, archive, reclaim, nowMs, cancellationToken, retire)
                .ConfigureAwait(false));
        }

        return lines;
    }

    /// <summary>
    /// Brings every destination of a set in line with a person's deletion
    /// (FR-GC-013), under the grant of the run that asked: a local path by the
    /// converging copy a sync makes, a peer by an instruction signed under the
    /// grant and answered with a deletion receipt. The caller holds the set
    /// gate, as a retention run does. Returns one line per destination.
    /// </summary>
    /// <remarks>
    /// A destination that cannot be reached is recorded so in the ledger, as
    /// a sync would record it, and the deletion stays held for it. Nothing
    /// else is needed to finish it later: the next sync that reaches it
    /// converges it, and the next pass that finds every copy converged lets
    /// the snapshot go.
    /// </remarks>
    /// <param name="runtime">The service.</param>
    /// <param name="set">The set whose destinations converge.</param>
    /// <param name="archive">The set's open archive.</param>
    /// <param name="reclaim">The run's reclaim authority.</param>
    /// <param name="nowMs">The clock, in Unix milliseconds.</param>
    /// <param name="cancellationToken">Cancels the convergence.</param>
    /// <returns>What happened at each destination, from the sync ledger.</returns>
    public static async ValueTask<IReadOnlyList<string>> ConvergeForDeletionAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, ArchiveHandle archive,
        Repository.Crypto.ReclaimAuthority reclaim, ulong nowMs, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(runtime);
        ThrowHelper.ThrowIfNull(set);
        ThrowHelper.ThrowIfNull(archive);
        ThrowHelper.ThrowIfNull(reclaim);

        var lines = new List<string>();
        foreach (var reference in set.Destinations)
        {
            switch (runtime.Configuration.FindDestination(reference.Ref))
            {
                case { Kind: DestinationKind.LocalPath } local:
                    // A person is waiting, so the copy is not paced.
                    await CopyToLocalPathAsync(
                            runtime, set, local, archive, nowMs, pace: null, userInitiated: true, cancellationToken)
                        .ConfigureAwait(false);
                    var row = runtime.DestinationSync.Find(set.Id, local.Name);
                    lines.Add(row is { State: DestinationSyncState.InSync }
                        ? $"destination '{local.Name}' converged"
                        : $"destination '{local.Name}' did not converge: {row?.LastError ?? row?.State.ToString() ?? "no ledger row"}");
                    break;

                case { Kind: DestinationKind.Peer } peer:
                    lines.Add(await ConvergePeerAsync(runtime, set, peer, archive, reclaim, nowMs, cancellationToken)
                        .ConfigureAwait(false));
                    break;

                default:
                    // Undeclared, so nothing was ever written there to remove;
                    // or an object store, whose next sync converges it to the
                    // keep-set the pending request leaves, and the request is
                    // held until it has (ADR-0080).
                    break;
            }
        }

        return lines;
    }

    private static async ValueTask<string> ConvergePeerAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, DestinationConfiguration destination, ArchiveHandle archive,
        Repository.Crypto.ReclaimAuthority reclaim, ulong nowMs, CancellationToken cancellationToken,
        IReadOnlyCollection<string>? retire = null)
    {
        // A restore of the set under way may read around to this peer's copy,
        // and an instruction has the peer drop what its keep-set does not
        // name. None is sent while one is, whoever runs it; the next granted
        // run converges it (ADR-0172 Amendments 5 and 6).
        if (runtime.RestoreUnderWayOf(set, archive))
        {
            return $"peer '{destination.Name}' held beside a restore: not instructed while a restore of the set is "
                + "under way; the next granted run converges it";
        }

        byte[] Sign(byte[] signed)
        {
            var generation = archive.Repository.CurrentMetadataGeneration;
            var seed = reclaim.SeedFor(generation);
            try
            {
                using var signer = Repository.Crypto.RepositorySigner.FromSeed(seed, generation);
                return signer.Sign(signed);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(seed);
            }
        }

        retire ??= await RetirableAtPeerAsync(runtime, set, destination, archive, cancellationToken)
            .ConfigureAwait(false);
        var receipt = new ReceiptFate();
        await PushToPeerAsync(runtime, set, destination, archive, nowMs, cancellationToken, Sign, receipt, retire: retire)
            .ConfigureAwait(false);

        var row = runtime.DestinationSync.Find(set.Id, destination.Name);
        return row is { State: DestinationSyncState.InSync }
            ? $"peer '{destination.Name}' converged under the grant: {receipt}"
            : $"peer '{destination.Name}' did not converge: {row?.LastError ?? row?.State.ToString() ?? "no ledger row"}";
    }

    private static void ReportConvergence(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ushort formatVersion,
        Retention.ConvergenceRefusal? refusal, ulong nowMs)
    {
        var key = $"convergence-unavailable:{set.Id}:{destinationName}";
        if (refusal is not { } reason)
        {
            runtime.Notices.Resolve(key, nowMs);
            return;
        }

        if (reason == Retention.ConvergenceRefusal.NewerFormat)
        {
            runtime.Notices.Raise(
                key,
                $"destination '{destinationName}' of set '{set.Name}' received a whole copy instead of its "
                + $"retention keep-set: the set is at format {formatVersion}, newer than format "
                + $"{Domain.FormatLimits.LatestFormatVersion}, the newest this build writes, so which of its objects are live "
                + "is not this build's to judge. It keeps history it was configured to drop until a build that "
                + $"writes format {formatVersion} converges it (ADR-0066 Amendment 1).",
                nowMs);
            return;
        }

        var cause = reason switch
        {
            Retention.ConvergenceRefusal.UndecodableSnapshots =>
                "the staging archive holds snapshots it cannot decode",
            Retention.ConvergenceRefusal.LaggingListing =>
                "the archive's store cannot promise that a listing shows everything it holds, so a keep-set "
                + "built from one could trim away a snapshot this machine simply has not seen yet",
            Retention.ConvergenceRefusal.UnlocatedObjects =>
                "the keep-set reaches an object the set's catalogue places in no blob, so which of the "
                + "destination's blobs holds it cannot be said",
            _ => "the keep-set's closure would not walk cleanly in the staging archive",
        };
        runtime.Notices.Raise(
            key,
            $"destination '{destinationName}' of set '{set.Name}' received a whole copy instead of its "
            + $"retention keep-set: {cause}. Its policy is not being applied and it will keep history it was "
            + "configured to drop until staging is repaired — run `check` to find the damage.",
            nowMs);
    }

    /// <summary>
    /// The stamp a passed verification hands the success it proved, so the
    /// two reach the ledger in one write; null when it proved nothing, which
    /// is no proof at all.
    /// </summary>
    /// <param name="verification">The pass's outcome, with no failures.</param>
    /// <param name="population">Objects eligible when the sample was drawn.</param>
    /// <param name="syncedSequence">The sequence the sync covered, stamped as the one the sample covered.</param>
    /// <param name="nextCursor">Where the next pass's rotation resumes.</param>
    private static VerificationStamp? ProofOf(
        Replication.VerificationOutcome verification, int population, ulong syncedSequence, string? nextCursor) =>
        verification.ProvedSomething
            ? new VerificationStamp(
                verification.Passed, population, syncedSequence, nextCursor,
                verification.Sealed, verification.Digest, verification.Chunk)
            : null;

    /// <summary>
    /// A failed proof is a durable finding, never a silent retry (FR-VER-005):
    /// the pair's row goes <see cref="DestinationSyncState.Failed"/> — so the
    /// destination stops counting toward protection and the trim gate — and a
    /// notice names the destination and the first unproven key until a human
    /// acknowledges it.
    /// </summary>
    private static void RecordVerificationFailure(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName,
        Replication.VerificationOutcome verification, int sampled, ulong nowMs, string? failedProof = null)
    {
        var summary = $"verification failed: {verification.Failed.Count} of {sampled} sampled range(s) "
            + $"could not be proven, first '{verification.Failed[0]}'"
            + (failedProof is null ? string.Empty : $"; {failedProof}");
        runtime.DestinationSync.RecordFailure(
            set.Id, destinationName, DestinationSyncState.Failed, summary, nowMs);
        runtime.Notices.Raise(
            $"verification-failed:{set.Id}:{destinationName}",
            $"Destination '{destinationName}' failed verification for set '{set.Name}': "
            + $"{verification.Failed.Count} of {sampled} sampled range(s) unproven (first: '{verification.Failed[0]}'). "
            + (failedProof is null ? string.Empty : $"Of the backup under proof there, {failedProof}. ")
            + "Its copy may be damaged or withheld; it does not count toward protection until a sync verifies clean.",
            nowMs);
    }

    /// <summary>
    /// Where a failed pass leaves the proof of the newest backup, when a blob
    /// of that backup is one that did not prove
    /// ([ADR-0199](../../docs/adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md)
    /// Amendment 4): the proof moves past what the pass did prove up to the
    /// first blob it did not, the ledger names that blob, and the words name
    /// the backup it belongs to and the newest proven at the destination.
    /// </summary>
    /// <remarks>
    /// A failed blob the proof did not ask about, found by the rotation, may
    /// belong to any backup kept, so it names none.
    /// </remarks>
    /// <returns>The words for the failure and its notice; null where no blob of the backup under proof failed.</returns>
    private static string? RecordFailedProof(
        ServiceRuntime runtime, BackupSetConfiguration set, string destinationName, ArchiveHandle archive,
        string? newestSnapshot, DestinationSyncRecord? previous, VerificationSampler.NewBackupRequest? newBackup,
        VerificationSampler.SamplePlan plan, Replication.VerificationOutcome verification,
        IReadOnlyCollection<string> answered, ulong nowMs)
    {
        if (newBackup is null || newestSnapshot is null)
        {
            return null;
        }

        var asked = plan.NewBackup.Select(sample => sample.Key).ToList();
        var ofTheBackup = new HashSet<string>(asked, StringComparer.Ordinal);
        if (verification.Failed.FirstOrDefault(ofTheBackup.Contains) is not { } failed)
        {
            return null;
        }

        var step = NewBackupProof.Advance(
            newestSnapshot, previous?.ProvenSnapshot, previous?.ProvingSnapshot, previous?.ProvingCursor,
            asked, answered.ToHashSet(StringComparer.Ordinal), plan.NewBackupRemaining,
            previous?.ProvingBlobsProven);
        runtime.DestinationSync.RecordNewBackupProof(
            set.Id, destinationName, step.Proven, step.Proving, step.Cursor, nowMs, step.BlobsProven, step.BlobsLeft, failed);
        var standing = step.Proven is { } proven
            ? $"the newest backup proven here is {NewBackupProof.NameOf(archive, set, proven)}"
            : "no backup is proven here yet";
        return $"'{failed}' belongs to {NewBackupProof.NameOf(archive, set, newestSnapshot)}, which is not proven here; {standing}";
    }
}
