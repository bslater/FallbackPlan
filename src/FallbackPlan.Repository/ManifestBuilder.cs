using Bodu;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using FallbackPlan.Repository.Resources;

namespace FallbackPlan.Repository;

/// <summary>
/// Bridges archive results to the manifest graph (specification 06;
/// FR-MAN-003) and writes manifests as records into metadata-class blobs
/// (blob_class 0x0002) — individually addressable records like any other,
/// with their own encryption, tags, and footer entries (06 §1).
/// </summary>
public sealed class ManifestBuilder : IAsyncDisposable
{
    private readonly RepositoryId _repositoryId;
    private readonly WriterId _writerId;
    private readonly KeyGeneration _generation;
    private readonly RepositoryKeySet _keys;
    private readonly IObjectStore _store;
    private readonly IBlobCounterAllocator _counters;
    private readonly string _spoolDirectory;
    private readonly BlobWriteProfile _blobProfile;
    private readonly ushort _containerVersion;
    private readonly bool _padsRecords;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly StoreBlobKeyDeriver _storeKeyDeriver;
    private readonly byte[] _metadataClassKey;
    private readonly List<ArchivedBlob> _blobs = [];

    // Each failure a metadata blob's seal or put raised, by reference, so a
    // capture tells it apart from a read of its own.
    private readonly ConcurrentDictionary<Exception, byte> _uploadFailures = new(ReferenceEqualityComparer.Instance);
    private readonly IIntentScope? _intentScope;
    private readonly ReusePredicate? _mayReuse;
    private readonly ILogger? _logger;

    // One append at a time, whichever file's manifest it is (ADR-0229 §4): a
    // record's ordinal is its nonce and comes from the blob's record count.
    // Held across a blob's open, a record's append and a blob's seal and
    // upload, and nothing longer; the reuse test is outside it.
    private readonly SemaphoreSlim _appending = new(1, 1);
    private BlobWriter? _writer;

    // The seal or put that failed, rethrown to every append and flush after
    // it under the same lock: the writer it sealed takes nothing more, and a
    // file in flight that appends next fails as the store did (ADR-0229 §9).
    private ExceptionDispatchInfo? _failed;

    /// <summary>Creates a builder writing metadata blobs under <paramref name="blobProfile"/>.</summary>
    public ManifestBuilder(
        RepositoryId repositoryId,
        WriterId writerId,
        KeyGeneration generation,
        RepositoryKeySet keys,
        IObjectStore store,
        IBlobCounterAllocator counters,
        string spoolDirectory,
        BlobWriteProfile blobProfile,
        ushort repositoryFormatVersion,
        IIntentScope? intentScope = null,
        ReusePredicate? mayReuse = null,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(counters);
        ThrowHelper.ThrowIfNull(blobProfile);
        ThrowHelper.ThrowIfNullOrWhiteSpace(spoolDirectory);

        _logger = logger;

        // Metadata blobs are stamped by the repository's version, which is
        // not the repository's number: a format-2 archive's metadata blobs
        // are symmetric containers stamped 1 (ADR-0014 Amendment 1), and a
        // format-3 archive's are stamped 3.
        _containerVersion = FormatVersions.ContainerVersion(repositoryFormatVersion, dataClass: false);
        _padsRecords = FormatVersions.HasPaddedRecords(repositoryFormatVersion);
        _repositoryId = repositoryId;
        _writerId = writerId;
        _generation = generation;
        _keys = keys;
        _store = store;
        _counters = counters;
        _spoolDirectory = spoolDirectory;
        _blobProfile = blobProfile;
        _intentScope = intentScope;
        _mayReuse = mayReuse;
        _objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);
        _storeKeyDeriver = new StoreBlobKeyDeriver(keys.KeyIdKey);
        _metadataClassKey = keys.DeriveClassKey(BlobClass.Metadata, generation);
    }

    /// <summary>The metadata blobs sealed and uploaded so far.</summary>
    public IReadOnlyList<ArchivedBlob> Blobs => _blobs;

    /// <summary>
    /// Where each uploaded blob's record table waits until publication reads
    /// it: written there and returned as read back (ADR-0201 Amendment 4). A
    /// tree snapshot's metadata blobs hold an entry for every manifest, one a
    /// file, so its session's spill takes them. Without one they stay in
    /// memory, which a single file's few manifests can afford.
    /// </summary>
    internal Func<IReadOnlyList<RecordTableEntry>, IReadOnlyList<RecordTableEntry>>? SpillTable { get; init; }

    /// <summary>
    /// Builds the file-version manifest for an archive result: the logical
    /// references verbatim, the whole-file hash, and the segmentation
    /// profile — and nothing physical, structurally (06 §3.1).
    /// </summary>
    public static FileVersionManifest FromArchiveResult(
        ArchiveResult result,
        ReadOnlyMemory<byte> name,
        NameNormalisation nameNormalisation,
        EntryMetadata metadata,
        ObjectId? parentVersion,
        IReadOnlyList<string>? captureDiagnostics = null)
    {
        ThrowHelper.ThrowIfNull(result);
        ThrowHelper.ThrowIfNull(metadata);

        return new FileVersionManifest
        {
            EntryKind = EntryKind.File,
            Name = name,
            NameNormalisation = nameNormalisation,
            LogicalLength = (ulong)result.LogicalLength,
            SegmentReferences = result.SegmentReferences,
            WholeFileHash = result.WholeFileHash.ToArray(),
            SegmentationProfile = result.SegmentationProfile.Value,
            ParentVersion = parentVersion,
            Metadata = metadata,
            CaptureDiagnostics = captureDiagnostics ?? [],
        };
    }

    /// <summary>
    /// Appends one encoded manifest as a metadata record, returning its
    /// object identifier (<c>HMAC(content_id_key, type ‖ SHA-256(bytes))</c>,
    /// specification 02 §3). Blobs rotate at the profile's targets exactly
    /// as data blobs do.
    /// </summary>
    /// <remarks>
    /// A manifest whose object the index already locates is **not** written
    /// again; its identifier is returned and the reference resolves to what
    /// is already there. This is the same reuse the segment path performs,
    /// and it is what keeps metadata growth incremental (NFR-PERF-005): a
    /// directory whose contents did not change encodes to the same bytes and
    /// therefore the same object, so re-emitting it would make every
    /// snapshot rewrite every tree in the repository — a cost proportional
    /// to the whole repository for a backup that changed one file.
    /// <para>
    /// It is the same gate too, not merely the same idea: referencing another
    /// writer's manifest is the trust question referencing their segment is
    /// (ADR-0006), so the configured domain decides both. Under the default a
    /// manifest this writer did not store is confirmed before it is
    /// referenced, and under <c>device</c> it is written again.
    /// </para>
    /// </remarks>
    public async ValueTask<ObjectId> AppendManifestAsync(
        ObjectType objectType,
        ReadOnlyMemory<byte> encodedManifest,
        CancellationToken cancellationToken)
    {
        var contentId = ContentHasher.Hash(encodedManifest.Span);
        var objectId = _objectIdDeriver.Derive(objectType, contentId);

        if (_mayReuse is not null &&
            await _mayReuse(objectId, cancellationToken).ConfigureAwait(false))
        {
            return objectId;
        }

        await _appending.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await AppendRecordAsync(objectType, objectId, encodedManifest, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _appending.Release();
        }

        return objectId;
    }

    /// <summary>
    /// Appends one manifest's record to the open metadata blob, under
    /// <see cref="_appending"/>: the blob that cannot take it is sealed and
    /// uploaded first, one is opened if none is, and the blob is sealed once
    /// it is full.
    /// </summary>
    private async ValueTask AppendRecordAsync(
        ObjectType objectType,
        ObjectId objectId,
        ReadOnlyMemory<byte> encodedManifest,
        CancellationToken cancellationToken)
    {
        _failed?.Throw();
        if (_writer is not null && !_writer.CanAppend(encodedManifest.Length))
        {
            await SealAndUploadAsync(cancellationToken).ConfigureAwait(false);
        }

        // Deliberately no pinned configuration, so no sidecar and no resume
        // (05 §6 is a MAY, not a MUST). Manifests are regenerated from the
        // next run's walk for less than a resume costs — and a metadata
        // checkpoint in the shared spool directory would be found by the
        // data session's resume walk, whose pinned fields it can never
        // match, forcing a restart that deletes it (05 §6.2). What a crash
        // strands here is reclaimed by the sweep at publication start.
        _writer ??= BlobWriter.Create(
            _repositoryId,
            _writerId,
            _generation,
            BlobClass.Metadata,
            _metadataClassKey,
            _counters.AllocateNext(),
            EncryptionProfile.Aes256GcmV1,
            _blobProfile,
            _spoolDirectory,
            logger: _logger,
            formatVersion: _containerVersion,
            padRecords: _padsRecords);

        await _writer.AppendRecordAsync(
            objectType,
            objectId,
            CompressionProfile.None,
            (ulong)encodedManifest.Length,
            encodedManifest,
            cancellationToken).ConfigureAwait(false);

        if (_writer.ShouldSeal)
        {
            await SealAndUploadAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The object identifier <see cref="AppendManifestAsync"/> returns for
    /// <paramref name="encodedManifest"/>, without appending it.
    /// </summary>
    public ObjectId IdentifierOf(ObjectType objectType, ReadOnlySpan<byte> encodedManifest) =>
        _objectIdDeriver.Derive(objectType, ContentHasher.Hash(encodedManifest));

    /// <summary>Seals and uploads the open metadata blob, if any.</summary>
    public async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        await _appending.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _failed?.Throw();
            if (_writer is not null)
            {
                await SealAndUploadAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _appending.Release();
        }
    }

    /// <summary>
    /// Writes the snapshot's standalone copy at
    /// <c>/snapshots/&lt;device&gt;/&lt;set&gt;/&lt;snapshot&gt;</c>
    /// (specification 06 §6), sealed under the FBPKSREC framing
    /// (ADR-0022 §Decision 1) with the same manifest bytes — and therefore
    /// the same object identifier — as the in-blob record.
    /// </summary>
    /// <param name="manifest">The snapshot manifest being published.</param>
    /// <param name="encodedManifest">The manifest's encoded bytes, signature included.</param>
    /// <param name="intentSequence">
    /// The publication's write-intent sequence number, which the standalone
    /// copy carries hint-style rather than drawing a number of its own
    /// (ADR-0022 §Decision 7): <c>/snapshots/…</c> is not a
    /// sequence-addressed key, so an own number could satisfy none of the
    /// four accounting cases and would be voided by the next run — one junk
    /// void delta per publication, forever. Key and nonce uniqueness never
    /// rested on the counter; each object seals under a fresh 32-byte salt.
    /// </param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async ValueTask WriteStandaloneSnapshotAsync(
        SnapshotManifest manifest,
        ReadOnlyMemory<byte> encodedManifest,
        ulong intentSequence,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(manifest);

        var contentId = ContentHasher.Hash(encodedManifest.Span);
        var objectId = _objectIdDeriver.Derive(ObjectType.SnapshotManifest, contentId);

        var sealedObject = StandaloneRecordCipher.Seal(
            _repositoryId,
            _metadataClassKey,
            _generation,
            _writerId,
            intentSequence,
            ObjectType.SnapshotManifest,
            objectId,
            encodedManifest.Span);

        var key = MetadataStoreKeys.Snapshot(
            manifest.DeviceId.Span, manifest.BackupSetId.Span, manifest.SnapshotId.Span);

        var put = await _store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);

        if (put.Outcome == PutOutcome.PreconditionFailed)
        {
            throw new IOException(Strings.FormatManifestBuilder_StoreRefusedSnapshotObjectWith(key));
        }
    }

    /// <summary>
    /// Writes one publication's source-identity hints as packs (specification
    /// 06 §11.5): one object for every <see cref="SourceIdentityPack.MaxEntries"/>
    /// file versions it created, sealed under the same standalone framing as
    /// the snapshot object.
    /// </summary>
    /// <param name="deviceId">The device whose source keys the entries are, 16 bytes.</param>
    /// <param name="snapshotId">The snapshot that created the versions, 16 bytes.</param>
    /// <param name="capturedAt">The snapshot's capture time, epoch milliseconds.</param>
    /// <param name="entries">The versions the publication created; an empty list writes nothing.</param>
    /// <param name="intentSequence">
    /// The publication's write-intent sequence number, which every pack
    /// carries (ADR-0022 §Decision 7).
    /// </param>
    /// <param name="written">Called with each part's entry count once that part has landed or been passed over.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <remarks>
    /// <para>
    /// A request per publication rather than one per new file version, which
    /// on a store that charges by the request was most of what a first backup
    /// cost (NFR-PERF-008, ADR-0090). The entries are sorted once and split in
    /// order, so the parts together ascend by source key as each one does.
    /// </para>
    /// <para>
    /// Advisory, as the per-file hint was: a store that refuses or faults a
    /// put costs a later reader the renames that part would have answered,
    /// never the publication. Cancellation is not caught. Written
    /// <em>before</em> the snapshot object, for the reason 06 §11 gives: a
    /// hint that becomes visible after the snapshot that needs it is missing
    /// exactly when it is wanted.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Two entries name one source key.</exception>
    public async ValueTask WriteSourceIdentityPacksAsync(
        ReadOnlyMemory<byte> deviceId,
        ReadOnlyMemory<byte> snapshotId,
        ulong capturedAt,
        IReadOnlyList<SourceIdentityPackEntry> entries,
        ulong intentSequence,
        Action<int>? written,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        var ordered = entries.ToArray();
        Array.Sort(ordered, static (left, right) => left.SourceKey.Span.SequenceCompareTo(right.SourceKey.Span));

        // Before any part is put: a list that names a key twice writes nothing.
        for (var index = 1; index < ordered.Length; index++)
        {
            if (ordered[index - 1].SourceKey.Span.SequenceEqual(ordered[index].SourceKey.Span))
            {
                throw new ArgumentException(Strings.ManifestBuilder_SourceKeyNamedTwice, nameof(entries));
            }
        }

        await WriteOrderedSourceIdentityPacksAsync(
            deviceId, snapshotId, capturedAt, ordered, intentSequence, written, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the snapshot's hint packs from <paramref name="ordered"/>, which
    /// ascends by source key and names each once, a pack at a time as it is
    /// read (ADR-0201 Amendment 5): a tree snapshot's hints wait in its spool,
    /// read back in that order, so the most held in memory is one pack.
    /// </summary>
    /// <exception cref="ArgumentException">Two entries name one source key, or one comes before the key it follows.</exception>
    internal async ValueTask WriteOrderedSourceIdentityPacksAsync(
        ReadOnlyMemory<byte> deviceId,
        ReadOnlyMemory<byte> snapshotId,
        ulong capturedAt,
        IEnumerable<SourceIdentityPackEntry> ordered,
        ulong intentSequence,
        Action<int>? written,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(ordered);
        var part = 0u;
        List<SourceIdentityPackEntry> pack = [];
        ReadOnlyMemory<byte> previous = default;
        foreach (var entry in ordered)
        {
            if (pack.Count > 0 || part > 0)
            {
                var order = previous.Span.SequenceCompareTo(entry.SourceKey.Span);
                if (order == 0)
                {
                    throw new ArgumentException(Strings.ManifestBuilder_SourceKeyNamedTwice, nameof(ordered));
                }

                if (order > 0)
                {
                    throw new ArgumentException(Strings.ManifestBuilder_SourceKeysOutOfOrder, nameof(ordered));
                }
            }

            previous = entry.SourceKey;
            pack.Add(entry);
            if (pack.Count == SourceIdentityPack.MaxEntries)
            {
                await WritePartAsync(pack).ConfigureAwait(false);
                pack = [];
            }
        }

        if (pack.Count > 0)
        {
            await WritePartAsync(pack).ConfigureAwait(false);
        }

        async ValueTask WritePartAsync(List<SourceIdentityPackEntry> entries)
        {
            await WriteSourceIdentityPackAsync(
                new SourceIdentityPack
                {
                    DeviceId = deviceId,
                    SnapshotId = snapshotId,
                    CapturedAt = capturedAt,
                    Part = part++,
                    Entries = entries,
                },
                intentSequence,
                cancellationToken).ConfigureAwait(false);
            written?.Invoke(entries.Count);
        }
    }

    private async ValueTask WriteSourceIdentityPackAsync(
        SourceIdentityPack pack, ulong intentSequence, CancellationToken cancellationToken)
    {
        var encoded = SourceIdentityPackCodec.Encode(pack);
        var contentId = ContentHasher.Hash(encoded);
        var objectId = _objectIdDeriver.Derive(ObjectType.SourceIdentityPack, contentId);

        var sealedObject = StandaloneRecordCipher.Seal(
            _repositoryId,
            _metadataClassKey,
            _generation,
            _writerId,
            intentSequence,
            ObjectType.SourceIdentityPack,
            objectId,
            encoded);

        try
        {
            await _store.PutAsync(
                MetadataStoreKeys.SourceIdentityPack(pack.DeviceId.Span, pack.CapturedAt, pack.SnapshotId.Span, pack.Part),
                _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
                PutConditions.IfNotExists,
                cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The advisory bargain, as for the per-file hint: a pack the store
            // would not take costs a later reader the renames it would have
            // answered, never the publication.
        }
    }

    /// <summary>
    /// Writes the publication's placement hint (specification 06 §10,
    /// ADR-0240): for each data object it created, which of the data blobs it
    /// wrote holds it. The blobs' tables are read in the order given and cut
    /// into parts of at most <see cref="PlacementHint.MaxPlacements"/> as they
    /// are, so the most held in memory is one part: a tree snapshot's tables
    /// wait in its spool (ADR-0201).
    /// </summary>
    /// <param name="snapshotId">The snapshot the publication writes, 16 bytes.</param>
    /// <param name="dataBlobs">The data blobs the publication wrote, and only those.</param>
    /// <param name="intentSequence">The publication's write-intent sequence number, which every part carries (ADR-0022 §Decision 7).</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <remarks>
    /// Advisory, as the source-identity pack is: a store that refuses or
    /// faults a put costs a later forensic rebuild the blobs that part would
    /// have had it read first, never the publication. Cancellation is not
    /// caught. Written before the snapshot object, so a snapshot that can be
    /// found has its hint already there.
    /// </remarks>
    internal async ValueTask WritePlacementHintsAsync(
        ReadOnlyMemory<byte> snapshotId,
        IEnumerable<ArchivedBlob> dataBlobs,
        ulong intentSequence,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(dataBlobs);
        var part = 0u;

        // An object a session writes it claims once, so one is placed once.
        // Should one come again, the first placement stands: a part that
        // placed an object twice would be refused, and the hint must never
        // cost the publication.
        var placements = new Dictionary<ObjectId, PlacedBlob>();
        foreach (var blob in dataBlobs)
        {
            var placed = new PlacedBlob(blob.BlobId, blob.Length);
            foreach (var record in blob.RecordTable)
            {
                if (placements.TryAdd(record.ObjectId, placed) && placements.Count == PlacementHint.MaxPlacements)
                {
                    await WritePartAsync().ConfigureAwait(false);
                }
            }
        }

        if (placements.Count > 0)
        {
            await WritePartAsync().ConfigureAwait(false);
        }

        async ValueTask WritePartAsync()
        {
            var hint = new PlacementHint
            {
                SnapshotId = snapshotId,
                Part = part++,
                Placements = [.. placements.Select(placement => new Placement(placement.Key, placement.Value))],
            };
            placements.Clear();
            await WritePlacementHintAsync(hint, intentSequence, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask WritePlacementHintAsync(
        PlacementHint hint, ulong intentSequence, CancellationToken cancellationToken)
    {
        var encoded = PlacementHintCodec.Encode(hint);
        var contentId = ContentHasher.Hash(encoded);
        var objectId = _objectIdDeriver.Derive(ObjectType.PlacementHint, contentId);

        var sealedObject = StandaloneRecordCipher.Seal(
            _repositoryId,
            _metadataClassKey,
            _generation,
            _writerId,
            intentSequence,
            ObjectType.PlacementHint,
            objectId,
            encoded);

        try
        {
            await _store.PutAsync(
                MetadataStoreKeys.PlacementHint(hint.SnapshotId.Span, hint.Part),
                _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
                PutConditions.IfNotExists,
                cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A part the store would not take costs a later rebuild the blobs
            // it would have read first, never the publication (06 §10.1).
        }
    }

    /// <summary>
    /// Whether <paramref name="exception"/> is what a metadata blob's seal
    /// or upload failed with. It surfaces through the capture whose manifest
    /// filled the blob, and is the store's failure, never that file's
    /// (ADR-0046 Amendment 3).
    /// </summary>
    public bool IsUploadFailure(Exception exception) => _uploadFailures.ContainsKey(exception);

    private async ValueTask SealAndUploadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SealAndPutAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _uploadFailures.TryAdd(exception, 0);
            _failed = ExceptionDispatchInfo.Capture(exception);
            throw;
        }
    }

    private async ValueTask SealAndPutAsync(CancellationToken cancellationToken)
    {
        var sealedBlob = await _writer!.SealAsync(cancellationToken).ConfigureAwait(false);
        await using (sealedBlob.ConfigureAwait(false))
        {
            var storeBlobKey = _storeKeyDeriver.Derive(sealedBlob.BlobId);
            var storeKey = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, storeBlobKey);

            // Metadata blobs are blobs: the 08 §3.1 rule has no exception
            // for them.
            if (_intentScope is not null)
            {
                await _intentScope.EnsureCoveredAsync(sealedBlob.BlobId, cancellationToken).ConfigureAwait(false);
            }

            var put = await _store.PutAsync(storeKey, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, cancellationToken)
                .ConfigureAwait(false);

            if (put.Outcome == PutOutcome.PreconditionFailed)
            {
                throw new IOException(Strings.FormatPreparedSegment_StoreRefusedBlobWithFailed(storeKey));
            }

            // 05 §5.1: only a byte-identical re-put is success. A freshly
            // allocated identifier answered AlreadyExists means the sequence
            // state regressed — see ArchiveSession.UploadAsync.
            if (put.Outcome == PutOutcome.AlreadyExists &&
                !await SealedBlobReadback.MatchesAsync(_store, storeKey, sealedBlob, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException(Strings.FormatBlobUpload_StoreHeldDifferentBytesUnder(storeKey));
            }

            // ADR-0022 §Decision 7 case 4, exactly as the data path: durable
            // and intent-named means accounted, so no later run voids a
            // number this blob embeds.
            if (_intentScope is not null)
            {
                _counters.MarkAccounted(sealedBlob.BlobCounter);
            }

            FallbackPlan.Domain.Diagnostics.EngineDiagnostics.BlobsSealed.Add(
                1, new KeyValuePair<string, object?>("class", "meta"));
            FallbackPlan.Domain.Diagnostics.EngineDiagnostics.BlobFillFraction.Record(
                sealedBlob.Length / (double)_blobProfile.TargetSizeBytes);

            _blobs.Add(new ArchivedBlob(
                sealedBlob.BlobId,
                storeBlobKey,
                storeKey,
                sealedBlob.Digest,
                sealedBlob.MerkleRoot,
                sealedBlob.RecordTable.Count,
                sealedBlob.Length,
                SpillTable is { } spill ? spill(sealedBlob.RecordTable) : sealedBlob.RecordTable));
        }

        await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_writer is not null)
        {
            await _writer.DisposeAsync().ConfigureAwait(false);
        }

        _objectIdDeriver.Dispose();
        _storeKeyDeriver.Dispose();
        _appending.Dispose();
        CryptographicOperations.ZeroMemory(_metadataClassKey);
    }
}
