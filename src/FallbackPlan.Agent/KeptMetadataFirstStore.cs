using FallbackPlan.Agent.Resources;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Agent;

/// <summary>
/// A direct-ship set's archive as a reader of records sees it: a metadata
/// blob kept on this machine is found here, as the archive answers a read of
/// one here, though no destination is asked and no listing names it
/// (ADR-0232 §3).
/// </summary>
/// <remarks>
/// For reading alone. Whether a destination holds a blob is the archive's to
/// say, and what decides what is held, condemned or sent asks the archive,
/// never this (ADR-0196 Amendment 3). A reader asks a store whether a blob is
/// there before it reads a record from where a location names, and outside a
/// run a set that names a peer and no local path has no destination to ask.
/// </remarks>
/// <param name="archive">The set's archive, the ship sink.</param>
/// <param name="kept">The metadata store the archive keeps its copies in.</param>
internal sealed class KeptMetadataFirstStore(IObjectStore archive, IObjectStore kept) : IObjectStore
{
    /// <inheritdoc />
    public StoreCapabilities Capabilities => archive.Capabilities;

    /// <inheritdoc />
    public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        if (key.Value.StartsWith("blobs/meta/", StringComparison.Ordinal))
        {
            var here = await kept.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
            if (here.Found)
            {
                return here;
            }
        }

        return await archive.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<OpenReadResult> OpenReadAsync(
        ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
        archive.OpenReadAsync(key, range, cancellationToken);

    /// <inheritdoc />
    public ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException(Strings.KeptMetadataFirstStore_ViewWritesNothing);

    /// <inheritdoc />
    public IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
        archive.ListAsync(prefix, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<DeleteResult> DeleteAsync(
        ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Strings.KeptMetadataFirstStore_ViewDeletesNothing);
}
