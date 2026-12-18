using System.Threading.Channels;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Agent;

/// <summary>
/// A direct-ship run's write-behind to one object store beside a local path
/// ([ADR-0196](../../docs/adr/0196-a-set-whose-only-destinations-are-stores-ships-straight-to-them.md)
/// Amendment 6): each blob the run lands on a local path is sent on to the
/// store, one at a time and in the order it landed, read back from that local
/// path. The run never waits on it. Beside a peer alone it is read back from
/// the copy the run keeps of it on this machine (Amendment 8), and a blob the
/// run had no room to keep a copy of is left to the sync.
/// </summary>
/// <remarks>
/// <para>
/// Blobs only. The snapshot, the index and the descriptor are the sync's to
/// send, after the run, and it sends a snapshot only once that snapshot's
/// blobs are at the store: a store fed by the run as well as by the sync then
/// still never holds a backup whose blobs it lacks. A blob the run did not
/// write, because the local path already held it, is the sync's too.
/// </para>
/// <para>
/// The first failure ends the write-behind and is kept as its reason; it never
/// reaches the run. The run's end ends it too, an upload in flight with it:
/// what has not reached the store by then is the sync's to send, as it was
/// before this existed. Either way the store is behind until that sync.
/// </para>
/// </remarks>
internal sealed class StoreWriteBehind : IDisposable
{
    private readonly Channel<ObjectKey> _waiting =
        Channel.CreateUnbounded<ObjectKey>(new UnboundedChannelOptions { SingleReader = true });

    private readonly CancellationTokenSource _ending = new();
    private readonly IObjectStore _store;
    private readonly IReadOnlyList<IObjectStore> _sources;
    private readonly ILogger _log;
    private readonly Func<ObjectKey, ValueTask>? _onSent;
    private Task _sending = Task.CompletedTask;
    private int _offered;
    private int _sent;
    private int _left;
    private string? _stoppedBecause;

    private StoreWriteBehind(
        string destinationName, IObjectStore store, IReadOnlyList<IObjectStore> sources, ILogger log,
        Func<ObjectKey, ValueTask>? onSent)
    {
        DestinationName = destinationName;
        _store = store;
        _sources = sources;
        _log = log;
        _onSent = onSent;
    }

    /// <summary>The store's destination name.</summary>
    public string DestinationName { get; }

    /// <summary>
    /// Starts sending, in the background, whatever <see cref="Offer"/> is
    /// handed from now on.
    /// </summary>
    /// <param name="destinationName">The store's destination name, for the ledger and the log.</param>
    /// <param name="store">The store, as the run writes to it.</param>
    /// <param name="sources">
    /// The local paths the run writes through, in the order to read a blob back
    /// from, or the room the run keeps its copies in.
    /// </param>
    /// <param name="log">Where a stop is said.</param>
    /// <param name="onSent">Told each blob the store has taken, so a copy kept for it can go.</param>
    public static StoreWriteBehind Start(
        string destinationName, IObjectStore store, IReadOnlyList<IObjectStore> sources, ILogger log,
        Func<ObjectKey, ValueTask>? onSent = null)
    {
        var writeBehind = new StoreWriteBehind(destinationName, store, sources, log, onSent);
        writeBehind._sending = Task.Run(writeBehind.SendAsync);
        return writeBehind;
    }

    /// <summary>
    /// Queues a blob a local path has just taken, to be sent on after those
    /// before it. Never waits: once the write-behind has stopped it is only
    /// counted.
    /// </summary>
    /// <param name="key">The blob's key.</param>
    public void Offer(ObjectKey key)
    {
        Interlocked.Increment(ref _offered);
        _ = _waiting.Writer.TryWrite(key);
    }

    /// <summary>
    /// Counts a blob the run wrote and had no room to keep a copy of: it is
    /// the sync's, and the blobs after it are still sent.
    /// </summary>
    public void Leave()
    {
        Interlocked.Increment(ref _offered);
        Interlocked.Increment(ref _left);
    }

    /// <summary>
    /// Ends the write-behind, an upload in flight with it, and says what it
    /// did: the store's behind detail until the sync that follows the run.
    /// </summary>
    public async Task<string> FinishAsync()
    {
        _ = _waiting.Writer.TryComplete();
        await _ending.CancelAsync().ConfigureAwait(false);
        await _sending.ConfigureAwait(false);

        return Finished(
            Volatile.Read(ref _sent), Volatile.Read(ref _offered), Volatile.Read(ref _left), _stoppedBecause);
    }

    /// <summary>What a write-behind that has ended says it did, in a sentence for each case.</summary>
    /// <param name="sent">The blobs it sent.</param>
    /// <param name="offered">The blobs the run offered it.</param>
    /// <param name="left">The blobs that found no room to wait in.</param>
    /// <param name="stoppedBecause">Why it stopped sending, or null when it sent until the run ended.</param>
    internal static string Finished(int sent, int offered, int left, string? stoppedBecause) =>
        (stoppedBecause, left > 0) switch
        {
            (null, false) => Strings.FormatStoreWriteBehind_WentUp(sent, offered),
            (null, true) => Strings.FormatStoreWriteBehind_WentUpNoRoom(sent, offered, left),
            ({ } reason, false) => Strings.FormatStoreWriteBehind_Stopped(sent, offered, reason),
            ({ } reason, true) => Strings.FormatStoreWriteBehind_StoppedNoRoom(sent, offered, reason, left),
        };

    /// <inheritdoc />
    /// <remarks>After <see cref="FinishAsync"/>, which is what ends the sending.</remarks>
    public void Dispose() => _ending.Dispose();

    private async Task SendAsync()
    {
        var ending = _ending.Token;
        try
        {
            await foreach (var key in _waiting.Reader.ReadAllAsync(ending).ConfigureAwait(false))
            {
                // Put only where absent: content-addressed, so one already
                // there is this one, and a put that finds it is no failure.
                _ = await _store.PutAsync(key, token => ReadBackAsync(key, token), PutConditions.IfNotExists, ending)
                    .ConfigureAwait(false);
                Interlocked.Increment(ref _sent);
                if (_onSent is { } sent)
                {
                    await sent(key).ConfigureAwait(false);
                }
            }
        }
        catch (Exception) when (ending.IsCancellationRequested)
        {
            // The run ended, and whatever its end cut short, however the
            // store's client reports that, says only so: what is not at the
            // store yet is the sync's.
        }
        catch (Exception exception) when (!ending.IsCancellationRequested)
        {
            // Whatever the store or the read back said, it is said once, as
            // the reason this stopped, and never to the run: the store is
            // behind as it would have been without this.
            _stoppedBecause = exception.Message;
            _ = _waiting.Writer.TryComplete();
            Log.WriteBehindStopped(_log, new LogLabel(DestinationName), exception.Message);
        }
    }

    private async ValueTask<Stream> ReadBackAsync(ObjectKey key, CancellationToken cancellationToken)
    {
        foreach (var source in _sources)
        {
            var read = await source.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false);
            if (read is { Outcome: OpenReadOutcome.Found, Content: { } content })
            {
                return content;
            }
        }

        throw new IOException(Strings.FormatStoreWriteBehind_BlobNowhere(key.Value));
    }
}
