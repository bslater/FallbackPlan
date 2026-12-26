using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>A data blob a publication wrote: where it is, and the records its table says it holds.</summary>
/// <param name="Blob">The blob and its length.</param>
/// <param name="Records">Its record table.</param>
internal readonly record struct WrittenDataBlob(PlacedBlob Blob, IReadOnlyList<RecordTableEntry> Records);

/// <summary>
/// Writes one publication's placement hint (specification 06 §10, ADR-0240):
/// a backup's, for the data objects it created, and a compaction pass's, for
/// the records it moved.
/// </summary>
internal static class PlacementHintWriter
{
    /// <summary>
    /// Writes a part for each <see cref="PlacementHint.MaxPlacements"/>
    /// placements, reading the blobs' tables in the order given, so the most
    /// held in memory is one part.
    /// </summary>
    /// <param name="store">Where the parts go: where the blobs went.</param>
    /// <param name="publicationId">The publication's 16-byte identifier, which names every part.</param>
    /// <param name="dataBlobs">The data blobs the publication wrote, and only those.</param>
    /// <param name="seal">Seals one encoded part under its object identifier, as the publication's other standalone records are.</param>
    /// <param name="objectIds">Derives a part's object identifier from its content.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <remarks>
    /// Advisory: a store that refuses or faults a put costs a later forensic
    /// rebuild the blobs that part would have had it read first, never the
    /// publication. Cancellation is not caught. An object that comes twice is
    /// placed where it came first, since a part placing one object twice
    /// would be refused.
    /// </remarks>
    internal static async ValueTask WriteAsync(
        IObjectStore store,
        ReadOnlyMemory<byte> publicationId,
        IEnumerable<WrittenDataBlob> dataBlobs,
        Func<ObjectId, byte[], byte[]> seal,
        ObjectIdDeriver objectIds,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(dataBlobs);
        ThrowHelper.ThrowIfNull(seal);
        ThrowHelper.ThrowIfNull(objectIds);

        var part = 0u;
        var placements = new Dictionary<ObjectId, PlacedBlob>();
        foreach (var blob in dataBlobs)
        {
            foreach (var record in blob.Records)
            {
                if (placements.TryAdd(record.ObjectId, blob.Blob) && placements.Count == PlacementHint.MaxPlacements)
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
                PublicationId = publicationId,
                Part = part++,
                Placements = [.. placements.Select(placement => new Placement(placement.Key, placement.Value))],
            };
            placements.Clear();

            var encoded = PlacementHintCodec.Encode(hint);
            var sealedObject = seal(objectIds.Derive(ObjectType.PlacementHint, ContentHasher.Hash(encoded)), encoded);
            try
            {
                await store.PutAsync(
                    MetadataStoreKeys.PlacementHint(hint.PublicationId.Span, hint.Part),
                    _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedObject, writable: false)),
                    PutConditions.IfNotExists,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // A part the store would not take costs a later rebuild the
                // blobs it would have read first, never the publication
                // (06 §10.1).
            }
        }
    }
}
