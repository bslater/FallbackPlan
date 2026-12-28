using FallbackPlan.Repository;
using FallbackPlan.Restore.Resources;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Restore;

/// <summary>
/// A read-only view over a store and the other copies of its blobs that
/// answers each key from the first of them holding it: the store first, then
/// each copy in order, a copy opened only when a key reaches it. What a plan
/// probes through so that it counts a file as missing only when no copy holds
/// it (FR-RST-003, FR-RST-007).
/// </summary>
/// <remarks>
/// <para>
/// Presence only: a plan asks whether a blob is there, and reads the
/// manifests it needs from wherever the metadata blob is found. Nothing here
/// judges whether a copy is sound — a run reads records through the verifying
/// path whichever copy they come from. Once a key is found somewhere, its
/// reads go there, so a manifest is read from the copy that was probed.
/// </para>
/// <para>
/// A copy that holds a key only in an archival tier is passed over for one
/// that holds it readable, as a run reads around it (ADR-0103). Only when
/// every copy that holds it holds it archived is the archived answer given.
/// </para>
/// <para>
/// A plan asks for several keys at once, so what is written down is guarded,
/// and a copy is opened once however many keys reach it together.
/// </para>
/// </remarks>
internal sealed class FirstHolderStore(IObjectStore own, IReadOnlyList<CopySource> others) : IObjectStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Task<IObjectStore?>> _opened = [];
    private readonly Dictionary<ObjectKey, IObjectStore> _holders = [];

    /// <summary>The copy, by its place in <c>others</c>, first holding each key readable; absent where the store does.</summary>
    private readonly Dictionary<ObjectKey, int> _readableAt = [];

    /// <inheritdoc />
    public StoreCapabilities Capabilities => own.Capabilities;

    /// <inheritdoc />
    public async ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        var held = await own.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
        if (held is { Found: true, Metadata.Archived: false })
        {
            Hold(key, own, at: null);
            return held;
        }

        var archived = held.Found ? (Answer: held, At: own) : default((GetMetadataResult Answer, IObjectStore At)?);

        for (var index = 0; index < others.Count; index++)
        {
            if (await OpenAsync(index, cancellationToken).ConfigureAwait(false) is not { } copy)
            {
                continue;
            }

            GetMetadataResult atCopy;
            try
            {
                atCopy = await copy.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A copy that cannot answer is one that did not hold it; the
                // next may.
                continue;
            }

            if (atCopy is { Found: true, Metadata.Archived: false })
            {
                Hold(key, copy, index);
                return atCopy;
            }

            if (atCopy.Found)
            {
                archived ??= (atCopy, copy);
            }
        }

        if (archived is { } first)
        {
            Hold(key, first.At, at: null);
            return first.Answer;
        }

        return held;
    }

    /// <summary>
    /// The other copies that serve the blobs <paramref name="readBytes"/>
    /// counts, in the order a run asks them, each with how many of those
    /// blobs it is the first to hold readable (ADR-0075 Amendment 1) and how
    /// many of their read bytes that is (Amendment 3); a copy that serves
    /// none is left out.
    /// </summary>
    public IReadOnlyList<RestoreCopyServing> Serving(IReadOnlyDictionary<ObjectKey, ulong> readBytes)
    {
        ArgumentNullException.ThrowIfNull(readBytes);
        var counts = new int[others.Count];
        var bytes = new ulong[others.Count];
        lock (_gate)
        {
            foreach (var (key, read) in readBytes)
            {
                if (_readableAt.TryGetValue(key, out var index))
                {
                    counts[index]++;
                    bytes[index] += read;
                }
            }
        }

        return [.. counts
            .Select((blobs, index) => new RestoreCopyServing(others[index].Name, blobs, bytes[index]))
            .Where(copy => copy.Blobs > 0)];
    }

    /// <inheritdoc />
    public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
    {
        IObjectStore? holder;
        lock (_gate)
        {
            _holders.TryGetValue(key, out holder);
        }

        return (holder ?? own).OpenReadAsync(key, range, cancellationToken);
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ObjectEntry> ListAsync(
        ObjectPrefix prefix, ListOptions options, CancellationToken cancellationToken) =>
        own.ListAsync(prefix, options, cancellationToken);

    /// <inheritdoc />
    public ValueTask<PutResult> PutAsync(
        ObjectKey key,
        Func<CancellationToken, ValueTask<Stream>> openContent,
        PutConditions conditions,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException(Strings.FirstHolderStore_ViewOnlyReads);

    /// <inheritdoc />
    public ValueTask<DeleteResult> DeleteAsync(
        ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Strings.FirstHolderStore_ViewOnlyReads);

    /// <summary>Writes down where <paramref name="key"/> is read from, and the copy, by its place, that holds it readable.</summary>
    private void Hold(ObjectKey key, IObjectStore holder, int? at)
    {
        lock (_gate)
        {
            _holders[key] = holder;
            if (at is { } index)
            {
                _readableAt[key] = index;
            }
        }
    }

    /// <summary>A copy's store, opened on first use and remembered; null when it cannot be reached.</summary>
    private async ValueTask<IObjectStore?> OpenAsync(int index, CancellationToken cancellationToken)
    {
        Task<IObjectStore?>? opening;
        lock (_gate)
        {
            if (!_opened.TryGetValue(index, out opening))
            {
                opening = others[index].OpenAsync(cancellationToken).AsTask();
                _opened[index] = opening;
            }
        }

        try
        {
            return await opening.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}
