using FallbackPlan.Api;
using FallbackPlan.Application;
using FallbackPlan.Domain.Diagnostics;

namespace FallbackPlan.Agent;

/// <summary>
/// Retires a direct-ship set's leftover staging archive once deleting it
/// costs nothing (FR-DEST-016): asked by a person through the retirement
/// command, and by each pass of a service that converts staging sets
/// (ADR-0233 §2).
/// </summary>
internal static class StagingRetirement
{
    /// <summary>
    /// Retires the set's staging archive, or says why not. Refused while any
    /// blob a listed snapshot reaches is held by no destination, or any
    /// metadata the flip's migration needed is held by staging alone.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="configuration">The configuration the set was read from.</param>
    /// <param name="set">The set whose staging archive to retire.</param>
    /// <param name="peerHoldings">
    /// The blobs each peer the set names declared holding when the pass's own
    /// push to it ended, by destination name; null where no pass pushed, and
    /// a set beside a peer is then refused.
    /// </param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>The refusal, null when the archive was retired; and how many blobs no live snapshot reached went with it.</returns>
    internal static async ValueTask<(ServiceError? Refusal, long Discarded)> RetireAsync(
        ServiceRuntime runtime, ClientConfiguration configuration, BackupSetConfiguration set,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? peerHoldings, CancellationToken cancellationToken)
    {
        if (!set.DirectShip)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused,
                $"Backup set '{set.Name}' is not direct-ship; its staging archive is where its backups live."), 0L);
        }

        var stagingPath = runtime.ArchivePath(set.Id);
        if (!File.Exists(Path.Combine(stagingPath, Repository.RepositoryLifecycle.DescriptorKey.Value)))
        {
            return (new ServiceError(
                ServiceErrorReason.Refused, $"Backup set '{set.Name}' holds no staging archive to retire."), 0L);
        }

        // The archive names the repository id every replica directory is
        // keyed by — one open, outside the loop, because it answers the same
        // for every destination.
        var archive = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
        if (archive is null)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused, $"Backup set '{set.Name}' has no archive open to compare against."), 0L);
        }

        // The union of what the destinations hold. Reachability is required
        // of every referenced destination: an absent drive or store might be
        // the only holder of something staging is about to stop holding.
        var union = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in set.Destinations)
        {
            var declared = configuration.FindDestination(reference.Ref);
            if (declared is { Kind: DestinationKind.Peer })
            {
                // Nothing but a push asks a peer what it holds, and this
                // check makes none; a declaration older than the pass that
                // made it is not taken for what the peer holds now.
                if (peerHoldings?.GetValueOrDefault(declared.Name) is not { } held)
                {
                    return (new ServiceError(
                        ServiceErrorReason.Refused,
                        $"Destination '{declared.Name}' is a peer, and what a peer holds is known only to a push "
                        + "to it; the service's next pass retires this archive once its push has brought every "
                        + "destination in sync (ADR-0233)."), 0L);
                }

                union.UnionWith(held);
                continue;
            }

            if (declared is not null && declared.Kind.IsObjectStore())
            {
                var refusal = await ListStoreAsync(runtime, declared, archive, union, cancellationToken)
                    .ConfigureAwait(false);
                if (refusal is not null)
                {
                    return (refusal, 0L);
                }

                continue;
            }

            if (declared is not { Kind: DestinationKind.LocalPath } destination)
            {
                continue;
            }

            if (destination.AddressDefect is { } defect)
            {
                return (new ServiceError(
                    ServiceErrorReason.Refused, $"Destination '{destination.Name}': {defect}"), 0L);
            }

            if (!Directory.Exists(destination.Path))
            {
                return (new ServiceError(
                    ServiceErrorReason.Refused,
                    $"Destination '{destination.Name}' at '{destination.Path}' is not reachable; retirement "
                    + "needs every destination present to prove nothing would be lost."), 0L);
            }

            var replica = new Storage.Local.LocalFileSystemObjectStore(
                Path.Combine(destination.Path!, archive.Repository.RepositoryId.ToString()));
            await foreach (var entry in replica.ListAsync(
                Storage.Abstractions.ObjectPrefix.All, Storage.Abstractions.ListOptions.Default, cancellationToken)
                .ConfigureAwait(false))
            {
                union.Add(entry.Key.Value);
            }
        }

        // What retirement could actually cost is narrower than what staging
        // happens to hold, and the difference is the whole of this gate. The
        // flip copied every non-blob object into the metadata store
        // (ADR-0046), so only blob content can be lost here — and only blob
        // content that a snapshot the repository still lists can reach. An
        // object outside that closure is not history anybody is owed, and no
        // pass will ever carry it: the copy follows the snapshot graph and,
        // under a per-destination policy, the keep-set closure (FR-GC-010),
        // so a blob a policy stranded or an interrupted run left behind is
        // invisible to it. Demanding one anyway refused retirement for ever
        // and made the archive's disk space the hostage, which is the one
        // thing retirement exists to release.
        var survey = await Retention.StagingMark.SurveyAsync(
            archive.Store, archive.Repository, cancellationToken).ConfigureAwait(false);
        if (survey.Undecodable.Count > 0)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused,
                $"{survey.Undecodable.Count} snapshot object(s) will not decode, so what the staging archive "
                + "still owes cannot be established; run the verify verb before retiring."), 0L);
        }

        using var reader = new Repository.RepositoryReader(
            archive.Repository.RepositoryId, archive.Repository.Keys, archive.Store);
        await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

        var (reachable, unwalkable) = await Retention.StagingMark.MarkAsync(
            reader, survey.Snapshots, cancellationToken).ConfigureAwait(false);
        if (unwalkable.Count > 0)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused,
                $"{unwalkable.Count} manifest(s) in the live history would not read, so nothing here can "
                + "prove the archive is safe to delete; run the verify verb before retiring."), 0L);
        }

        var needed = reader.Blobs
            .Where(blob => blob.Records.Any(record => reachable.Contains(record.ObjectId)))
            .Select(blob => blob.StoreKey.Value)
            .ToHashSet(StringComparer.Ordinal);

        // The metadata plane's own safety check. Migration is idempotent and
        // runs at the first open after the flip, so this should hold of every
        // set that got here — but it is the one way a non-blob object could
        // exist in staging alone, and deleting the only copy of an index
        // delta is not something to discover afterwards.
        var metadata = new Storage.Local.LocalFileSystemObjectStore(runtime.SetMetadataPath(set.Id));
        var metadataHeld = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var entry in metadata.ListAsync(
            Storage.Abstractions.ObjectPrefix.All, Storage.Abstractions.ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            metadataHeld.Add(entry.Key.Value);
        }

        var staging = new Storage.Local.LocalFileSystemObjectStore(stagingPath);
        var missing = new List<string>();
        var unmigrated = new List<string>();
        var stagingOnlyDeltas = new List<(string Key, Domain.Identifiers.DeltaId DeltaId)>();
        var discarded = 0L;
        await foreach (var entry in staging.ListAsync(
            Storage.Abstractions.ObjectPrefix.All, Storage.Abstractions.ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            var key = entry.Key.Value;
            if (key.StartsWith("tombstones/", StringComparison.Ordinal)
                || key.StartsWith("leases/", StringComparison.Ordinal)
                || union.Contains(key))
            {
                continue;
            }

            if (!key.StartsWith("blobs/", StringComparison.Ordinal))
            {
                if (!metadataHeld.Contains(key))
                {
                    if (Repository.Packing.MetadataStoreKeys.TryParseIndexDelta(entry.Key, out var deltaId))
                    {
                        stagingOnlyDeltas.Add((key, deltaId));
                    }
                    else
                    {
                        unmigrated.Add(key);
                    }
                }

                continue;
            }

            // A blob the reader could not open is absent from `needed` by
            // construction, and that is the right answer: damaged bytes no
            // restore can use are not a reason to hold the archive. The
            // count says so rather than letting it pass in silence.
            if (needed.Contains(key))
            {
                missing.Add(key);
            }
            else
            {
                discarded++;
            }
        }

        // A delta the metadata store no longer holds at its key may be one it
        // retired (07 §7): migrated, carried by a checkpoint there, and then
        // deleted. A reader of the metadata store applies it from that
        // checkpoint, so staging's copy is not the only one.
        if (stagingOnlyDeltas.Count > 0)
        {
            using var retirer = new Repository.Index.DeltaRetirer(
                metadata, archive.Repository.RepositoryId, archive.Repository.Credential);
            var carried = await retirer.CarriedAsync(
                stagingOnlyDeltas.Select(delta => delta.DeltaId), cancellationToken).ConfigureAwait(false);
            unmigrated.AddRange(stagingOnlyDeltas.Where(delta => !carried.Contains(delta.DeltaId)).Select(delta => delta.Key));
        }

        if (unmigrated.Count > 0)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused,
                $"{unmigrated.Count} metadata object(s) — {Sample(unmigrated)} — are held by the staging "
                + "archive alone and never reached this set's metadata store; the flip's migration did not "
                + "complete, and retiring now would delete the only copy."), 0L);
        }

        if (missing.Count > 0)
        {
            return (new ServiceError(
                ServiceErrorReason.Refused,
                $"{missing.Count} blob(s) the live history still needs — {Sample(missing)} — have reached no "
                + "destination; run a scheduler pass (or the sync verb) to finish seeding, then retire again."), 0L);
        }

        try
        {
            Directory.Delete(stagingPath, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (new ServiceError(ServiceErrorReason.Failed, exception.Message), 0L);
        }

        var nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        runtime.Notices.Resolve($"staging-retirable:{set.Id}", nowMs);
        return (null, discarded);
    }

    /// <summary>
    /// At a pass, retires the staging archive of each direct-ship set whose
    /// destinations the pass's catch-up has brought in sync, and says so in
    /// a notice a person acknowledges. A set with a live run is left until
    /// the run settles, since the run may still read staging for content it
    /// reuses.
    /// </summary>
    /// <param name="runtime">The service.</param>
    /// <param name="now">The pass's clock.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>A task that completes once every set has been considered.</returns>
    internal static async Task RetireDrainedAsync(
        ServiceRuntime runtime, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!runtime.Options.ConvertsStagingSets)
        {
            return;
        }

        var logger = runtime.LoggerFor(typeof(StagingRetirement));
        var configuration = runtime.Configuration;
        var declarations = runtime.PeerDeclarations.TakeAll();
        foreach (var set in configuration.BackupSets)
        {
            // The check reads the whole staging archive, so it is made only
            // once every destination's catch-up has succeeded: before that
            // it would be refused, at that cost, every pass.
            if (!set.DirectShip
                || !File.Exists(Path.Combine(runtime.ArchivePath(set.Id), Repository.RepositoryLifecycle.DescriptorKey.Value))
                || Scheduler.LiveBackupOf(runtime, set.Id) is not null
                || !set.Destinations.All(reference =>
                    runtime.DestinationSync.Find(set.Id, reference.Ref) is { State: DestinationSyncState.InSync }))
            {
                continue;
            }

            ServiceError? refusal;
            long discarded;
            try
            {
                (refusal, discarded) = await RetireAsync(
                        runtime, configuration, set, declarations.GetValueOrDefault(set.Id), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.StagingArchiveKept(logger, new LogLabel(set.Name), exception.Message);
                continue;
            }

            if (refusal is not null)
            {
                Log.StagingArchiveKept(logger, new LogLabel(set.Name), refusal.Message);
                continue;
            }

            Log.StagingArchiveRetired(logger, new LogLabel(set.Name), discarded);
            runtime.Notices.Raise(
                $"staging-retired:{set.Id}",
                $"Set '{set.Name}': the staging archive this machine kept for it was retired, now that its "
                + "destinations hold every backup it held"
                + (discarded > 0 ? $"; {discarded} blob(s) no remaining backup used went with it" : string.Empty)
                + ". The set ships straight to its destinations and keeps no copy of its backups here (ADR-0233).",
                (ulong)now.ToUnixTimeMilliseconds());
        }
    }

    /// <summary>
    /// Adds what an object store holds of the set's replica to the union, or
    /// says why it cannot be read: as for a local path, a store that does not
    /// answer cannot be shown to hold what staging is about to stop holding.
    /// </summary>
    private static async ValueTask<ServiceError?> ListStoreAsync(
        ServiceRuntime runtime, DestinationConfiguration destination, ArchiveHandle archive, HashSet<string> union,
        CancellationToken cancellationToken)
    {
        Storage.Abstractions.IPrefixedObjectStore? store;
        string? cannotOpen;
        try
        {
            store = StoreComposition.OpenObjectStore(
                runtime, destination, archive.Repository.RepositoryId.ToString(), out cannotOpen);
        }
        catch (Domain.ClientStateException damaged)
        {
            return new ServiceError(ServiceErrorReason.Refused, $"Destination '{destination.Name}': {damaged.Message}");
        }

        if (store is null)
        {
            return new ServiceError(ServiceErrorReason.Refused, $"Destination '{destination.Name}': {cannotOpen}");
        }

        try
        {
            await foreach (var entry in store.ListAsync(
                Storage.Abstractions.ObjectPrefix.All, Storage.Abstractions.ListOptions.Default, cancellationToken)
                .ConfigureAwait(false))
            {
                union.Add(entry.Key.Value);
            }
        }
        catch (Storage.Abstractions.StoreUnavailableException unavailable)
        {
            return new ServiceError(
                ServiceErrorReason.Refused,
                $"Destination '{destination.Name}' is not reachable ({unavailable.Message}); retirement needs "
                + "every destination present to prove nothing would be lost.");
        }

        return null;
    }

    /// <summary>
    /// Up to three keys of a refusal's evidence, so the message names
    /// something the operator can go and look at rather than a bare count.
    /// </summary>
    private static string Sample(List<string> keys) =>
        string.Join(", ", keys.Take(3)) + (keys.Count > 3 ? ", …" : string.Empty);
}
