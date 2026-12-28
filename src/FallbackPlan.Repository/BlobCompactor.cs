using System.Security.Cryptography;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Repository.Resources;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Repository;

/// <summary>
/// One blob a compaction pass would drain, with the records worth carrying
/// out of it. The caller decides which blobs these are — the collector's
/// plan knows what is reachable and this does not.
/// </summary>
/// <param name="StoreKey">Where the blob lives in the source store.</param>
/// <param name="BlobId">Its writer-allocated identity.</param>
/// <param name="Live">The records to carry, as the source blob's footer names them.</param>
public sealed record CompactionSource(
    ObjectKey StoreKey, BlobId BlobId, IReadOnlyList<RecordTableEntry> Live);

/// <summary>
/// One blob a compaction pass produced: the sealed bytes, the index entries
/// that move its records' readers onto it, and the sources it drained.
/// </summary>
/// <remarks>
/// The blob is <b>sealed and not uploaded</b>. No blob may be uploaded before
/// a durable intent names it (specification 08 §3.1), and a direct-ship set's
/// blobs must go through the ship sink — both of which are the caller's, not
/// the compactor's. <see cref="SealedBlob.BlobCounter"/> is carried here for
/// the same reason: a counter allocated and never marked accounted has the
/// next run publish a void delta claiming a number a durable blob embeds was
/// skipped (<see cref="IBlobCounterAllocator.MarkAccounted"/>).
/// </remarks>
/// <param name="Sealed">The produced blob, ready to upload.</param>
/// <param name="Superseding">One supersession entry per record it carries (07 §2.1, ADR-0017).</param>
/// <param name="Drained">The source blobs whose live records it now holds.</param>
public sealed record CompactedBlob(
    SealedBlob Sealed, IReadOnlyList<IndexEntry> Superseding, IReadOnlyList<BlobId> Drained);

/// <summary>
/// Rewrites partly dead blobs into dense ones without opening a record
/// ([ADR-0067](../../docs/adr/0067-the-keyless-compactor.md)).
/// </summary>
/// <remarks>
/// <para>
/// This is what format 3 was for. A record's key is derived from its object
/// and its nonce rides its own prefix, so its sealed bytes authenticate in
/// one blob exactly as they did in another: they are copied verbatim and only
/// the 54-byte header is re-framed, with the ordinal the destination gives
/// them ([ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md) §4).
/// At format 2 none of that holds and compaction is decrypt-and-reseal, which
/// a write-only service cannot do at all — it holds the structure key and not
/// the content key (FR-WOR-003). So this type constructs no content key, is
/// handed none, and could not use one.
/// </para>
/// <para>
/// It produces blobs and nothing else: no upload, no index publication, no
/// tombstone. Those are ordered steps with an interruption discipline of
/// their own, and putting them here would bury the order that makes an
/// interrupted compaction safe.
/// </para>
/// </remarks>
public sealed class BlobCompactor : IDisposable
{
    private readonly RepositoryId _repositoryId;
    private readonly WriterId _writerId;
    private readonly KeyGeneration _generation;
    private readonly RepositoryKeySet _keys;
    private readonly Dictionary<uint, byte[]> _structureKeys = [];
    private readonly byte[] _sealingPublicKey;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly CapturePolicy _policy;
    private readonly IObjectStore _source;
    private readonly IBlobCounterAllocator _counters;
    private readonly string _spoolDirectory;
    private readonly ushort _containerVersion;
    private readonly ILogger? _logger;
    private readonly int _sourcesInFlight = ListingReadAhead.DefaultInFlight;

    /// <summary>Creates a compactor over one repository's blobs.</summary>
    /// <param name="repositoryId">The repository whose blobs these are.</param>
    /// <param name="writerId">This device's writer identity — the produced blobs are its.</param>
    /// <param name="generation">The key generation to write under.</param>
    /// <param name="keys">The repository's key set; only the structure plane is touched.</param>
    /// <param name="policy">Sizing and profile for the blobs produced.</param>
    /// <param name="source">Where the candidates are read from — a destination through the sink.</param>
    /// <param name="counters">The blob-counter allocator; the caller marks each counter accounted once its blob is durable.</param>
    /// <param name="spoolDirectory">Where produced blobs spool before they are sealed.</param>
    /// <param name="repositoryFormatVersion">The repository's effective format version (ADR-0066).</param>
    /// <param name="logger">Where the rewrite reports what it moved.</param>
    /// <exception cref="ArgumentOutOfRangeException">The repository is below format 3, where records do not relocate.</exception>
    public BlobCompactor(
        RepositoryId repositoryId,
        WriterId writerId,
        KeyGeneration generation,
        RepositoryKeySet keys,
        CapturePolicy policy,
        IObjectStore source,
        IBlobCounterAllocator counters,
        string spoolDirectory,
        ushort repositoryFormatVersion,
        ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNull(keys);
        ThrowHelper.ThrowIfNull(policy);
        ThrowHelper.ThrowIfNull(source);
        ThrowHelper.ThrowIfNull(counters);
        ThrowHelper.ThrowIfNullOrWhiteSpace(spoolDirectory);

        if (!FormatVersions.HasRelocatableRecords(repositoryFormatVersion))
        {
            throw new ArgumentOutOfRangeException(
                nameof(repositoryFormatVersion),
                repositoryFormatVersion,
                Strings.BlobCompactor_CompactionNeedsFormatThree);
        }

        _repositoryId = repositoryId;
        _writerId = writerId;
        _generation = generation;

        // The structure plane's key, exactly as an archive session takes it:
        // a data blob's footer derives from the METADATA class key while its
        // records are sealed to the repository's public key (ADR-0042 §2).
        // Nothing here asks for a content key, because nothing here opens a
        // record.
        //
        // Per generation, not one for the pass: a source blob's footer is
        // sealed under the key of the generation its OWN envelope names, and
        // a repository that has rotated holds blobs from several. Deriving
        // the pass's generation and using it for every read would fail
        // authentication on every blob older than this key epoch — which is
        // to say, on exactly the blobs worth compacting.
        _keys = keys;
        _sealingPublicKey = keys.SealingPublicKey.ToArray();
        _objectIdDeriver = new ObjectIdDeriver(keys.ContentIdKey);

        _policy = policy;
        _source = source;
        _counters = counters;
        _spoolDirectory = spoolDirectory;
        _containerVersion = FormatVersions.ContainerVersion(repositoryFormatVersion, dataClass: true);
        _logger = logger;
    }

    /// <summary>
    /// The window and bridge a candidate's live records are read in runs
    /// within (ADR-0256). A window of nothing reads each record alone.
    /// </summary>
    internal PrefetchPolicy RunPolicy { get; set; } = PrefetchPolicy.Default;

    /// <summary>
    /// How many candidates are opened at once (ADR-0242 Amendment 9): the one being
    /// carried and those named after it. They are carried one at a time, in
    /// the order named, whatever order the opens come back in.
    /// </summary>
    internal int SourcesInFlight
    {
        get => _sourcesInFlight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _sourcesInFlight = value;
        }
    }

    /// <summary>
    /// Packs the live records of <paramref name="candidates"/> into as few
    /// blobs as the write profile allows, in the order given.
    /// </summary>
    /// <param name="candidates">The blobs to drain, with the records to carry out of each.</param>
    /// <param name="cancellationToken">Cancels the rewrite.</param>
    /// <returns>The blobs produced, each naming what it carries and what it drained.</returns>
    /// <exception cref="BlobFormatException">A source blob or one of its records is damaged; nothing is relocated from it.</exception>
    public async ValueTask<IReadOnlyList<CompactedBlob>> CompactAsync(
        IReadOnlyList<CompactionSource> candidates, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(candidates);

        // Refused before anything is written: what this produces is a sealed
        // data blob, and a metadata record has no sealed-key prefix to carry
        // into one, so a metadata candidate is a planning error, said by name.
        foreach (var candidate in candidates)
        {
            if (BlobStoreKeys.ClassOf(candidate.StoreKey) != BlobClass.Data)
            {
                throw new InvalidOperationException(Strings.FormatBlobCompactor_NotADataBlob(candidate.StoreKey));
            }
        }

        var produced = new List<CompactedBlob>();

        // One open destination per container stamp. A record's associated
        // data names the stamp of the container it was sealed in, so in a
        // repository upgraded to format 9 a format-3 record moves into a
        // format-3 blob and a format-9 record into a format-9 one: copied
        // into the other, it would never open again (04 §4, ADR-0223).
        var open = new Dictionary<ushort, Destination>();

        // The candidates after the one being carried are opened while it is,
        // and each is carried in its turn: a candidate that will not open is
        // refused in its turn, and one opened and never carried is released.
        var sources = candidates.Where(candidate => candidate.Live.Count > 0).ToList();
        var next = 0;
        try
        {
            await foreach (var opened in ListingReadAhead.FetchAsync(
                sources.Select(source => new ObjectEntry(source.StoreKey, 0, source.StoreKey.Value)).ToAsyncEnumerable(),
                (entry, token) => OpenSourceAsync(entry.Key, token).AsTask(),
                SourcesInFlight,
                unused => unused.Dispose(),
                cancellationToken).ConfigureAwait(false))
            {
                var candidate = sources[next++];
                using var reader = opened;
                var stamp = DestinationStamp(reader.Envelope.FormatVersion);

                // One run of the candidate held at a time: the record a run
                // does not cover is read with the live records named after it.
                BlobRun? held = null;
                for (var at = 0; at < candidate.Live.Count; at++)
                {
                    var entry = candidate.Live[at];
                    if (held is not { } run
                        || !run.TrySlice((long)entry.PhysicalOffset, reader.RecordLength(entry), out _))
                    {
                        held = await ReadRunAsync(reader, candidate, at, cancellationToken).ConfigureAwait(false);
                    }

                    var read = await reader.ReadSealedRecordAsync(entry, held, cancellationToken).ConfigureAwait(false);
                    if (read.Sealed is not { } sealedRecord)
                    {
                        // A source whose header disagrees with its own footer
                        // is damage, and a compactor that carried it anyway
                        // would launder the damage into a blob nothing
                        // suspects. Refused whole rather than partly.
                        throw new BlobFormatException(Strings.FormatBlobCompactor_SourceRecordRefused(
                            candidate.StoreKey, entry.ObjectId, read.Detail ?? read.Outcome.ToString()));
                    }

                    if (open.TryGetValue(stamp, out var full) && !full.Writer.CanAppend((int)entry.StoredLength))
                    {
                        open.Remove(stamp);
                        produced.Add(await SealAsync(full.Writer, full.Drained, cancellationToken).ConfigureAwait(false));
                    }

                    if (!open.TryGetValue(stamp, out var destination))
                    {
                        destination = new Destination(CreateWriter(stamp), []);
                        open[stamp] = destination;
                    }

                    await destination.Writer.AppendSealedRecordAsync(
                        entry, reader.Envelope.FormatVersion, sealedRecord, cancellationToken).ConfigureAwait(false);
                }

                var drained = open[stamp].Drained;
                if (!drained.Contains(candidate.BlobId))
                {
                    drained.Add(candidate.BlobId);
                }
            }

            foreach (var stamp in open.Keys.Order().ToList())
            {
                var destination = open[stamp];
                open.Remove(stamp);
                produced.Add(await SealAsync(destination.Writer, destination.Drained, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            foreach (var destination in open.Values)
            {
                await destination.Writer.DisposeAsync().ConfigureAwait(false);
            }
        }

        return produced;
    }

    /// <summary>
    /// The stamp of the blob a source's records are carried into: the
    /// source's own where this repository writes containers of it, and this
    /// repository's otherwise — where the copy is then refused by name,
    /// because a record moves only between containers of one stamp.
    /// </summary>
    private ushort DestinationStamp(ushort sourceStamp) =>
        FormatVersions.HasRelocatableRecords(sourceStamp) && sourceStamp <= _containerVersion
            ? sourceStamp
            : _containerVersion;

    private sealed record Destination(BlobWriter Writer, List<BlobId> Drained);

    /// <summary>
    /// A run of <paramref name="candidate"/>'s blob that covers its live
    /// record <paramref name="from"/> and the live records named after it,
    /// taken while each lies no further from the run than
    /// <see cref="PrefetchPolicy.MaximumBridgeBytes"/> and keeps it within
    /// <see cref="PrefetchPolicy.CoalesceWindowBytes"/>, and stopping at the
    /// first that does not (ADR-0256). Null where none joins, so the record is
    /// read alone, and where the store will not serve the run, so each record
    /// it would have covered is read alone, which says what is wrong with it,
    /// if anything is.
    /// </summary>
    private async ValueTask<BlobRun?> ReadRunAsync(
        BlobReader reader, CompactionSource candidate, int from, CancellationToken cancellationToken)
    {
        var start = (long)candidate.Live[from].PhysicalOffset;
        var end = start + reader.RecordLength(candidate.Live[from]);
        var joined = false;
        for (var at = from + 1; at < candidate.Live.Count; at++)
        {
            var next = candidate.Live[at];
            var nextStart = (long)next.PhysicalOffset;
            var nextEnd = nextStart + reader.RecordLength(next);
            if (Math.Max(nextStart - end, start - nextEnd) > RunPolicy.MaximumBridgeBytes
                || Math.Max(end, nextEnd) - Math.Min(start, nextStart) > RunPolicy.CoalesceWindowBytes)
            {
                break;
            }

            (start, end, joined) = (Math.Min(start, nextStart), Math.Max(end, nextEnd), true);
        }

        if (!joined)
        {
            return null;
        }

        try
        {
            return new BlobRun(
                start,
                await BlobReader.ReadRangeAsync(_source, candidate.StoreKey, start, end - start, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }
    }

    private async ValueTask<BlobReader> OpenSourceAsync(ObjectKey storeKey, CancellationToken cancellationToken)
    {
        var metadata = await _source.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false);
        if (metadata.Metadata is not { } found)
        {
            throw new BlobFormatException(Strings.FormatBlobCompactor_SourceBlobMissing(storeKey));
        }

        // sealedContentKeyOpener stays null: structure only, which is all a
        // relocation needs and all this type is entitled to.
        return await BlobReader.OpenAsync(
            _source,
            storeKey,
            found.Length,
            _repositoryId,
            (blobClass, generation) => ClassKey(blobClass, generation),
            _objectIdDeriver,
            cancellationToken,
            sealedContentKeyOpener: null,
            logger: _logger).ConfigureAwait(false);
    }

    private BlobWriter CreateWriter(ushort containerVersion) => BlobWriter.CreateSealed(
        _repositoryId,
        _writerId,
        _generation,
        ClassKey(BlobClass.Metadata, _generation),
        _sealingPublicKey,
        _counters.AllocateNext(),
        _policy.EncryptionProfile,
        _policy.BlobWriteProfile,
        _spoolDirectory,
        logger: _logger,
        formatVersion: containerVersion);

    /// <summary>
    /// The class key for one generation, derived once and held for the
    /// compactor's life so a pass over many blobs does not re-derive it per
    /// blob. Zeroed on disposal, since <see cref="RepositoryKeySet"/> hands
    /// back a fresh array each time and does not own it. Asked by candidates
    /// opening at once, so held under a lock.
    /// </summary>
    private byte[] ClassKey(BlobClass blobClass, KeyGeneration generation)
    {
        lock (_structureKeys)
        {
            if (_structureKeys.TryGetValue(generation.Value, out var held))
            {
                return held;
            }

            var derived = _keys.DeriveClassKey(blobClass, generation);
            _structureKeys[generation.Value] = derived;
            return derived;
        }
    }

    /// <summary>Releases the content-identifier deriver this compactor owns.</summary>
    public void Dispose()
    {
        foreach (var key in _structureKeys.Values)
        {
            CryptographicOperations.ZeroMemory(key);
        }

        _structureKeys.Clear();
        _objectIdDeriver.Dispose();
    }

    private static async ValueTask<CompactedBlob> SealAsync(
        BlobWriter writer, IReadOnlyList<BlobId> drained, CancellationToken cancellationToken)
    {
        var sealedBlob = await writer.SealAsync(cancellationToken).ConfigureAwait(false);

        // Supersessions, not insertions: the type says these locations replace
        // the ones the source blobs still carry (07 §2.1, FR-MAN-015). No
        // reader orders by it. What moves a reader is precedence, and between
        // two writers at one generation that is the writer id, which can undo
        // this pass (ADR-0017 Amendment 1).
        var entries = sealedBlob.RecordTable
            .Select(record => new IndexEntry(
                record.ObjectId,
                sealedBlob.BlobId,
                record.PhysicalOffset,
                record.StoredLength,
                record.CompressionProfileValue,
                record.EncryptionProfileValue,
                IndexEntryType.Supersession))
            .ToList();

        return new CompactedBlob(sealedBlob, entries, [.. drained]);
    }
}
