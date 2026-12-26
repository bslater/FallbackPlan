using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention.Tests;

/// <summary>
/// The per-file source-identity hints an installation from before the packs
/// published (specification 06 §11.4), written with the framing, type, key
/// and body it used, so a test can stand on a repository such an installation
/// left. No publication writes one any more.
/// </summary>
internal static class LegacyIdentityHints
{
    /// <summary>
    /// Writes through <paramref name="set"/> the hint for
    /// <paramref name="sourceKey"/> that a snapshot captured at
    /// <paramref name="capturedAt"/> published, naming a version no snapshot
    /// holds.
    /// </summary>
    /// <returns>The hint's store key.</returns>
    public static async Task<string> WriteAsync(
        IObjectStore set,
        OpenedRepository repository,
        WriterId writer,
        ReadOnlyMemory<byte> sourceKey,
        ulong capturedAt,
        ReadOnlyMemory<byte> snapshotId)
    {
        var hint = new SourceIdentityHint
        {
            SourceKey = sourceKey,
            SnapshotId = snapshotId,
            ObjectId = ObjectId.FromBytes([.. sourceKey.Span, .. snapshotId.Span]),
            CapturedAt = capturedAt,
        };

        var encoded = SourceIdentityHintCodec.Encode(hint);
        using var objectIds = new ObjectIdDeriver(repository.Credential.ContentIdKey);
        var metadataKey = repository.Credential.DeriveMetadataKey(repository.CurrentMetadataGeneration);
        var sealedHint = StandaloneRecordCipher.Seal(
            repository.RepositoryId,
            metadataKey,
            repository.CurrentMetadataGeneration,
            writer,
            1,
            ObjectType.SourceIdentityHint,
            objectIds.Derive(ObjectType.SourceIdentityHint, ContentHasher.Hash(encoded)),
            encoded);

        var key = MetadataStoreKeys.SourceIdentityHint(sourceKey.Span, capturedAt, snapshotId.Span);
        await set.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(sealedHint, writable: false)),
            PutConditions.IfNotExists,
            CancellationToken.None);
        return key.Value;
    }

    /// <summary>Every key under <c>hints/identity/</c>, in key order.</summary>
    public static async Task<List<string>> KeysAsync(IObjectStore store)
    {
        var keys = new List<string>();
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.SourceIdentityHintsPrefix, ListOptions.Default, CancellationToken.None))
        {
            keys.Add(entry.Key.Value);
        }

        return [.. keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>The snapshots <paramref name="store"/> lists, oldest first, as a hint's key names them.</summary>
    public static async Task<List<(byte[] Id, ulong CapturedAt)>> SnapshotsAsync(
        IObjectStore store, OpenedRepository repository)
    {
        var survey = await StagingMark.SurveyAsync(store, repository, CancellationToken.None);
        return
        [
            .. survey.Snapshots
                .Select(snapshot => (Id: Convert.FromHexString(snapshot.Fact.SnapshotId), CapturedAt: snapshot.Fact.CapturedAtUnixMilliseconds))
                .OrderBy(snapshot => snapshot.CapturedAt),
        ];
    }

    /// <summary>Sixteen bytes of <paramref name="seed"/>, as a source key or a snapshot identifier.</summary>
    public static byte[] Seeded(byte seed) => [.. Enumerable.Repeat(seed, 16)];
}
