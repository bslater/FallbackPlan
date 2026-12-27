using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>
/// Collects a placement hint part once no blob it names is stored (FR-GC-015,
/// specification 06 §10, ADR-0240 Amendment 2).
/// </summary>
/// <remarks>
/// <para>
/// The parts are listed before the blobs are. A publication writes its part
/// after the blobs it names are durable, and a replicator and a copy-back
/// both carry <c>blobs/</c> before <c>hints/</c>, so every blob a listed part
/// names is in the later blob listing unless a sweep has taken it. A part
/// written after the blob listing is not among those listed, so a backup in
/// flight beside the pass never has its part judged against blobs the
/// listing could not have seen.
/// </para>
/// <para>
/// A part is advisory and never evidence, so collecting one costs nothing a
/// backup holds, and needs no tombstone. A part that will not read is left
/// where it is: what it names is not known.
/// </para>
/// </remarks>
public static class PlacementHintCollector
{
    /// <summary>Lists the parts a pass may judge, before it lists the blobs.</summary>
    /// <param name="store">The store the pass collects at.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The parts listed.</returns>
    public static async ValueTask<IReadOnlyList<ObjectEntry>> ListAsync(
        IObjectStore store, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);

        var parts = new List<ObjectEntry>();
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.PlacementHintsPrefix, ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            parts.Add(entry);
        }

        return parts;
    }

    /// <summary>
    /// Deletes each listed part none of whose blobs <paramref name="remains"/>.
    /// </summary>
    /// <param name="store">The store the parts were listed at.</param>
    /// <param name="repository">The opened archive, whose metadata key opens a part.</param>
    /// <param name="parts">The parts <see cref="ListAsync"/> listed before the blobs were.</param>
    /// <param name="remains">Whether a blob is still stored, by a listing taken after the parts'.</param>
    /// <param name="catalogue">Where the blobs each part names are kept, so a part is read once; null reads every part.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>How many parts were deleted.</returns>
    public static async ValueTask<int> CollectAsync(
        IObjectStore store,
        OpenedRepository repository,
        IReadOnlyList<ObjectEntry> parts,
        Func<BlobId, bool> remains,
        Repository.Catalogue.Catalogue? catalogue,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(parts);
        ThrowHelper.ThrowIfNull(remains);

        // A part the catalogue knows is judged from it, with nothing read.
        // The rest are read eight at a time, and the catalogue, one
        // connection, is asked and told only here, in the order listed.
        var known = new Dictionary<ObjectKey, IReadOnlyList<BlobId>?>();
        foreach (var part in parts)
        {
            known[part.Key] = catalogue?.PlacementPartBlobs(part.Key.Value);
        }

        var collectable = new List<ObjectKey>();
        await foreach (var (part, blobs, read) in ListingReadAhead.FetchAsync(
            parts.Select(part => known[part.Key] is null ? part : part with { Length = 0 }).ToAsyncEnumerable(),
            async (entry, token) => known[entry.Key] is { } blobs
                ? (entry, blobs, false)
                : (entry, await ReadAsync(store, repository, entry, token).ConfigureAwait(false), true),
            ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight,
            release: null,
            cancellationToken).ConfigureAwait(false))
        {
            if (blobs is null)
            {
                continue;
            }

            if (read)
            {
                catalogue?.RecordPlacementPart(part.Key.Value, blobs);
            }

            if (!blobs.Any(remains))
            {
                collectable.Add(part.Key);
            }
        }

        // A part whose delete fails costs a later rebuild one read, and the
        // next pass tries it again.
        var collected = 0;
        await foreach (var (key, outcome) in CollectorDeletes.DeleteAsync(store, collectable, cancellationToken)
            .ConfigureAwait(false))
        {
            if (outcome is DeleteOutcome.Deleted or DeleteOutcome.NotFound)
            {
                catalogue?.ForgetPlacementPart(key.Value);
                collected += outcome == DeleteOutcome.Deleted ? 1 : 0;
            }
        }

        return collected;
    }

    /// <summary>The blobs a part names, or null when it will not read as the part its key promises.</summary>
    private static async ValueTask<IReadOnlyList<BlobId>?> ReadAsync(
        IObjectStore store, OpenedRepository repository, ObjectEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Length > FormatLimits.MaxMetadataObjectSize)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, cancellationToken).ConfigureAwait(false);
            if (read.Outcome != OpenReadOutcome.Found)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await read.Content!.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }

        try
        {
            var record = StandaloneRecordFraming.Parse(bytes);
            if (record.Header.ObjectType != ObjectType.PlacementHint)
            {
                return null;
            }

            var metadataKey = repository.Credential.DeriveMetadataKey(record.KeyGeneration);
            PlacementHint hint;
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, repository.RepositoryId, metadataKey, out var plaintext))
                {
                    return null;
                }

                hint = PlacementHintCodec.Decode(plaintext);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }

            // The store key is not covered by the AEAD: a part filed under
            // another's key is not the part it claims to be.
            if (!string.Equals(
                MetadataStoreKeys.PlacementHint(hint.PublicationId.Span, hint.Part).Value,
                entry.Key.Value,
                StringComparison.Ordinal))
            {
                return null;
            }

            return [.. hint.Placements.Select(placement => placement.Blob.BlobId).Distinct()];
        }
        catch (Exception exception) when (exception is FormatException or ManifestValidationException)
        {
            return null;
        }
    }
}
