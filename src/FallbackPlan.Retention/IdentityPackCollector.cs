using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>
/// Collects a source-identity pack once the snapshot that wrote it is gone
/// and no version it names is held (FR-GC-016, specification 06 §11.5,
/// ADR-0090 Amendment 1).
/// </summary>
/// <remarks>
/// <para>
/// A pack names the versions its publication created, and a file left
/// unchanged keeps that version in every later snapshot without being named
/// again. So the pack, not its snapshot, answers for those versions, and it
/// goes only once its snapshot is gone and none of them is held. A reader
/// asks for the version a listed snapshot held, which is held and is the
/// newest entry for its source key at that snapshot's time. Deleting a pack
/// none of whose versions is held therefore changes no such answer.
/// </para>
/// <para>
/// The packs are listed before the journal is read. A pack is written before
/// its snapshot, under a write intent retired after it. So a listed pack's
/// publication either retired its intent before the journal was read, and its
/// snapshot is in the survey read after it, or held a live intent, and the
/// pass judges no pack beside a backup in flight. A pack written after the
/// listing is not judged.
/// </para>
/// </remarks>
public static class IdentityPackCollector
{
    private const int Base32IdLength = 26;

    /// <summary>Lists the packs a pass may judge, before it reads the journal.</summary>
    /// <param name="store">The store the pass collects at.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The packs listed.</returns>
    public static async ValueTask<IReadOnlyList<ObjectEntry>> ListAsync(
        IObjectStore store, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);

        var packs = new List<ObjectEntry>();
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.SourceIdentityPacksPrefix, ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            packs.Add(entry);
        }

        return packs;
    }

    /// <summary>
    /// Deletes each listed pack whose snapshot is not among
    /// <paramref name="listedSnapshots"/> and none of whose versions is
    /// <paramref name="held"/>.
    /// </summary>
    /// <param name="store">The store the packs were listed at.</param>
    /// <param name="repository">The opened archive, whose metadata key opens a pack.</param>
    /// <param name="packs">The packs <see cref="ListAsync"/> listed before the journal was read.</param>
    /// <param name="listedSnapshots">The snapshots still listed, by their lowercase hexadecimal identifier.</param>
    /// <param name="held">Whether a version is held by a snapshot the pass protects.</param>
    /// <param name="catalogue">Where a held version of each kept pack is kept, so a pack is read again only once it goes; null reads every pack it judges.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>How many packs were deleted.</returns>
    public static async ValueTask<int> CollectAsync(
        IObjectStore store,
        OpenedRepository repository,
        IReadOnlyList<ObjectEntry> packs,
        IReadOnlySet<string> listedSnapshots,
        Func<ObjectId, bool> held,
        Repository.Catalogue.Catalogue? catalogue,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(repository);
        ThrowHelper.ThrowIfNull(packs);
        ThrowHelper.ThrowIfNull(listedSnapshots);
        ThrowHelper.ThrowIfNull(held);

        // A pack whose witness the catalogue keeps, still held, is judged
        // from it with nothing read. The rest are read eight at a time, and
        // the catalogue, one connection, is asked and told only here, in the
        // order listed.
        var unread = new List<ObjectEntry>();
        foreach (var pack in packs)
        {
            var key = pack.Key.Value;
            if (SnapshotOf(key) is not { } snapshot || listedSnapshots.Contains(snapshot))
            {
                continue;
            }

            if (catalogue?.IdentityPackWitness(key) is { } witness && held(witness))
            {
                continue;
            }

            unread.Add(pack);
        }

        var collectable = new List<ObjectKey>();
        await foreach (var (pack, versions) in ListingReadAhead.FetchAsync(
            unread.ToAsyncEnumerable(),
            async (entry, token) => (entry, await ReadAsync(store, repository, entry, token).ConfigureAwait(false)),
            ListingReadAhead.DefaultInFlight,
            ListingReadAhead.DefaultBytesInFlight,
            release: null,
            cancellationToken).ConfigureAwait(false))
        {
            if (versions is null)
            {
                continue;
            }

            var stillHeld = versions.Where(held).Take(1).ToList();
            if (stillHeld.Count > 0)
            {
                catalogue?.RecordIdentityPackWitness(pack.Key.Value, stillHeld[0]);
                continue;
            }

            collectable.Add(pack.Key);
        }

        // A pack whose delete fails costs a later rebuild one read, and the
        // next pass tries it again.
        var collected = 0;
        await foreach (var (key, outcome) in CollectorDeletes.DeleteAsync(store, collectable, cancellationToken)
            .ConfigureAwait(false))
        {
            if (outcome is DeleteOutcome.Deleted or DeleteOutcome.NotFound)
            {
                catalogue?.ForgetIdentityPackWitness(key.Value);
                collected += outcome == DeleteOutcome.Deleted ? 1 : 0;
            }
        }

        return collected;
    }

    /// <summary>
    /// The snapshot a pack's key names, in lowercase hexadecimal, or null for
    /// a key not shaped as <c>hints/identity-pack/&lt;device&gt;/&lt;captured-at&gt;/&lt;snapshot&gt;/&lt;part&gt;</c>.
    /// </summary>
    private static string? SnapshotOf(string key)
    {
        var segments = key.AsSpan(MetadataStoreKeys.SourceIdentityPacksPrefix.Value.Length).ToString().Split('/');
        if (segments.Length != 4
            || segments[0].Length != Base32IdLength
            || segments[1].Length != MetadataStoreKeys.Decimal16Length
            || segments[2].Length != Base32IdLength
            || segments[3].Length != MetadataStoreKeys.Decimal16Length)
        {
            return null;
        }

        Span<byte> snapshot = stackalloc byte[16];
        return Base32.TryDecode(segments[2], snapshot, out var written) && written == snapshot.Length
            ? Convert.ToHexStringLower(snapshot)
            : null;
    }

    /// <summary>The versions a pack names, or null when it will not read as the pack its key promises.</summary>
    private static async ValueTask<IReadOnlyList<ObjectId>?> ReadAsync(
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
            if (record.Header.ObjectType != ObjectType.SourceIdentityPack)
            {
                return null;
            }

            var metadataKey = repository.Credential.DeriveMetadataKey(record.KeyGeneration);
            SourceIdentityPack pack;
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, repository.RepositoryId, metadataKey, out var plaintext))
                {
                    return null;
                }

                pack = SourceIdentityPackCodec.Decode(plaintext);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
            }

            // The store key is not covered by the AEAD: a pack filed under
            // another's key is not the pack it claims to be.
            if (!string.Equals(
                MetadataStoreKeys.SourceIdentityPack(pack.DeviceId.Span, pack.CapturedAt, pack.SnapshotId.Span, pack.Part).Value,
                entry.Key.Value,
                StringComparison.Ordinal))
            {
                return null;
            }

            return [.. pack.Entries.Select(packed => packed.ObjectId)];
        }
        catch (Exception exception) when (exception is FormatException or ManifestValidationException)
        {
            return null;
        }
    }
}
