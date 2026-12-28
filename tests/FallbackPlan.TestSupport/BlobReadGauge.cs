using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.TestSupport;

/// <summary>
/// Holds each read of a blob, through every store it wraps, before it
/// answers, and counts the blobs with a read held at once across all of them.
/// Reads of anything but a blob, and every read while it is not
/// <see cref="Holding"/>, pass straight through and are not counted.
/// </summary>
/// <remarks>
/// Held <see cref="LastFirst"/>, each blob's place in a listing through a
/// wrapped store decides its hold: the first of each run of eight listed is
/// held eight times as long and the eighth once, so answers taken as they
/// come would come back last first. A read of the blob <see cref="Refusing"/>
/// names is refused, as a store that cannot answer refuses it.
/// </remarks>
/// <param name="hold">How long a read of a blob is held, or the shortest hold when held last first.</param>
public sealed class BlobReadGauge(TimeSpan hold)
{
    private const int Run = 8;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _places = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _held = new(StringComparer.Ordinal);
    private int _peak;
    private bool _holding = true;

    /// <summary>
    /// Whether reads of blobs are held and counted now. A harness that builds
    /// what it measures through the same stores clears it until then.
    /// </summary>
    public bool Holding
    {
        get => Volatile.Read(ref _holding);
        set => Volatile.Write(ref _holding, value);
    }

    /// <summary>Whether the blobs of each run of eight listed are held longest first.</summary>
    public bool LastFirst { get; init; }

    /// <summary>The key of a blob whose reads are refused, or null for none.</summary>
    public string? Refusing { get; init; }

    /// <summary>The most blobs that had a read held at once.</summary>
    public int PeakHeld
    {
        get
        {
            lock (_gate)
            {
                return _peak;
            }
        }
    }

    /// <summary>The blobs with a read held now.</summary>
    public int Held
    {
        get
        {
            lock (_gate)
            {
                return _held.Values.Count(held => held > 0);
            }
        }
    }

    /// <summary>A store that reads through <paramref name="inner"/>, its blob reads held and counted here.</summary>
    public IObjectStore Wrap(IObjectStore inner) => new Gauged(this, inner);

    private static bool IsBlob(ObjectKey key) => key.Value.StartsWith("blobs/", StringComparison.Ordinal);

    private void Listed(ObjectKey key)
    {
        lock (_gate)
        {
            _places.TryAdd(key.Value, _places.Count);
        }
    }

    private async ValueTask<OpenReadResult> OpenReadAsync(
        IObjectStore inner, ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
    {
        if (!IsBlob(key) || !Holding)
        {
            return await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
        }

        int place;
        lock (_gate)
        {
            place = _places.GetValueOrDefault(key.Value) % Run;
            _held[key.Value] = _held.GetValueOrDefault(key.Value) + 1;
            _peak = Math.Max(_peak, _held.Values.Count(held => held > 0));
        }

        try
        {
            await Task.Delay(LastFirst ? hold * (Run - place) : hold, cancellationToken).ConfigureAwait(false);
            return string.Equals(key.Value, Refusing, StringComparison.Ordinal)
                ? throw new IOException($"Injected fault: the read of '{key}' was refused.")
                : await inner.OpenReadAsync(key, range, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _held[key.Value]--;
            }
        }
    }

    private sealed class Gauged(BlobReadGauge gauge, IObjectStore inner) : IObjectStore
    {
        public StoreCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            gauge.OpenReadAsync(inner, key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix,
            ListOptions options,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                if (IsBlob(entry.Key))
                {
                    gauge.Listed(entry.Key);
                }

                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
