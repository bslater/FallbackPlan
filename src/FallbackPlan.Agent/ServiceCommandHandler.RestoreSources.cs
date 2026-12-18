using FallbackPlan.Agent.Resources;
using FallbackPlan.Api;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Agent;

/// <summary>
/// The restore-source surface (ADR-0041): opening a per-set repository —
/// the set's own archive, local-path replica, or a peer's replica — as a handle
/// the source-aware restore verbs read through, and closing it again. A
/// person opens one only under a restore grant derived from the set's
/// passphrase (ADR-0042 §5), and a source so opened is the proof every verb
/// that names a backup's files asks for (FR-WOR-007, ADR-0089). Nothing
/// passphrase-shaped crosses the contract but the sealed grant (NFR-SEC-009).
/// </summary>
public sealed partial class ServiceCommandHandler
{
    /// <summary>
    /// Whether this caller must prove the passphrase before a backup's file
    /// names are shown it (FR-WOR-007): every caller but the service's own work,
    /// which reads the structure plane on the write bundle alone (FR-WOR-003).
    /// </summary>
    private bool NamesNeedThePassphrase => Scope != CallerScope.Service;

    /// <summary>The refusal a caller meets who has not proved the passphrase for what it asks.</summary>
    /// <param name="refusal">The refusal, which names what was asked.</param>
    private static ServiceError PassphraseNeeded(string refusal) => new(ServiceErrorReason.Refused, refusal);

    /// <summary>
    /// The source a command names as its proof of the passphrase, or why it
    /// is not one (FR-WOR-007): none named, expired, opened without a grant,
    /// unlocked by another session, or another set's. Null for the service's
    /// own work, which needs no proof.
    /// </summary>
    /// <param name="sourceId">The source the command names.</param>
    /// <param name="sessionId">The session the command came from.</param>
    /// <param name="setId">The set whose files the command names, when one set's; null when the source decides.</param>
    /// <param name="unproved">The refusal for a caller who has proved nothing, which names what was asked.</param>
    private ServiceError? RefuseUnproved(string? sourceId, string? sessionId, string? setId, string unproved)
    {
        if (!NamesNeedThePassphrase)
        {
            return null;
        }

        if (sourceId is null)
        {
            return PassphraseNeeded(unproved);
        }

        var handle = runtime.RestoreSources.Find(sourceId);
        if (handle is null)
        {
            return new ServiceError(
                ServiceErrorReason.NotFound, Strings.ServiceCommandHandler_RestoreSourceExpired);
        }

        if (handle.ReadAuthority is null)
        {
            return PassphraseNeeded(unproved);
        }

        if (!string.Equals(handle.SessionId, sessionId, StringComparison.Ordinal))
        {
            return new ServiceError(
                ServiceErrorReason.Refused,
                Strings.ServiceCommandHandler_RestoreSourceOfAnotherSession);
        }

        return setId is null || string.Equals(handle.SetId, setId, StringComparison.Ordinal)
            ? null
            : new ServiceError(
                ServiceErrorReason.InvalidArgument,
                Strings.FormatServiceCommandHandler_RestoreSourceOfAnotherSet(handle.SetName, SetNameOf(setId)));
    }
    /// <summary>
    /// What a restore verb reads through: either an open source handle or
    /// the lookup through the sets' own archives, reduced to one shape so the plan probe and
    /// the run body exist once.
    /// </summary>
    /// <param name="Store">The store the restore reads first.</param>
    /// <param name="RepositoryId">The repository's identity.</param>
    /// <param name="Keys">The repository's keys.</param>
    /// <param name="OpenCatalogue">Opens a read connection on the catalogue that answers for the store.</param>
    /// <param name="Source">The open source handle, or null for the lookup through the sets' own archives.</param>
    /// <param name="Set">
    /// The set whose own archive this is, when it is one — with
    /// <paramref name="Archive"/>, what lets the restore read around damage
    /// from the set's other copies (FR-RST-007). Null for a destination's
    /// replica, which is read alone.
    /// </param>
    /// <param name="Archive">The set's archive, when <paramref name="Set"/> is.</param>
    private sealed record RestoreContext(
        Storage.Abstractions.IObjectStore Store,
        Domain.Identifiers.RepositoryId RepositoryId,
        RepositoryKeySet Keys,
        Func<CatalogueDb> OpenCatalogue,
        OpenRestoreSourceHandle? Source,
        Application.BackupSetConfiguration? Set = null,
        ArchiveHandle? Archive = null)
    {
        /// <summary>
        /// The set's other copies to read around damage from, or null when
        /// this restore reads one copy alone. Disposed with the run: a peer
        /// dialled for it is hung up afterwards.
        /// </summary>
        public SetCopies? OtherCopies(ServiceRuntime runtime) =>
            Set is null || Archive is null
                ? null
                : new SetCopies(runtime, Set, Archive, excluding: null, userInitiated: true);
    }

    /// <summary>
    /// Resolves the context a restore verb runs against. With a source id,
    /// the handle answers (touched, so the idle sweep sees a live wizard);
    /// without one, the sets' own archives are searched for the snapshot —
    /// today's path, byte for byte.
    /// </summary>
    private async ValueTask<(RestoreContext? Context, ServiceError? Error)> ResolveRestoreContextAsync(
        string? sourceId, byte[] snapshotId, string snapshotHex, CancellationToken cancellationToken)
    {
        if (sourceId is null)
        {
            var found = await FindArchiveBySnapshotAsync(snapshotId, cancellationToken).ConfigureAwait(false);
            return found is not { } located
                ? (null, new ServiceError(
                    ServiceErrorReason.NotFound, Strings.FormatServiceCommandHandler_NoSetHoldsSnapshot(snapshotHex)))
                : (new RestoreContext(
                    located.Archive.Store, located.Archive.Repository.RepositoryId, located.Archive.Repository.Keys,
                    located.Archive.OpenReadCatalogue, Source: null, located.Set, located.Archive), null);
        }

        var handle = runtime.RestoreSources.Find(sourceId);
        if (handle is null)
        {
            return (null, new ServiceError(
                ServiceErrorReason.NotFound, Strings.ServiceCommandHandler_RestoreSourceExpired));
        }

        // Only the set's own archive reads around damage. A destination
        // opened by name is read alone: a drill restores through it to prove
        // that copy restores, and one that read around its damage would pass.
        var set = handle.IsSetArchive
            ? runtime.Configuration.BackupSets.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, handle.SetId, StringComparison.Ordinal))
            : null;
        var archive = set is null
            ? null
            : await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
        return (new RestoreContext(
            handle.Store, handle.RepositoryId, handle.Keys, handle.OpenReadCatalogue, handle,
            archive is null ? null : set, archive), null);
    }

    /// <summary>
    /// Opens a restore source and answers its snapshots. On the reader lane:
    /// a replica open costs an Argon2 derivation plus a catalogue rebuild,
    /// which is heavy read work exactly like a restore.
    /// </summary>
    private async ValueTask<ServiceResult> OpenRestoreSourceAsync(
        OpenRestoreSourceCommand command, CancellationToken cancellationToken)
    {
        // Abandoned wizards are reclaimed on the verbs that touch the
        // registry — cheap, and always before growing it.
        await runtime.RestoreSources.SweepAsync().ConfigureAwait(false);

        var set = runtime.Configuration.FindSet(command.SetName);
        if (set is null)
        {
            return new ServiceError(
                ServiceErrorReason.NotFound, Strings.FormatServiceCommandHandler_NoBackupSetNamed(command.SetName));
        }

        var sourceId = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

        OpenRestoreSourceHandle handle;
        var warnings = new List<string>();
        if (command.DestinationName is null)
        {
            // A set's local store holds metadata only; the content is read
            // through the sink from whichever destination holds it (ADR-0046).
            var archive = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
            if (archive is null)
            {
                return new ServiceError(
                    ServiceErrorReason.NotFound,
                    Strings.FormatServiceCommandHandler_SetNeverBackedUp(set.Name));
            }

            if (command.Envelope is null && NamesNeedThePassphrase)
            {
                return PassphraseNeeded(Strings.ServiceCommandHandler_OpeningNeedsPassphrase);
            }

            handle = new OpenRestoreSourceHandle
            {
                SourceId = sourceId,
                SetId = set.Id,
                SetName = set.Name,
                IsSetArchive = true,
                Location = Strings.ServiceCommandHandler_SetMetadataStoreLocation,
                Store = archive.Store,
                OwnedRepository = null,
                RepositoryId = archive.Repository.RepositoryId,
                Keys = archive.Repository.Keys,
                CataloguePath = archive.CataloguePath,
                CatalogueLogger = runtime.LoggerFor<CatalogueDb>(),
                CacheDirectory = null,
            };
        }
        else
        {
            var destination = runtime.Configuration.FindDestination(command.DestinationName);
            if (destination is null)
            {
                return new ServiceError(
                    ServiceErrorReason.NotFound, Strings.FormatServiceCommandHandler_NoDestinationNamed(command.DestinationName));
            }

            // Before the replica is opened, which is a catalogue rebuild and,
            // at a peer, a dial: a person with no grant gets nothing of it.
            if (command.Envelope is null && NamesNeedThePassphrase)
            {
                return PassphraseNeeded(Strings.ServiceCommandHandler_OpeningNeedsPassphrase);
            }

            switch (destination.Kind)
            {
                case Application.DestinationKind.LocalPath:
                    var (opened, refusal) = await OpenReplicaSourceAsync(
                        sourceId, set, destination, warnings, cancellationToken).ConfigureAwait(false);
                    if (opened is null)
                    {
                        return refusal!;
                    }

                    handle = opened;
                    break;

                case Application.DestinationKind.Peer:
                    var (peerOpened, peerRefusal) = await OpenPeerSourceAsync(
                        sourceId, set, destination, warnings, cancellationToken).ConfigureAwait(false);
                    if (peerOpened is null)
                    {
                        return peerRefusal!;
                    }

                    handle = peerOpened;
                    break;

                case Application.DestinationKind.S3 or Application.DestinationKind.AzureBlob:
                    var (storeOpened, storeRefusal) = await OpenObjectStoreSourceAsync(
                        sourceId, set, destination, warnings, cancellationToken).ConfigureAwait(false);
                    if (storeOpened is null)
                    {
                        return storeRefusal!;
                    }

                    handle = storeOpened;
                    break;

                default:
                    return new ServiceError(
                        ServiceErrorReason.InvalidArgument,
                        Strings.FormatServiceCommandHandler_DestinationCannotServeRestores(destination.Name, destination.Kind));
            }
        }

        if (command.Envelope is not null)
        {
            var grantRefusal = AttachReadAuthority(handle, command.Envelope);
            if (grantRefusal is not null)
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                return grantRefusal;
            }
        }

        var snapshots = new List<SnapshotDescriptor>();
        using (var catalogue = handle.OpenReadCatalogue())
        {
            // Oldest first, the reverse of list_snapshots: the wizard's
            // effective-date step reads the list as a timeline, taking the
            // last snapshot at or before the date and calling the first the
            // earliest.
            foreach (var row in catalogue.EnumerateSnapshots().Reverse())
            {
                snapshots.Add(new SnapshotDescriptor(
                    Convert.ToHexStringLower(row.SnapshotId.Span),
                    Convert.ToHexStringLower(row.BackupSetId.Span),
                    row.CapturedAt,
                    row.CaptureStatus,
                    catalogue.CountFiles(row.SnapshotId.Span),
                    Destinations: null,
                    ConsistencyMethod: row.ConsistencyMethod,
                    ObservedClockSkewMs: row.ObservedClockSkewMs));
            }
        }

        handle.SessionId = command.SessionId;
        runtime.RestoreSources.Add(handle);
        return new RestoreSourceOpenedResult(sourceId, set.Name, handle.Location, snapshots, warnings);
    }

    /// <summary>
    /// Whether the restore sources this handler opens read through their
    /// destination's transfer limit (NFR-PERF-013, ADR-0074). Set only on the
    /// handler a background drill restores through; every handler that serves
    /// a person leaves it false, so a person's restore is never paced.
    /// </summary>
    internal bool PacesRestoreSources { get; init; }

    /// <summary>
    /// Whether this handler is the one a drill restores its samples through
    /// (ADR-0115 Amendment 1). Its restores are the service's own, never a
    /// person's: each is under way while it runs, so a retention pass holds
    /// its set's blobs, but none is on record, noticed, kept as a receipt or
    /// left with parts, however it ends. Every handler that serves a person
    /// leaves it false.
    /// </summary>
    internal bool RestoresForADrill { get; init; }

    private Application.BackgroundPace? SourcePacing(Application.DestinationConfiguration destination) =>
        PacesRestoreSources ? runtime.Pacing.PaceFor(runtime.Configuration, destination) : null;

    /// <summary>
    /// Opens a local-path destination's replica of one set as a source: the
    /// replica directory is a complete repository (the owner's own bytes),
    /// opened with the runtime's passphrase and given a throwaway catalogue
    /// rebuilt from its own index plane — checkpoint plus deltas, metadata
    /// reads only.
    /// </summary>
    private async ValueTask<(OpenRestoreSourceHandle? Handle, ServiceError? Refusal)> OpenReplicaSourceAsync(
        string sourceId,
        Application.BackupSetConfiguration set,
        Application.DestinationConfiguration destination,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(destination.Path) || !Directory.Exists(destination.Path))
        {
            return (null, new ServiceError(
                ServiceErrorReason.Unavailable,
                Strings.FormatServiceCommandHandler_DestinationNotReachableAt(destination.Name, destination.Path)));
        }

        // The replica lives under the destination at the REPOSITORY id
        // (ADR-0034; FanOut composes the same path). The set's archive
        // names it directly; with that archive lost — the very scenario replica
        // restore exists for — each candidate directory is tried until one
        // both unlocks and holds this set's snapshots.
        var candidates = new List<string>();
        var staging = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
        if (staging is not null)
        {
            candidates.Add(Path.Combine(destination.Path, staging.Repository.RepositoryId.ToString()));
        }
        else
        {
            candidates.AddRange(Directory.GetDirectories(destination.Path));
        }

        var setId = Convert.FromHexString(set.Id);
        foreach (var replicaRoot in candidates)
        {
            if (!File.Exists(Path.Combine(replicaRoot, RepositoryLifecycle.DescriptorKey.Value)))
            {
                continue;
            }

            var store = PacedObjectStore.Over(StoreComposition.OpenLocal(replicaRoot), SourcePacing(destination));
            OpenedRepository repository;
            try
            {
                repository = await OpenSourceRepositoryAsync(set, store, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is KeyUnwrapFailedException or RepositoryOpenException)
            {
                // Another owner's replica, or damage — either way not this
                // set's; keep looking rather than failing the open.
                warnings.Add(Strings.FormatServiceCommandHandler_LocalReplicaWouldNotOpen(Path.GetFileName(replicaRoot), exception.Message));
                continue;
            }

            var handle = await BuildSourceAsync(
                sourceId, set, setId, destination.Name, store, repository, transport: null,
                warnings, cancellationToken).ConfigureAwait(false);
            if (handle is null)
            {
                repository.Dispose();
                continue;
            }

            return (handle, null);
        }

        return (null, new ServiceError(
            ServiceErrorReason.NotFound,
            warnings.Count == 0
                ? Strings.FormatServiceCommandHandler_DestinationHoldsNoReadableReplica(destination.Name, set.Name)
                : Strings.FormatServiceCommandHandler_DestinationHoldsNoReadableReplicaSaying(
                    destination.Name, set.Name, string.Join("; ", warnings))));
    }

    /// <summary>
    /// Opens a peer destination's replica of one set over the retrieval
    /// session (peer-protocol 07). The repository id comes from the set's
    /// archive when one is alive; with that archive lost, the destination's owner
    /// inventory names what this hub owns there and each candidate is tried
    /// until one holds the set's snapshots.
    /// </summary>
    private async ValueTask<(OpenRestoreSourceHandle? Handle, ServiceError? Refusal)> OpenPeerSourceAsync(
        string sourceId,
        Application.BackupSetConfiguration set,
        Application.DestinationConfiguration destination,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var setId = Convert.FromHexString(set.Id);
        List<string> candidates;
        try
        {
            var staging = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
            if (staging is not null)
            {
                candidates = [staging.Repository.RepositoryId.ToString()];
            }
            else
            {
                // The owner inventory (07 §3.5): what this hub owns there.
                var inventory = await PeerRetrievalClient.DialAsync(
                    runtime, destination, new byte[Protocol.RetrieveOpen.RepositoryIdLength], cancellationToken)
                    .ConfigureAwait(false);
                await using (inventory.ConfigureAwait(false))
                {
                    var page = await inventory.ListPageAsync(string.Empty, string.Empty, cancellationToken)
                        .ConfigureAwait(false);
                    candidates = [.. page.Keys];
                }
            }

            foreach (var repositoryIdHex in candidates)
            {
                var client = await PeerRetrievalClient.DialAsync(
                    runtime, destination, Convert.FromHexString(repositoryIdHex), cancellationToken)
                    .ConfigureAwait(false);
                var store = PacedObjectStore.Over(new PeerRetrievalObjectStore(client), SourcePacing(destination));
                OpenedRepository repository;
                try
                {
                    repository = await OpenSourceRepositoryAsync(set, store, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is KeyUnwrapFailedException or RepositoryOpenException)
                {
                    warnings.Add(Strings.FormatServiceCommandHandler_PeerReplicaWouldNotOpen(repositoryIdHex, exception.Message));
                    await client.DisposeAsync().ConfigureAwait(false);
                    continue;
                }

                var handle = await BuildSourceAsync(
                    sourceId, set, setId, destination.Name, store, repository, client,
                    warnings, cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    repository.Dispose();
                    await client.DisposeAsync().ConfigureAwait(false);
                    continue;
                }

                return (handle, null);
            }

            return (null, new ServiceError(
                ServiceErrorReason.NotFound,
                warnings.Count == 0
                    ? Strings.FormatServiceCommandHandler_PeerHoldsNoReadableReplica(destination.Name, set.Name)
                    : Strings.FormatServiceCommandHandler_PeerHoldsNoReadableReplicaSaying(
                        destination.Name, set.Name, string.Join("; ", warnings))));
        }
        catch (Protocol.PeerProtocolException refused)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Failed,
                Strings.FormatServiceCommandHandler_PeerRefusedRetrieval(destination.Name, refused.Message)));
        }
        catch (Exception unreachable) when (unreachable is IOException or System.Net.Sockets.SocketException)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Unavailable,
                Strings.FormatServiceCommandHandler_PeerNotReachable(destination.Name, unreachable.Message)));
        }
    }

    /// <summary>
    /// Opens an object-store destination's replica of one set as a source
    /// (ADR-0091, ADR-0093): the replica under the destination's prefix at the
    /// repository id the set's archive names, or — with that archive lost — each
    /// folder the prefix holds, tried until one both unlocks and holds this
    /// set's snapshots. The local path's search, over a listing.
    /// </summary>
    private async ValueTask<(OpenRestoreSourceHandle? Handle, ServiceError? Refusal)> OpenObjectStoreSourceAsync(
        string sourceId,
        Application.BackupSetConfiguration set,
        Application.DestinationConfiguration destination,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        Storage.Abstractions.IPrefixedObjectStore? prefix;
        string? refusal;
        try
        {
            prefix = StoreComposition.OpenObjectStore(runtime, destination, repositoryIdHex: null, out refusal);
        }
        catch (Domain.ClientStateException damaged)
        {
            return (null, new ServiceError(ServiceErrorReason.Failed, damaged.Message));
        }

        if (prefix is null)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Failed, Strings.FormatServiceCommandHandler_DestinationCannotRead(destination.Name, refusal)));
        }

        var setId = Convert.FromHexString(set.Id);
        try
        {
            List<string> candidates = [];
            var staging = await runtime.ExistingArchiveAsync(set.Id, cancellationToken).ConfigureAwait(false);
            if (staging is not null)
            {
                candidates.Add(staging.Repository.RepositoryId.ToString());
            }
            else
            {
                await foreach (var child in prefix.ListChildrenAsync(cancellationToken).ConfigureAwait(false))
                {
                    candidates.Add(child);
                }
            }

            foreach (var repositoryIdHex in candidates)
            {
                var replica = StoreComposition.OpenObjectStore(runtime, destination, repositoryIdHex, out _)!;
                if (!(await replica.GetMetadataAsync(RepositoryLifecycle.DescriptorKey, cancellationToken)
                        .ConfigureAwait(false)).Found)
                {
                    continue;
                }

                var store = PacedObjectStore.Over(replica, SourcePacing(destination));
                OpenedRepository repository;
                try
                {
                    repository = await OpenSourceRepositoryAsync(set, store, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is KeyUnwrapFailedException or RepositoryOpenException)
                {
                    warnings.Add(Strings.FormatServiceCommandHandler_StoreReplicaWouldNotOpen(repositoryIdHex, exception.Message));
                    continue;
                }

                var handle = await BuildSourceAsync(
                    sourceId, set, setId, destination.Name, store, repository, transport: null,
                    warnings, cancellationToken).ConfigureAwait(false);
                if (handle is null)
                {
                    repository.Dispose();
                    continue;
                }

                return (handle, null);
            }

            return (null, new ServiceError(
                ServiceErrorReason.NotFound,
                warnings.Count == 0
                    ? Strings.FormatServiceCommandHandler_DestinationHoldsNoReadableReplica(destination.Name, set.Name)
                    : Strings.FormatServiceCommandHandler_DestinationHoldsNoReadableReplicaSaying(
                        destination.Name, set.Name, string.Join("; ", warnings))));
        }
        catch (Storage.Abstractions.StoreUnreachableException unreachable)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Unavailable,
                Strings.FormatServiceCommandHandler_DestinationNotReachable(destination.Name, unreachable.Message)));
        }
        catch (Storage.Abstractions.StoreUnavailableException unavailable)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Unavailable,
                Strings.FormatServiceCommandHandler_DestinationNotAvailable(destination.Name, unavailable.Message)));
        }
        catch (IOException refused)
        {
            return (null, new ServiceError(
                ServiceErrorReason.Failed,
                Strings.FormatServiceCommandHandler_DestinationRefusedRead(destination.Name, refused.Message)));
        }
    }

    /// <summary>
    /// Opens a restore-grant envelope and attaches the read authority to the
    /// source handle (ADR-0042 §5). The envelope carries the derived sealing
    /// scalar, sealed to this service's recipient key; the scalar is proved
    /// against the repository's descriptor copy of the sealing public key —
    /// a mismatch is a wrong passphrase at the client and is refused by
    /// name.
    /// </summary>
    private ServiceError? AttachReadAuthority(OpenRestoreSourceHandle handle, string envelopeHex)
    {
        byte[] envelope;
        try
        {
            envelope = Convert.FromHexString(envelopeHex);
        }
        catch (FormatException)
        {
            return new ServiceError(
                ServiceErrorReason.InvalidArgument, Strings.ServiceCommandHandler_RestoreGrantEnvelopeNotHex);
        }

        byte[] scalar;
        try
        {
            scalar = runtime.GrantRecipient.OpenGrant(envelope);
        }
        catch (SealedContentException)
        {
            return new ServiceError(
                ServiceErrorReason.InvalidArgument,
                Strings.ServiceCommandHandler_RestoreGrantEnvelopeDoesNotOpen);
        }

        try
        {
            if (!ContentSealing.PublicKeyOf(scalar).AsSpan().SequenceEqual(handle.Keys.SealingPublicKey))
            {
                return new ServiceError(
                    ServiceErrorReason.InvalidArgument,
                    Strings.ServiceCommandHandler_GrantedKeyDoesNotMatch);
            }

            // The credential the set opens with — its own, or the
            // installation's for a set created after setup — never only the
            // per-set store, which a set-up installation leaves empty.
            using var credential = runtime.TryLoadCredentialFor(handle.SetId);
            if (credential is null)
            {
                return new ServiceError(
                    ServiceErrorReason.Failed,
                    Strings.FormatServiceCommandHandler_SetHoldsNoWriteCredential(handle.SetName));
            }

            handle.ReadAuthority = RepositoryReadAuthority.FromParts(credential, scalar);
            return null;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(scalar);
        }
    }

    /// <summary>
    /// Opens a candidate source repository the way its set opens: a
    /// write-only set with the credential it opens with — its own, or the
    /// installation's — since a v2 replica carries the same descriptor, so
    /// the same bundle proves and opens it (ADR-0042 §5). A candidate no
    /// credential answers for is a stated refusal the probing loops surface
    /// as a warning like any other failed open.
    /// </summary>
    private async ValueTask<OpenedRepository> OpenSourceRepositoryAsync(
        Application.BackupSetConfiguration set,
        Storage.Abstractions.IObjectStore store,
        CancellationToken cancellationToken)
    {
        if (runtime.TryLoadCredentialFor(set.Id) is { } credential)
        {
            using (credential)
            {
                return await RepositoryLifecycle.OpenAsync(
                        store, credential, cancellationToken, runtime.LoggerFor(typeof(RepositoryLifecycle)),
                        // A restore source is read: the store may be a peer's
                        // replica, which has no put at all.
                        Repository.StoreUse.ReadingOnly)
                    .ConfigureAwait(false);
            }
        }

        throw new RepositoryOpenException(
            Strings.FormatServiceCommandHandler_NoWriteCredential(set.Name));
    }

    /// <summary>
    /// The shared tail of every replica open: a throwaway catalogue —
    /// index-plane rebuild for locations, manifest projection for snapshots
    /// and paths (FR-MAN-002), metadata-class footers only — then the
    /// membership check that this repository really is the named set's.
    /// Null (with the cache deleted) when it is some other set's; the caller
    /// disposes what it opened.
    /// </summary>
    private async ValueTask<OpenRestoreSourceHandle?> BuildSourceAsync(
        string sourceId,
        Application.BackupSetConfiguration set,
        byte[] setId,
        string location,
        Storage.Abstractions.IObjectStore store,
        OpenedRepository repository,
        IAsyncDisposable? transport,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var cacheDirectory = Path.Combine(runtime.RestoreCacheRoot, sourceId);
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            var cataloguePath = Path.Combine(cacheDirectory, "catalogue.db");

            using (var reader = await CatalogueRebuild.OpenMetadataReaderAsync(store, repository, cancellationToken)
                .ConfigureAwait(false))
            using (var catalogue = await CatalogueRebuild.OpenRebuiltAsync(
                runtime, store, repository, cataloguePath, reader, warnings, cancellationToken).ConfigureAwait(false))
            {
                if (!catalogue.EnumerateSnapshots().Any(row => row.BackupSetId.Span.SequenceEqual(setId)))
                {
                    TryDeleteCache(cacheDirectory);
                    return null;
                }
            }

            return new OpenRestoreSourceHandle
            {
                SourceId = sourceId,
                SetId = set.Id,
                SetName = set.Name,
                Location = location,
                Store = store,
                OwnedRepository = repository,
                RepositoryId = repository.RepositoryId,
                Keys = repository.Keys,
                CataloguePath = cataloguePath,
                CatalogueLogger = runtime.LoggerFor<CatalogueDb>(),
                CacheDirectory = cacheDirectory,
                Transport = transport,
            };
        }
        catch
        {
            TryDeleteCache(cacheDirectory);
            throw;
        }
    }

    /// <summary>
    /// Closes a source. Idempotent: closing the closed acknowledges, and so
    /// does closing a source another session unlocked, which closes nothing.
    /// </summary>
    private async ValueTask<ServiceResult> CloseRestoreSourceAsync(CloseRestoreSourceCommand command)
    {
        if (!NamesNeedThePassphrase
            || runtime.RestoreSources.Find(command.SourceId) is not { } held
            || string.Equals(held.SessionId, command.SessionId, StringComparison.Ordinal))
        {
            await runtime.RestoreSources.CloseAsync(command.SourceId).ConfigureAwait(false);
        }

        await runtime.RestoreSources.SweepAsync().ConfigureAwait(false);
        return new AcknowledgedResult();
    }

    private static void TryDeleteCache(string cacheDirectory)
    {
        try
        {
            if (Directory.Exists(cacheDirectory))
            {
                Directory.Delete(cacheDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
