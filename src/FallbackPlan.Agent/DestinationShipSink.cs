using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Protocol;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Agent;

/// <summary>
/// The direct-ship store (ADR-0046): one <see cref="IObjectStore"/> the
/// publication pipeline writes as if it were one local archive, that in fact
/// fans every object out to the set's destinations and keeps only metadata
/// on the agent's machine.
/// </summary>
/// <remarks>
/// <para>
/// Routing, by key: <c>blobs/</c> objects go to the in-scope destinations
/// and NEVER to the local metadata store; everything else — descriptor,
/// keys, journal, index, snapshots, hints — goes to the local metadata store
/// AND the in-scope destinations, so each destination is a whole,
/// independently restorable repository and the agent still holds the small
/// planning copy its diffs and listings read. The one exception is a set
/// whose stores are all it has: it keeps a copy of each metadata blob it
/// ships in the metadata store too, so the folder trees a backup builds on
/// are read here rather than asked of a store, each read a request (ADR-0196
/// Amendment 3). A data blob never lands here, and a copy is never listed.
/// </para>
/// <para>
/// Reads route the other way: metadata is answered locally; a <c>blobs/</c>
/// read — the dedupe presence probe, a copier's fetch — is answered by the
/// first destination that holds the key, in priority order; a <c>blobs/</c>
/// listing is the union across destinations, because every committed
/// snapshot's closure exists at at least one destination by construction (a
/// capture refuses to run with none reachable, so nothing commits nowhere).
/// This is also what lets the existing fan-out act as the catch-up pump for
/// a destination that missed a run: copying "from the archive" through this
/// sink copies from whichever sibling holds the bytes.
/// </para>
/// <para>
/// A destination that fails mid-run is dropped from the run and recorded in
/// the sync ledger; the run continues while at least one destination
/// remains, and the dropped replica is simply lagging-but-valid — its
/// journal holds an intent nothing retired, exactly the state an
/// interrupted copy leaves, healed by the next catch-up. When the LAST
/// destination fails, the put faults and the backup fails through the
/// pipeline's ordinary interruption safety.
/// </para>
/// </remarks>
public sealed class DestinationShipSink : IObjectStore
{
    // Direct: a local path or an object store, which this hub reads and
    // deletes at itself. A peer is reached only through its exchange.
    private sealed record Shipment(string Name, IObjectStore Store, int Priority, bool Direct = true)
    {
        /// <summary>The store before the run's pacing, for a read that is not the run's own write.</summary>
        public IObjectStore Unpaced { get; init; } = Store;
    }

    private readonly ServiceRuntime _runtime;
    private readonly LocalFileSystemObjectStore _metadata;
    private readonly string _setId;
    private readonly string _repositoryIdHex;
    private readonly ILogger _log;
    private readonly LocalFileSystemObjectStore? _stagingFallback;
    private readonly Lock _gate = new();
    private List<Shipment> _inScope = [];

    // The stores beside a local path this run sends its blobs on to as it
    // goes (ADR-0196 Amendment 6). Never in scope: the run does not wait on
    // them, read from them, or fail with them.
    private List<StoreWriteBehind> _writesBehind = [];

    // Where a run beside a peer alone keeps its blobs until those stores have
    // them (ADR-0196 Amendment 8); null where the run reads them back from a
    // local path, or sends no store anything.
    private WriteBehindRoom? _room;

    /// <summary>This run's intersected capabilities; null outside a run.</summary>
    private StoreCapabilities? _capabilities;
    private bool _runActive;
    private bool _keepsMetadataBlobsThisRun;

    // The run's set and clock, for what a destination dropped part way
    // through is owed: a peer's refusal names the set in the notice it raises.
    private BackupSetConfiguration? _runSet;
    private ulong _runStartedAt;

    /// <summary>
    /// Says whether a metadata blob read from a store is sound, against the
    /// repository's keys: the object in the store given, under its key, of the
    /// length given. Set once the repository is open; while it is null no
    /// copy is kept of a blob read from a store.
    /// </summary>
    internal Func<IObjectStore, ObjectKey, long, CancellationToken, ValueTask<bool>>? VerifiesMetadataBlob { get; set; }
    private readonly Dictionary<string, (DestinationSyncState State, string Error)> _droppedThisRun = new(StringComparer.Ordinal);
    private readonly List<(string Name, DestinationSyncState State, string Error)> _skippedThisRun = [];

    // Every peer session this run opened, survivors and casualties alike. A
    // dropped destination leaves _inScope at the moment it fails, so this is
    // the only list that can still close and dispose its session — and a live
    // TLS connection nobody closes is a socket the peer holds open until it
    // times out (ADR-0058).
    private readonly List<PeerShipStore> _peersThisRun = [];
    private long _shippedThisRun;

    // The highest publication sequence this run put on the wire, read out of
    // the snapshot record's own cleartext prefix as it goes past (ADR-0056).
    // A direct-ship run IS the fan-out, so nothing else is in a position to
    // record what the destinations now hold: before this, the ledger's
    // synced_sequence sat at whatever the last copy pass wrote and a set that
    // never needed a copy pass left it at its first value for ever.
    private ulong _publishedThisRun;

    internal DestinationShipSink(
        ServiceRuntime runtime,
        LocalFileSystemObjectStore metadata,
        string setId,
        string repositoryIdHex,
        ILogger? log = null,
        LocalFileSystemObjectStore? stagingFallback = null)
    {
        _runtime = runtime;
        _metadata = metadata;
        _setId = setId;
        _repositoryIdHex = repositoryIdHex;
        _log = log ?? NullLogger.Instance;

        // A migrated set's not-yet-retired staging archive (ADR-0046): a
        // read-only seed source consulted LAST — history a destination does
        // not hold yet answers from here, and the catch-up copy through this
        // sink is what carries it outward. Never written; retirement deletes
        // it, after which its reads simply answer not-found.
        _stagingFallback = stagingFallback;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// The weakest answer this run's targets give, not the local metadata
    /// store's ([ADR-0012](../../docs/adr/0012-storage-provider-contract.md)
    /// Amendment 4). A caller acting on a promise made here acts against every
    /// destination at once, so forwarding one member's capabilities would let
    /// it write an object larger than a destination accepts, or rely on a
    /// conditional create a destination does not honour, on the strength of a
    /// promise something else made.
    /// </para>
    /// <para>
    /// Computed once, where the run's targets are resolved, rather than per
    /// read: capability answers are kept off the data path on purpose (ADR-0012),
    /// and a property that listed destinations would put provider probing
    /// inside <c>Repository/FileArchiver</c>'s sizing decision. Outside a run
    /// there are no targets and the answer is the metadata store's, which is
    /// what a caller can rely on when nothing is being shipped.
    /// </para>
    /// <para>
    /// A destination dropped mid-run is deliberately not recomputed. Dropping
    /// one can only remove a constraint, so the cached answer stays at least
    /// as conservative as the survivors' — erring towards promising less,
    /// which is the direction that cannot mislead.
    /// </para>
    /// </remarks>
    public StoreCapabilities Capabilities
    {
        get
        {
            lock (_gate)
            {
                return _capabilities ?? _metadata.Capabilities;
            }
        }
    }

    /// <summary>
    /// The destinations the run under way writes to, by name: those still in
    /// scope, without any dropped mid-run. Empty outside a run. The status
    /// marks them, because that run's stored files are gaining there as it
    /// goes (ADR-0088 Amendment 1).
    /// </summary>
    public IReadOnlyCollection<string> DestinationsThisRun
    {
        get
        {
            lock (_gate)
            {
                return _runActive ? [.. _inScope.Select(shipment => shipment.Name)] : [];
            }
        }
    }

    /// <summary>
    /// The run's destinations this hub reaches itself, with the store it
    /// writes them through: every local path and object store still in scope.
    /// Empty outside a run. A peer is not among them, because it is reached
    /// only through its exchange.
    /// </summary>
    internal IReadOnlyList<(string Name, IObjectStore Store)> DirectDestinationsThisRun
    {
        get
        {
            lock (_gate)
            {
                return _runActive
                    ? [.. _inScope.Where(shipment => shipment.Direct).Select(shipment => (shipment.Name, shipment.Store))]
                    : [];
            }
        }
    }

    /// <summary>
    /// Resolves this run's write targets and seeds each with the repository's
    /// descriptor and keys. In scope: the set's defect-free local-path
    /// destinations whose directory exists and that hold a baseline — or all
    /// reachable ones when the set has never captured, because that first
    /// capture ships everything and IS every destination's full backup
    /// (ADR-0047's needs-full rule; a baseline-less destination on a set
    /// with history is caught up from a sibling instead, since an
    /// incremental would hand it a snapshot without its closure).
    /// </summary>
    /// <param name="set">The set as configured for this run.</param>
    /// <param name="nowUnixMilliseconds">The clock, for the ledger rows.</param>
    /// <param name="userInitiated">
    /// Whether a person is waiting for this run. A background run's writes go
    /// through each destination's transfer limit (NFR-PERF-013, ADR-0074); a
    /// person's never do.
    /// </param>
    /// <param name="reclaimPublicKey">
    /// The repository's reclaim public key (ADR-0055 §5), published on the
    /// offer a peer destination is opened with and recorded by it at first
    /// attribution; empty for a local path, which needs none, and for a
    /// repository that publishes none.
    /// </param>
    /// <param name="claimPublicKey">
    /// The installation's claim public key (ADR-0053 §1), published on the
    /// same offer and recorded by the same attribution; empty for a local
    /// path, and for an installation that publishes none.
    /// </param>
    /// <param name="cancellationToken">Cancels the seeding.</param>
    /// <exception cref="NoDestinationReachableException">No destination is reachable — there is nowhere to write a backup.</exception>
    public async ValueTask BeginRunAsync(
        BackupSetConfiguration set,
        ulong nowUnixMilliseconds,
        bool userInitiated,
        ReadOnlyMemory<byte> reclaimPublicKey,
        ReadOnlyMemory<byte> claimPublicKey,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(set);

        var neverCaptured = !await AnySnapshotAsync(cancellationToken).ConfigureAwait(false);
        var configuration = _runtime.Configuration;
        var lastCompleted = _runtime.Jobs.LastCompleted(set.Id)?.UpdatedAt ?? 0;
        var inScope = new List<Shipment>();
        var skipped = new List<(string, DestinationSyncState, string)>();
        var dropped = new Dictionary<string, (DestinationSyncState State, string Error)>(StringComparer.Ordinal);
        var throughStores = WritesThroughStores(configuration, set);
        var besideStores = new List<(DestinationConfiguration Destination, SetDestinationReference Reference)>();

        foreach (var reference in set.Destinations)
        {
            if (configuration.FindDestination(reference.Ref) is not { } destination)
            {
                skipped.Add((reference.Ref, DestinationSyncState.Failed,
                    Strings.FormatDestinationShipSink_DestinationNoLongerDeclared(reference.Ref)));
                continue;
            }

            if (destination.Kind.IsObjectStore() && !throughStores)
            {
                // Beside a local path or a peer, which keep up with a capture
                // as it goes, an object store, a bucket or a container, is
                // brought current by the sync that follows the run, from what
                // the run shipped (ADR-0091, ADR-0093), and is behind until
                // then. Behind, never failed: the destination did nothing
                // wrong, and a behind row syncs at once. Beside a local path
                // the run also sends it each blob as it goes, never waiting
                // on it (ADR-0196 Amendment 6); where the stores are all the
                // set has, the run writes through them (ADR-0196).
                besideStores.Add((destination, reference));
                continue;
            }

            if (destination.Kind is not (DestinationKind.LocalPath or DestinationKind.Peer) && !destination.Kind.IsObjectStore())
            {
                // The reserved cloud kinds (FR-DEST-005): configuration models
                // them, the runtime does not serve them yet. A stated
                // incapacity, never a silent skip.
                skipped.Add((destination.Name, DestinationSyncState.NotSupported,
                    Strings.FormatDestinationShipSink_DestinationKindNotSupported(destination.Kind)));
                continue;
            }

            if (destination.AddressDefect is { } defect)
            {
                skipped.Add((destination.Name, DestinationSyncState.Failed, defect));
                continue;
            }

            if (destination.Kind == DestinationKind.LocalPath && !Directory.Exists(destination.Path))
            {
                skipped.Add((destination.Name, DestinationSyncState.Unavailable,
                    Strings.FormatDestinationShipSink_DestinationPathMissing(destination.Path)));
                continue;
            }

            var record = _runtime.DestinationSync.Find(set.Id, destination.Name);
            if (destination.Kind == DestinationKind.LocalPath
                && record?.LastSuccessAt is not null
                && !Path.Exists(Path.Combine(destination.Path!, _repositoryIdHex)))
            {
                // Asked before this run's first write recreates the replica
                // root, the one moment the answer exists: the fan-out after
                // the run would find the root this run made (ADR-0035).
                FanOut.ReportReplicaRootLost(_runtime, set, destination.Name, nowUnixMilliseconds);
            }

            if (!neverCaptured && record?.BaselineCompletedAt is null)
            {
                // Catch-up's job, not this run's: an incremental would hand
                // this destination a snapshot without its closure. Recorded
                // as BEHIND, never as a counted failure — the destination
                // did nothing wrong, and the distinction is load-bearing:
                // the pass runs captures before its fan-out phase, so a
                // failure stamped here would push the seeding sync behind
                // its own back-off on every due capture. On a schedule
                // whose period is at or under the back-off cap that seed
                // would never run at all; a behind row syncs at once.
                skipped.Add((destination.Name, DestinationSyncState.Behind,
                    Strings.DestinationShipSink_SeededFromSibling));
                continue;
            }

            if (!neverCaptured
                && _stagingFallback is null
                && (record!.LastSuccessAt is null || record.LastSuccessAt < lastCompleted))
            {
                // A destination that missed a run holds an incomplete
                // history, and this run's dedupe probe is satisfied by ANY
                // holder — including it would write snapshot metadata whose
                // blob closure never ships, a replica that is not
                // independently restorable while the ledger says it is.
                // Catch-up brings it current; the next run re-admits it.
                // A MIGRATING set is the stated exception (ADR-0046's
                // migration record): while the staging archive remains as
                // the read-only seed source, per-destination completeness is
                // deliberately the union's promise, the pass always syncs
                // the pair, and retire_staging is what certifies the
                // destinations before staging leaves.
                skipped.Add((destination.Name, DestinationSyncState.Behind,
                    Strings.DestinationShipSink_MissedRunCatchUp));
                continue;
            }

            if (destination.Kind == DestinationKind.LocalPath
                && DestinationCapacity.FloorShortfall(
                    destination.Path!, AvailableBytesOn(destination.Path!)) is { } shortOfSpace)
            {
                // The same floor the fan-out keeps (FR-DEST-010): a backup
                // must never be the reason the machine that owns the volume
                // cannot function. Unavailable, not failed — space freeing up
                // is the gap closing itself.
                skipped.Add((destination.Name, DestinationSyncState.Unavailable, shortOfSpace));
                continue;
            }

            // Opening the destination can refuse — a file squatting on the
            // replica root, a permission lost since the probe, a peer that is
            // not answering — and that is this destination's drop, never the
            // run's failure. A peer's refusal arrives as an IOException by
            // construction, so both kinds are dropped by one rule (ADR-0058).
            try
            {
                // Only the run's own writes are paced. The sink is also this
                // set's archive store, and a read through it may be a
                // person's restore running beside a background backup.
                var opened = await StoreForAsync(
                        destination, reclaimPublicKey, claimPublicKey, nowUnixMilliseconds, cancellationToken)
                    .ConfigureAwait(false);
                inScope.Add(new Shipment(
                    destination.Name,
                    PacedObjectStore.Over(opened, userInitiated ? null : _runtime.Pacing.PaceFor(_runtime.Configuration, destination)),
                    SetDestinationReference.EffectivePriority(reference, destination),
                    Direct: destination.Kind != DestinationKind.Peer)
                {
                    Unpaced = opened,
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.ShipDestinationDropped(_log, new LogLabel(destination.Name), exception.Message);
                dropped[destination.Name] = Dropped(destination.Name, exception, set, nowUnixMilliseconds);
            }
        }

        // Seeding is per destination under the same drop rule as every later
        // put: one unwritable destination is dropped and named, never the
        // reason a capture with a healthy sibling refuses (ADR-0046 §3).
        // Every destination is seeded at once, and a refusal is that
        // destination's alone: it waits for the rest and fails none of them.
        // They are admitted in priority order whichever answered first, since
        // the first copy of each blob goes to the first admitted (ADR-0047).
        var byPriority = inScope.OrderByDescending(candidate => candidate.Priority).ToList();
        var seeds = await Task.WhenAll(byPriority.Select(async shipment =>
            {
                try
                {
                    await SeedDescriptorAsync(shipment, cancellationToken).ConfigureAwait(false);
                    return null;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return exception;
                }
            }))
            .ConfigureAwait(false);
        var seeded = new List<Shipment>();
        for (var i = 0; i < byPriority.Count; i++)
        {
            if (seeds[i] is { } refusal)
            {
                Log.ShipDestinationDropped(_log, new LogLabel(byPriority[i].Name), refusal.Message);
                dropped[byPriority[i].Name] = Dropped(byPriority[i].Name, refusal, set, nowUnixMilliseconds);
            }
            else
            {
                seeded.Add(byPriority[i]);
            }
        }

        if (seeded.Count == 0)
        {
            skipped.AddRange(besideStores.Select(beside =>
                (beside.Destination.Name, DestinationSyncState.Behind, FilledBySync(beside.Destination.Kind))));
            foreach (var (name, (state, error)) in dropped)
            {
                _runtime.DestinationSync.RecordFailure(set.Id, name, state, error, nowUnixMilliseconds);
            }

            foreach (var (name, state, error) in skipped)
            {
                RecordSkip(set.Id, name, state, error, nowUnixMilliseconds);
            }

            // Each destination the run tried, and why it could not be
            // written: which one to reconnect is the whole of the remedy.
            var tried = dropped.Select(drop => $"'{drop.Key}': {drop.Value.Error}")
                .Concat(skipped.Select(skip => $"'{skip.Item1}': {skip.Item3}"))
                .ToList();
            throw new NoDestinationReachableException(
                tried.Count > 0
                    ? Strings.FormatDestinationShipSink_NoReachableDestinationOfThese(set.Name, string.Join("; ", tried))
                    : Strings.FormatDestinationShipSink_NoReachableDestination(set.Name),
                tried);
        }

        var (writesBehind, room) = StartWritesBehind(set, besideStores, seeded, userInitiated, skipped);

        lock (_gate)
        {
            _inScope = seeded;
            _writesBehind = writesBehind;
            _room = room;
            _capabilities = StoreCapabilities.Intersect(
                [_metadata.Capabilities, .. seeded.Select(shipment => shipment.Store.Capabilities)]);
            _runActive = true;
            _runSet = set;
            _runStartedAt = nowUnixMilliseconds;
            _keepsMetadataBlobsThisRun = NamesNoLocalPath(configuration, set);
            _droppedThisRun.Clear();
            foreach (var (name, drop) in dropped)
            {
                _droppedThisRun[name] = drop;
            }

            _skippedThisRun.Clear();
            _skippedThisRun.AddRange(skipped);
            _shippedThisRun = 0;
            _publishedThisRun = 0;
        }
    }

    /// <summary>
    /// Starts sending this run's blobs on to each store beside a local path
    /// or a peer as they land (ADR-0196 Amendments 6 and 8): read back from
    /// the run's local paths, or, beside a peer alone, from the room the run
    /// keeps its copies in. A store that cannot be written to as it stands,
    /// or a run with neither to read from, is left to the sync that follows
    /// the run.
    /// </summary>
    /// <param name="set">The set the run backs up, whose room it is.</param>
    /// <param name="besideStores">The set's stores beside a local path or a peer.</param>
    /// <param name="seeded">The run's destinations, seeded.</param>
    /// <param name="userInitiated">Whether a person is waiting for the run; a background run's uploads are paced.</param>
    /// <param name="skipped">Where a store left to the sync alone is recorded behind.</param>
    /// <returns>The write-behinds started, and the room they read from where the run keeps one.</returns>
    private (List<StoreWriteBehind> Started, WriteBehindRoom? Room) StartWritesBehind(
        BackupSetConfiguration set,
        List<(DestinationConfiguration Destination, SetDestinationReference Reference)> besideStores,
        List<Shipment> seeded,
        bool userInitiated,
        List<(string, DestinationSyncState, string)> skipped)
    {
        // A local path, never a peer: a peer is reached only through its
        // exchange, and reading a blob back from it would be a retrieval
        // session opened beside the run's own, the blob crossing the peer's
        // link twice. Beside a peer alone the run keeps a copy here instead.
        List<IObjectStore> sources = [.. seeded.Where(shipment => shipment.Direct).Select(shipment => shipment.Unpaced)];
        WriteBehindRoom? room = null;
        if (sources.Count == 0 && besideStores.Count > 0 && seeded.Exists(shipment => !shipment.Direct))
        {
            room = WriteBehindRoom.Open(
                Path.Combine(_runtime.Options.StateDirectory, "write-behind", set.Id),
                _runtime.Options.WriteBehindRoomOverride
                    ?? _runtime.Configuration.EffectiveWriteBehindRoom?.Bytes
                    ?? WriteBehindRoom.DefaultCapacityBytes,
                AvailableBytesOn,
                _log);
            if (room is not null)
            {
                sources = [room.Copies];
            }
        }

        var started = new List<StoreWriteBehind>();
        foreach (var (destination, _) in besideStores)
        {
            if (sources.Count == 0 || OpenToWriteBehind(destination) is not { } store)
            {
                skipped.Add((destination.Name, DestinationSyncState.Behind, FilledBySync(destination.Kind)));
                continue;
            }

            started.Add(StoreWriteBehind.Start(
                destination.Name,
                PacedObjectStore.Over(store, userInitiated ? null : _runtime.Pacing.PaceFor(_runtime.Configuration, destination)),
                sources,
                _log,
                room is null ? null : room.SentAsync));
        }

        if (started.Count == 0)
        {
            room?.Dispose();
            room = null;
        }

        return (started, room);
    }

    /// <summary>
    /// A store beside a local path, opened for the run to send its blobs on
    /// to, or null where it cannot be opened before any request: an address
    /// defect, no credential stored, a lapsed signature, or a credential that
    /// no longer reads. Each is the sync's to meet and say, as it was before
    /// the run sent a store anything, and none is the run's to fail on.
    /// </summary>
    /// <param name="destination">The store's declaration.</param>
    private IObjectStore? OpenToWriteBehind(DestinationConfiguration destination)
    {
        try
        {
            return StoreComposition.OpenObjectStore(_runtime, destination, _repositoryIdHex, out _);
        }
        catch (ClientStateException)
        {
            return null;
        }
    }

    /// <summary>A store's behind detail when the run sends it nothing: the sync that follows the run fills it.</summary>
    /// <param name="kind">The store's kind.</param>
    internal static string FilledBySync(DestinationKind kind) =>
        kind == DestinationKind.AzureBlob
            ? Strings.DestinationShipSink_AzureBlobFilledBySync
            : Strings.DestinationShipSink_S3FilledBySync;

    /// <summary>
    /// Files the receipt a run's peer signed for what it committed, and
    /// counts the pair complete on its strength
    /// ([ADR-0064](../../docs/adr/0064-replication-receipts.md)).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A source cannot cheaply list a peer's replica, so the acknowledgement
    /// that closes the run is the only measurement this shipment will get —
    /// and it is worth most now, the capture having just reached the peer.
    /// Before this the run read the acknowledgement's count and dropped the
    /// statement behind it, leaving the pair uncounted until a sync pass over
    /// the same peer happened to fall due.
    /// </para>
    /// <para>
    /// A rejected receipt is a notice and never a refusal: the objects are at
    /// the peer, acknowledged and counted against what was sent, and what is
    /// missing is a statement of it that holds up. The run's own success is
    /// untouched; what the pair does not get is a completeness figure, because
    /// the only thing that would have supported one is the receipt.
    /// </para>
    /// </remarks>
    /// <param name="destinationName">The peer destination, for the ledger and the notice.</param>
    /// <param name="completed">What closing the exchange yielded.</param>
    /// <param name="nowUnixMilliseconds">The clock.</param>
    private void RecordShipmentReceipt(
        string destinationName, CompletedShipment completed, ulong nowUnixMilliseconds)
    {
        var set = _runtime.Configuration.BackupSets.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, _setId, StringComparison.Ordinal));
        var setName = set?.Name ?? _setId;

        if (completed.Problem is { } problem)
        {
            Log.ReplicationReceiptRejected(_log, new LogLabel(destinationName), new LogLabel(setName), problem);
            _runtime.Notices.Raise(
                $"replication-receipt-invalid:{_setId}:{destinationName}",
                Strings.FormatDestinationShipSink_CaptureReceiptNotFiled(destinationName, setName, problem, completed.Committed),
                nowUnixMilliseconds);
            return;
        }

        if (completed.Receipt is not { } receipt)
        {
            return;
        }

        try
        {
            _ = Protocol.ReplicationReceiptStore.Open(_runtime.Options.StateDirectory).File(
                Protocol.DeletionReceiptRole.Commander, receipt.SignedBytes.Span, receipt.Signature.Span,
                receipt.Signer, setName, destinationName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.ReplicationReceiptNotFiledByCommander(
                _log, new LogLabel(destinationName), new LogLabel(setName), exception.Message);
        }

        // Verified is what counts, filed or not: the attestation was made and
        // checked, and a copy this side could not keep changes nothing about
        // what the peer holds.
        //
        // Held and owed are both the peer's own attested figure, because a
        // direct-ship run has no other: it ships as it captures and never
        // computes what the destination is owed the way a sync pass does. The
        // pair therefore reads complete, which it is — everything this run
        // sent was acknowledged and signed for. A later sync pass over the
        // same pair overwrites both with its own arithmetic; the two agree on
        // completeness and may differ slightly in magnitude, which is the
        // honest consequence of measuring the same thing two ways.
        var attested = (long)Math.Min(receipt.Receipt.HeldBytes, long.MaxValue);
        _runtime.DestinationSync.RecordCompleteness(
            _setId, destinationName, attested, attested, nowUnixMilliseconds);

        // This run's manifest was signed before the peer answered, so the
        // reading waits on the ledger for the set's next capture (NFR-TIME-002).
        if (completed.ObservedClock is { } observed)
        {
            _runtime.DestinationSync.RecordClockObservation(_setId, destinationName, observed);
        }
    }

    /// <summary>
    /// Closes the run's books, whatever ended it: on success a ledger row
    /// (and, first time, the baseline) for every destination that stayed in
    /// scope; on ANY ending, the named failure for every destination dropped
    /// or skipped — a run that failed still owes the ledger its drops, or no
    /// back-off arms and the healing catch-up never schedules. Also releases
    /// the run's read scope: outside a run, reads resolve fresh from the
    /// configuration, so a destination plugged back in answers without a
    /// service restart.
    /// </summary>
    /// <param name="nowUnixMilliseconds">The clock.</param>
    /// <param name="succeeded">Whether the run committed its snapshot.</param>
    public async ValueTask CompleteRunAsync(ulong nowUnixMilliseconds, bool succeeded = true)
    {
        List<Shipment> survivors;
        List<(string Name, DestinationSyncState State, string Error)> dropped;
        List<(string Name, DestinationSyncState State, string Error)> skipped;
        List<PeerShipStore> peers;
        List<StoreWriteBehind> writesBehind;
        WriteBehindRoom? room;
        long shipped;
        ulong published;
        BackupSetConfiguration? runSet;
        lock (_gate)
        {
            runSet = _runSet;
            _runSet = null;
            survivors = [.. _inScope];
            writesBehind = _writesBehind;
            _writesBehind = [];
            room = _room;
            _room = null;
            dropped = [.. _droppedThisRun.Select(pair => (pair.Key, pair.Value.State, pair.Value.Error))];
            skipped = [.. _skippedThisRun];
            peers = [.. _peersThisRun];
            shipped = _shippedThisRun;
            published = _publishedThisRun;
            _inScope = [];
            _capabilities = null;
            _runActive = false;
            _droppedThisRun.Clear();
            _skippedThisRun.Clear();
            _peersThisRun.Clear();
            _shippedThisRun = 0;
            _publishedThisRun = 0;
        }

        // The run never waits on a store it sends its blobs on to: whatever
        // is not there yet is the sync's to send, an upload in flight
        // included, and the store is behind until that sync (ADR-0196
        // Amendment 6), however the run ended.
        var behindDetails = await Task.WhenAll(writesBehind.Select(writeBehind => writeBehind.FinishAsync()))
            .ConfigureAwait(false);
        for (var i = 0; i < writesBehind.Count; i++)
        {
            skipped.Add((writesBehind[i].DestinationName, DestinationSyncState.Behind, behindDetails[i]));
            writesBehind[i].Dispose();
        }

        // Every copy kept for them goes with the run: none is read again.
        room?.Dispose();

        // A peer's exchange is not finished until it has been told so and has
        // said how much it committed, and that count is the only evidence this
        // run has that the replica holds what the ledger is about to claim
        // (ADR-0058). A peer that will not close is recorded as failed, however
        // the run itself ended — and its session is disposed either way.
        // The books close however the run ended, so the closing exchange cannot
        // be held to the run's own cancellation — but nor may a peer that has
        // stopped answering hold a service shutdown open.
        using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var peer in peers)
        {
            try
            {
                if (succeeded)
                {
                    var completed = await peer.CompleteAsync(closing.Token).ConfigureAwait(false);
                    RecordShipmentReceipt(peer.DestinationName, completed, nowUnixMilliseconds);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                Log.ShipDestinationDropped(_log, new LogLabel(peer.DestinationName), exception.Message);
                survivors.RemoveAll(candidate =>
                    string.Equals(candidate.Name, peer.DestinationName, StringComparison.Ordinal));
                if (!dropped.Exists(entry => string.Equals(entry.Name, peer.DestinationName, StringComparison.Ordinal)))
                {
                    var (state, error) = Dropped(peer.DestinationName, exception, runSet, nowUnixMilliseconds);
                    dropped.Add((peer.DestinationName, state, error));
                }
            }
            finally
            {
                await peer.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (succeeded)
        {
            foreach (var survivor in survivors)
            {
                // A survivor received every object of this run, this run's
                // snapshot included, so it holds everything published at or
                // before that sequence — which is what the ledger's watermark
                // means and what lets the next pass answer without listing
                // (ADR-0056, FR-GC-009).
                _runtime.DestinationSync.RecordSuccess(
                    _setId, survivor.Name, shipped, nowUnixMilliseconds, published);
            }
        }

        foreach (var (name, state, error) in dropped)
        {
            _runtime.DestinationSync.RecordFailure(_setId, name, state, error, nowUnixMilliseconds);
        }

        foreach (var (name, state, error) in skipped)
        {
            RecordSkip(_setId, name, state, error, nowUnixMilliseconds);
        }
    }

    /// <summary>
    /// A skip is not always a failure: a behind destination is deliberately
    /// held out for catch-up, and counting that against it would start a
    /// back-off exactly where an immediate heal is wanted.
    /// </summary>
    private void RecordSkip(
        string setId, string name, DestinationSyncState state, string error, ulong nowUnixMilliseconds)
    {
        if (state == DestinationSyncState.Behind)
        {
            _runtime.DestinationSync.RecordBehind(setId, name, error, nowUnixMilliseconds);
            return;
        }

        _runtime.DestinationSync.RecordFailure(setId, name, state, error, nowUnixMilliseconds);
    }

    /// <inheritdoc />
    public async ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken)
    {
        var isBlob = IsBlobKey(key.Value);
        PutResult? metadataResult = null;

        if (!isBlob)
        {
            // The planning copy first: a metadata object the agent cannot
            // read back is a diff it cannot plan.
            metadataResult = await _metadata.PutAsync(key, openContent, conditions, cancellationToken)
                .ConfigureAwait(false);

            await NoteIfSnapshotAsync(key, cancellationToken).ConfigureAwait(false);
        }

        List<Shipment> targets;
        List<StoreWriteBehind> writesBehind;
        WriteBehindRoom? room;
        bool runActive;
        lock (_gate)
        {
            targets = [.. _inScope];
            writesBehind = _writesBehind;
            room = _room;
            runActive = _runActive;
        }

        if (!runActive)
        {
            // Outside a run — migration, a seeding copy, an operator verb —
            // targets resolve fresh from the configuration, exactly as reads
            // do, so a destination plugged back in receives without a
            // service restart.
            targets = ReadOrder();
        }

        if (targets.Count == 0)
        {
            if (metadataResult is { } local)
            {
                // A metadata write outside a run has a home even with every
                // destination away: the planning copy. The catch-up carries
                // it outward when one returns.
                return local;
            }

            // Mid-run this is every destination having failed (the last
            // failure already threw); outside a run it is a blob write with
            // nowhere at all to land.
            throw new IOException(runActive
                ? Strings.FormatDestinationShipSink_EveryDestinationFailed(_setId)
                : Strings.FormatDestinationShipSink_NowhereToWrite(_setId, key.Value));
        }

        // The first copy lands at the highest-priority destination before the
        // rest ship concurrently (ADR-0047's ordering promise).
        var outcomes = new List<PutOutcome> { await ShipAsync(targets[0], key, openContent, conditions, cancellationToken).ConfigureAwait(false) };
        if (targets.Count > 1)
        {
            outcomes.AddRange(await Task.WhenAll(targets.Skip(1).Select(target =>
                ShipAsync(target, key, openContent, conditions, cancellationToken).AsTask())).ConfigureAwait(false));
        }

        var landed = outcomes.Where(outcome => outcome is not PutOutcome.PreconditionFailed).ToList();
        if (isBlob && landed.Count > 0)
        {
            Interlocked.Increment(ref _shippedThisRun);

            // Sent on once it has landed, read back from a local path. One
            // that landed at none, only at a peer, ends the write-behind there
            // and is the sync's, with every blob after it. Beside a peer alone
            // it is read back from a copy kept here, where there is room for
            // one; one there is no room for is the sync's alone.
            var kept = room is null
                || (writesBehind.Count > 0
                    && await room.TryKeepAsync(key, openContent, writesBehind.Count, cancellationToken)
                        .ConfigureAwait(false));
            foreach (var writeBehind in writesBehind)
            {
                if (kept)
                {
                    writeBehind.Offer(key);
                }
                else
                {
                    writeBehind.Leave();
                }
            }
        }

        if (landed.Count > 0 && IsMetadataBlobKey(key.Value) && KeepsMetadataBlobs())
        {
            // A copy of what landed, kept only once it has: a copy here never
            // stands for one at a store. One already here is the same object,
            // its key its content's.
            _ = await _metadata.PutAsync(key, openContent, PutConditions.IfNotExists, cancellationToken)
                .ConfigureAwait(false);
        }

        // Created if anyone created; AlreadyExists only when every
        // destination already held it — that is when the byte-identity
        // readback upstream has something real to compare against.
        return landed.Count == 0
            ? new PutResult(PutOutcome.PreconditionFailed)
            : new PutResult(landed.Any(outcome => outcome == PutOutcome.Created)
                ? PutOutcome.Created
                : PutOutcome.AlreadyExists);
    }

    /// <inheritdoc />
    public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        if (!IsBlobKey(key.Value))
        {
            return await _metadata.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        }

        foreach (var holder in ReadOrder(holdingOnly: true))
        {
            var result = await holder.Store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
            if (result.Found)
            {
                return result;
            }
        }

        if (_stagingFallback is not null)
        {
            var fallback = await _stagingFallback.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
            if (fallback.Found)
            {
                return fallback;
            }
        }

        return GetMetadataResult.NotFound;
    }

    /// <inheritdoc />
    public async ValueTask<OpenReadResult> OpenReadAsync(
        ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
    {
        if (!IsBlobKey(key.Value))
        {
            return await _metadata.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
        }

        if (IsMetadataBlobKey(key.Value))
        {
            // A metadata blob kept here answers before any store is asked.
            // Whether one is held is still the stores' to say, above.
            var kept = await _metadata.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            if (kept.Outcome != OpenReadOutcome.NotFound)
            {
                return kept;
            }

            if (KeepsMetadataBlobs()
                && VerifiesMetadataBlob is { } verifies
                && await KeepFromADestinationAsync(key, verifies, cancellationToken).ConfigureAwait(false))
            {
                return await _metadata.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var holder in ReadOrder(holdingOnly: true))
        {
            var result = await holder.Store.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
            if (result.Outcome != OpenReadOutcome.NotFound)
            {
                return result;
            }
        }

        if (_stagingFallback is not null)
        {
            var fallback = await _stagingFallback.OpenReadAsync(key, range, cancellationToken)
                .ConfigureAwait(false);
            if (fallback.Outcome != OpenReadOutcome.NotFound)
            {
                return fallback;
            }
        }

        return OpenReadResult.NotFound;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix,
        ListOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // A prefix inside blobs/ can match no metadata key; anything shorter
        // — including one that merely shares letters with "blobs/", like "b"
        // — can match both planes, and the planning copy must answer even
        // with every destination away.
        var value = prefix.Value;
        var listings = new List<IAsyncEnumerable<ObjectEntry>>();
        if (!IsBlobKey(value))
        {
            listings.Add(MetadataListAsync(prefix, options, cancellationToken));
        }

        if (IsBlobKey(value) || "blobs/".StartsWith(value, StringComparison.Ordinal))
        {
            // The union across destinations: a behind sibling lacks what it
            // missed, and whoever holds a key answers for it, the first in
            // read order where several do. Every committed snapshot's closure
            // exists somewhere in this union by construction.
            var blobPrefix = value.Length == 0 ? ObjectPrefix.Parse("blobs/") : prefix;
            foreach (var holder in ReadOrder(holdingOnly: true))
            {
                listings.Add(holder.Store.ListAsync(blobPrefix, options, cancellationToken));
            }

            // History awaiting retirement is part of the union — this is
            // what makes the catch-up copy carry it to the destinations.
            if (_stagingFallback is not null)
            {
                listings.Add(_stagingFallback.ListAsync(blobPrefix, options, cancellationToken));
            }
        }

        // Merged, not read one after another: the whole lists in key order
        // as each part does, so a listing resumed after a key misses none
        // (ADR-0012 Amendment 8).
        await foreach (var entry in ListingMerge.MergeAsync(listings, cancellationToken).ConfigureAwait(false))
        {
            yield return entry;
        }
    }

    private async IAsyncEnumerable<ObjectEntry> MetadataListAsync(
        ObjectPrefix prefix,
        ListOptions options,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in _metadata.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
        {
            // A metadata blob's copy here is never listed: a listing says
            // what the destinations hold, and a copy taken from it would put
            // back at a store what the store had dropped.
            if (!IsBlobKey(entry.Key.Value))
            {
                yield return entry;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<DeleteResult> DeleteAsync(
        ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
    {
        // A delete reaching the sink is already per-destination-policy-safe:
        // the replication gate holds a snapshot's expiry until every entitled
        // destination's own keep-set has dropped it (FR-GC-010), so what the
        // sweep condemns is condemned for every holder. It used to stop at
        // the metadata store — "convergence's job" — but nothing converged:
        // destinations never shrank under retention, and the union listing
        // resurrected every swept object into the next survey, condemned
        // again for ever (the ADR-0046 trimming drill's finding).
        //
        // Destinations go first, the metadata store last: interrupted midway,
        // the metadata plane still lists the object, the next pass
        // re-condemns, and the delete converges. The reverse order is the
        // stranding this replaces. An unreachable destination keeps its copy
        // for now — re-listed through the union, it is re-condemned on the
        // next pass once the destination returns. The staging fallback is
        // never touched: it is a read-only seed, and retire_staging is its
        // one deleter (ADR-0046).
        // A metadata blob's copy here goes first, the one exception: whether
        // the blob exists is asked of the destinations alone, so a copy that
        // outlived theirs would never be condemned again, while a delete cut
        // short after the copy leaves theirs for the next pass to find.
        var deleted = false;
        if (IsMetadataBlobKey(key.Value))
        {
            var copy = await _metadata.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            deleted |= copy.Outcome == DeleteOutcome.Deleted;
        }

        // Every destination at once, none of them waiting on another. Each is
        // asked in a task of its own, so a store that throws before its first
        // await still leaves every other destination asked. A refusal fails
        // the delete only once all have answered, and the metadata store is
        // not asked then, so what was refused stays listed.
        var outcomes = await Task.WhenAll(ReadOrder().Select(async shipment =>
                await shipment.Store.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false)))
            .ConfigureAwait(false);
        deleted |= outcomes.Any(outcome => outcome.Outcome == DeleteOutcome.Deleted);

        if (!IsBlobKey(key.Value))
        {
            var metadata = await _metadata.DeleteAsync(key, conditions, cancellationToken).ConfigureAwait(false);
            deleted |= metadata.Outcome == DeleteOutcome.Deleted;
        }

        return new DeleteResult(deleted ? DeleteOutcome.Deleted : DeleteOutcome.NotFound);
    }

    /// <summary>
    /// Whether a run of <paramref name="set"/> writes through its object
    /// stores: only where nothing it names is a local path or a peer. Those
    /// keep up with a capture as it goes, so a store beside one is left to
    /// the sync that follows the run (ADR-0196).
    /// </summary>
    /// <param name="configuration">The configuration the set's destinations are declared in.</param>
    /// <param name="set">The set.</param>
    internal static bool WritesThroughStores(ClientConfiguration configuration, BackupSetConfiguration set)
    {
        ThrowHelper.ThrowIfNull(configuration);
        ThrowHelper.ThrowIfNull(set);
        return !set.Destinations.Any(reference =>
            configuration.FindDestination(reference.Ref)?.Kind is DestinationKind.LocalPath or DestinationKind.Peer);
    }

    /// <summary>
    /// This archive as a reader of records sees it, a metadata blob kept here
    /// found here (ADR-0232 §3). For reading alone: what is held is still
    /// this sink's to say.
    /// </summary>
    internal IObjectStore ForReading() => new KeptMetadataFirstStore(this, _metadata);

    /// <summary>
    /// Whether <paramref name="set"/> names no local path, and so keeps a
    /// copy of each metadata blob it ships (ADR-0232 §1). Outside a run its
    /// archive reads a local path and the stores it writes through, never a
    /// peer nor a store beside one, so a set with no local path has nowhere
    /// else to read the folder trees its backups build on.
    /// </summary>
    /// <param name="configuration">The configuration the set's destinations are declared in.</param>
    /// <param name="set">The set.</param>
    internal static bool NamesNoLocalPath(ClientConfiguration configuration, BackupSetConfiguration set)
    {
        ThrowHelper.ThrowIfNull(configuration);
        ThrowHelper.ThrowIfNull(set);
        return !set.Destinations.Any(reference =>
            configuration.FindDestination(reference.Ref)?.Kind is DestinationKind.LocalPath);
    }

    /// <summary>
    /// The destinations a read through this sink can be answered by now, by
    /// name: those it would consult for a blob, and nothing it cannot reach.
    /// A sync asks whether one of them holds the newest backup whole before
    /// it takes this sink for its source (ADR-0198).
    /// </summary>
    internal HashSet<string> ReadableHolders() =>
        [.. ReadOrder(holdingOnly: true).Select(holder => holder.Name)];

    /// <summary>
    /// The destinations a read may consult: every configured, reachable local
    /// path, priority first, and the set's object stores where it writes
    /// through them.
    /// </summary>
    /// <param name="holdingOnly">
    /// Leaves out, outside a run, a destination with no replica of this
    /// repository yet. A read passes true: such a destination has nothing to
    /// answer with, and opening its store would create the replica's root
    /// there — a write, made by a read, at a destination that may be one the
    /// set must not write to at all (FR-DEST-010).
    /// </param>
    private List<Shipment> ReadOrder(bool holdingOnly = false)
    {
        lock (_gate)
        {
            if (_inScope.Count > 0)
            {
                return [.. _inScope];
            }
        }

        // Outside a run — a catch-up copy, a preview — resolve fresh from the
        // configuration, so a destination plugged back in answers without a
        // service restart. Local paths only: a peer shipment is a live session
        // rather than a directory, and dialling one per read outside a run
        // would put a TLS handshake behind a presence probe. A peer's replica
        // is read back on the restore-source path instead (ADR-0041), and the
        // fan-out's own push reads through this sink's union, which for a
        // peer-only set is the peer's session while the run holds it open.
        var configuration = _runtime.Configuration;
        var set = configuration.BackupSets.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, _setId, StringComparison.Ordinal));
        if (set is null)
        {
            return [];
        }

        var holders = new List<Shipment>();
        if (WritesThroughStores(configuration, set))
        {
            // The stores are where the set's data is, so a read outside a
            // run asks them, each read a request (ADR-0196). One that cannot
            // be opened has nothing to answer with.
            foreach (var reference in set.Destinations)
            {
                if (configuration.FindDestination(reference.Ref) is { AddressDefect: null } store
                    && store.Kind.IsObjectStore()
                    && StoreComposition.OpenObjectStore(_runtime, store, _repositoryIdHex, out _) is { } opened)
                {
                    holders.Add(new Shipment(store.Name, opened, SetDestinationReference.EffectivePriority(reference, store)));
                }
            }
        }

        foreach (var reference in set.Destinations)
        {
            if (configuration.FindDestination(reference.Ref) is not
                { Kind: DestinationKind.LocalPath, AddressDefect: null } destination
                || !Directory.Exists(destination.Path)
                || (holdingOnly && !Directory.Exists(Path.Combine(destination.Path, _repositoryIdHex))))
            {
                continue;
            }

            try
            {
                holders.Add(new Shipment(
                    destination.Name,
                    ReplicaStoreFor(destination),
                    SetDestinationReference.EffectivePriority(reference, destination)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A replica root that cannot even be opened is a holder that
                // cannot answer; the next holder, or not-found, is the truth.
            }
        }

        return [.. holders.OrderByDescending(holder => holder.Priority)];
    }

    private async ValueTask<PutOutcome> ShipAsync(
        Shipment target,
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await target.Store.PutAsync(key, openContent, conditions, cancellationToken)
                .ConfigureAwait(false);
            return result.Outcome;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Dropped from the run, named in the ledger at CompleteRun; the
            // replica is lagging-but-valid and catch-up heals it. The run
            // itself continues while anyone remains — and if nobody does, the
            // rethrow below fails the backup through the pipeline's ordinary
            // interruption safety.
            BackupSetConfiguration? runSet;
            ulong startedAt;
            lock (_gate)
            {
                runSet = _runSet;
                startedAt = _runStartedAt;
            }

            var drop = Dropped(target.Name, exception, runSet, startedAt);
            bool anyLeft;
            lock (_gate)
            {
                _inScope.RemoveAll(candidate => string.Equals(candidate.Name, target.Name, StringComparison.Ordinal));
                _droppedThisRun[target.Name] = drop;
                anyLeft = _inScope.Count > 0;
            }

            Log.ShipDestinationDropped(_log, new LogLabel(target.Name), exception.Message);
            if (!anyLeft)
            {
                throw new IOException(
                    Strings.FormatDestinationShipSink_LastDestinationFailed(target.Name, exception.Message), exception);
            }

            return PutOutcome.PreconditionFailed;
        }
    }

    /// <summary>
    /// How a destination dropped from a run reads. A peer that refused says
    /// why in a reason code, and the run records it — with the notice the
    /// reason owes the person who can act on it — exactly as a sync's push
    /// does, because a set that ships straight to the peer has no push behind
    /// the run to say it instead (FR-QUOTA-001). Otherwise unavailable where
    /// the store was full, busy or out of reach, a gap that closes itself as
    /// the free-space floor's is; failed for any other fault.
    /// </summary>
    /// <param name="destinationName">The destination dropped.</param>
    /// <param name="exception">What dropped it.</param>
    /// <param name="set">The run's set; null only for a run never begun, which drops nothing.</param>
    /// <param name="nowMs">The clock.</param>
    /// <returns>The state and the line its ledger row records.</returns>
    private (DestinationSyncState State, string Error) Dropped(
        string destinationName, Exception exception, BackupSetConfiguration? set, ulong nowMs)
    {
        for (var cause = exception.InnerException; cause is not null; cause = cause.InnerException)
        {
            if (cause is PeerProtocolException refusal
                && set is not null
                && _runtime.Configuration.FindDestination(destinationName) is { Kind: DestinationKind.Peer } peer)
            {
                return FanOut.PeerRefused(_runtime, set, peer, refusal, nowMs);
            }
        }

        return (
            exception is StoreUnavailableException ? DestinationSyncState.Unavailable : DestinationSyncState.Failed,
            exception.Message);
    }

    /// <summary>
    /// Ensures a destination holds the repository's descriptor — what makes
    /// its replica independently openable from its first byte: the salt,
    /// the parameters and the sealing public key a passphrase re-derives
    /// against (ADR-0042 §1). Cheap and idempotent: one tiny object, put if
    /// absent.
    /// </summary>
    private async ValueTask SeedDescriptorAsync(Shipment target, CancellationToken cancellationToken) =>
        await CopyIfAbsentAsync(target, Repository.RepositoryLifecycle.DescriptorKey, cancellationToken)
            .ConfigureAwait(false);

    private async ValueTask CopyIfAbsentAsync(Shipment target, ObjectKey key, CancellationToken cancellationToken)
    {
        var held = await target.Store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        if (held.Found)
        {
            return;
        }

        _ = await target.Store.PutAsync(
            key,
            async token =>
            {
                var read = await _metadata.OpenReadAsync(key, range: null, token).ConfigureAwait(false);
                return read.Outcome == OpenReadOutcome.Found && read.Content is not null
                    ? read.Content
                    : throw new IOException(Strings.FormatDestinationShipSink_ObjectMissing(key.Value));
            },
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// This destination as a store to write through: a directory for a local
    /// path, a live replication push session for a peer (ADR-0058).
    /// </summary>
    /// <param name="destination">The destination's declaration.</param>
    /// <param name="reclaimPublicKey">The repository's reclaim public key, for a peer's offer.</param>
    /// <param name="claimPublicKey">The installation's claim public key, for the same offer.</param>
    /// <param name="nowMs">The run's clock, for a notice a peer's terms raise.</param>
    /// <param name="cancellationToken">Cancels the dial.</param>
    private async ValueTask<IObjectStore> StoreForAsync(
        DestinationConfiguration destination,
        ReadOnlyMemory<byte> reclaimPublicKey,
        ReadOnlyMemory<byte> claimPublicKey,
        ulong nowMs,
        CancellationToken cancellationToken)
    {
        if (destination.Kind.IsObjectStore())
        {
            // A refusal before any request (no credential stored, a lapsed
            // signature) drops this destination as any refusal does.
            return StoreComposition.OpenObjectStore(_runtime, destination, _repositoryIdHex, out var refusal)
                ?? throw new IOException(refusal);
        }

        if (destination.Kind != DestinationKind.Peer)
        {
            return ReplicaStoreFor(destination);
        }

        var peer = await PeerShipStore.OpenAsync(
            _runtime, destination, Convert.FromHexString(_repositoryIdHex), reclaimPublicKey, claimPublicKey,
            nowMs, cancellationToken)
            .ConfigureAwait(false);

        // Registered the moment it exists, not when the run admits it: seeding
        // can still refuse this destination, and an unregistered session is one
        // nobody closes.
        lock (_gate)
        {
            _peersThisRun.Add(peer);
        }

        return peer;
    }

    private IObjectStore ReplicaStoreFor(DestinationConfiguration destination)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(destination.Path!, _repositoryIdHex), _log);
        return _runtime.Options.ReplicaStoreDecorator?.Invoke(destination.Name, store) ?? store;
    }

    /// <summary>
    /// Reads the publication sequence out of a snapshot object as it is
    /// written, and keeps the run's highest.
    /// </summary>
    /// <remarks>
    /// The number is in the record's cleartext prefix (specification 08 §2),
    /// so this needs no keys and no catalogue — the same reading the fan-out
    /// does when it surveys the set's own store, done once on the object that
    /// carries it rather than over every snapshot in the set. A snapshot that
    /// will not parse claims nothing: the run then records the sequence it
    /// already had, which understates what the destination holds and is the
    /// safe direction to be wrong in.
    /// </remarks>
    /// <param name="key">The object just written.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    private async ValueTask NoteIfSnapshotAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        if (!key.Value.StartsWith("snapshots/", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            using var read = await _metadata.OpenReadAsync(key, range: null, cancellationToken)
                .ConfigureAwait(false);
            if (read.Outcome != OpenReadOutcome.Found || read.Content is null)
            {
                return;
            }

            using var memory = new MemoryStream();
            await read.Content.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            var counter = Repository.Format.Records.StandaloneRecordFraming.Parse(memory.ToArray()).Counter;

            lock (_gate)
            {
                _publishedThisRun = Math.Max(_publishedThisRun, counter);
            }
        }
        catch (Exception exception) when (exception is FormatException or IOException)
        {
            // The watermark is an optimisation over a listing, never a
            // correctness input: not knowing it costs a pass that reads
            // through, which is what every pass did before it existed.
        }
    }

    private long? AvailableBytesOn(string destinationRoot)
    {
        if (_runtime.Options.AvailableBytesProbe is { } probe)
        {
            return probe(destinationRoot);
        }

        try
        {
            return new DriveInfo(DestinationCapacity.ProbeRootFor(destinationRoot)).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A platform that will not say answers "there is room": the floor
            // exists to stop a disk being filled, never to stop a healthy
            // destination receiving backups (FR-DEST-010).
            return null;
        }
    }

    private async ValueTask<bool> AnySnapshotAsync(CancellationToken cancellationToken)
    {
        await foreach (var _ in _metadata
            .ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        return false;
    }

    private static bool IsBlobKey(string key) => key.StartsWith("blobs/", StringComparison.Ordinal);

    private static bool IsMetadataBlobKey(string key) => key.StartsWith("blobs/meta/", StringComparison.Ordinal);

    /// <summary>
    /// Reads a metadata blob this set has no copy of whole from the first
    /// destination that holds it, and keeps it once it verifies (ADR-0196
    /// Amendment 5): a set made direct-ship before it kept its trees, or
    /// healed from a replica, keeps each tree it reads. In a run the peers in
    /// it are among them, read over the run's session (ADR-0232 §2). A copy
    /// is answered before any destination, so one that does not verify is
    /// not kept, and the read is answered from the destination as before.
    /// </summary>
    /// <returns>Whether a copy is kept here now.</returns>
    private async ValueTask<bool> KeepFromADestinationAsync(
        ObjectKey key,
        Func<IObjectStore, ObjectKey, long, CancellationToken, ValueTask<bool>> verifies,
        CancellationToken cancellationToken)
    {
        // Verified apart from the metadata store, so no copy that has not
        // verified is ever where a read would find it.
        var scratch = new LocalFileSystemObjectStore(
            Path.Combine(_runtime.Options.StateDirectory, "tree-fill", _setId),
            _runtime.LoggerFor<LocalFileSystemObjectStore>());
        foreach (var holder in ReadOrder(holdingOnly: true))
        {
            using var read = await holder.Store.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false);
            if (read.Outcome != OpenReadOutcome.Found)
            {
                continue;
            }

            try
            {
                _ = await scratch.DeleteAsync(key, DeleteConditions.None, cancellationToken).ConfigureAwait(false);
                _ = await scratch.PutAsync(
                    key, _ => ValueTask.FromResult(read.Content!), PutConditions.IfNotExists, cancellationToken)
                    .ConfigureAwait(false);
                var length = (await scratch.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false))
                    .Metadata?.Length;
                if (length is not { } whole || !await verifies(scratch, key, whole, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                _ = await _metadata.PutAsync(
                    key,
                    async token => (await scratch.OpenReadAsync(key, range: null, token).ConfigureAwait(false)).Content!,
                    PutConditions.IfNotExists,
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            finally
            {
                _ = await scratch.DeleteAsync(key, DeleteConditions.None, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return false;
    }

    /// <summary>
    /// Whether this set keeps a copy of each metadata blob it ships: where it
    /// names no local path (ADR-0232 §1). Beside a local path, they are read
    /// there.
    /// </summary>
    private bool KeepsMetadataBlobs()
    {
        lock (_gate)
        {
            if (_runActive)
            {
                return _keepsMetadataBlobsThisRun;
            }
        }

        var configuration = _runtime.Configuration;
        return configuration.BackupSets.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, _setId, StringComparison.Ordinal)) is { } set
            && NamesNoLocalPath(configuration, set);
    }
}
