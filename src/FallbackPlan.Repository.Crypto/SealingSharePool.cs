using System.Threading.Channels;

namespace FallbackPlan.Repository.Crypto;

/// <summary>
/// Sealing shares made ahead, off the thread that seals
/// ([ADR-0226](../../docs/adr/0226-a-record-key-is-sealed-with-a-share-prepared-ahead.md)):
/// one producer keeps up to the pool's depth of
/// <see cref="PreparedSealingShare"/>s ready for one recipient, and a take
/// that finds none ready makes one where it is. A taker never waits on the
/// producer, so the pool can only take work off the thread that takes.
/// </summary>
/// <remarks>
/// <para>
/// The producer makes a share only when there is room for it, so it does at
/// most the depth's worth of work more than the takers use. Its processor
/// time is the service's like any other, and what meters the service sees
/// it.
/// </para>
/// <para>
/// A ready share holds the secret that keys one future seal. The holder of
/// a pool is a writer, which already holds what derives the keys those
/// seals protect, so holding the shares ahead lets nobody read what they
/// could not already.
/// </para>
/// </remarks>
public sealed class SealingSharePool : IDisposable
{
    private readonly byte[] _recipientPublicKey;
    private readonly Channel<PreparedSealingShare>? _ready;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _producer;
    private long _taken;
    private long _preparedOnTake;
    private int _disposed;

    /// <summary>A pool for <paramref name="recipientPublicKey"/>, filling to <paramref name="depth"/> at once.</summary>
    /// <param name="recipientPublicKey">The key every share is prepared for.</param>
    /// <param name="depth">How many shares to keep ready; zero makes every share at its take.</param>
    /// <exception cref="ArgumentException">The key is the wrong length or a low-order point.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="depth"/> is negative.</exception>
    public SealingSharePool(ReadOnlySpan<byte> recipientPublicKey, int depth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        ContentSealing.ThrowIfUnsealableRecipient(recipientPublicKey, nameof(recipientPublicKey));
        _recipientPublicKey = recipientPublicKey.ToArray();

        if (depth == 0)
        {
            _producer = Task.CompletedTask;
            return;
        }

        _ready = Channel.CreateBounded<PreparedSealingShare>(new BoundedChannelOptions(depth)
        {
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _producer = Task.Run(() => ProduceAsync(_stopping.Token));
    }

    /// <summary>How many shares are ready now.</summary>
    public int Ready => _ready?.Reader.Count ?? 0;

    /// <summary>How many shares the pool has handed out.</summary>
    public long Taken => Interlocked.Read(ref _taken);

    /// <summary>How many of those it had none ready for, and made at the take.</summary>
    public long PreparedOnTake => Interlocked.Read(ref _preparedOnTake);

    /// <summary>Whether the pool prepares for <paramref name="recipientPublicKey"/>.</summary>
    public bool IsFor(ReadOnlySpan<byte> recipientPublicKey) => recipientPublicKey.SequenceEqual(_recipientPublicKey);

    /// <summary>A share no one else has: a ready one, or one made now.</summary>
    /// <exception cref="ObjectDisposedException">The pool is disposed.</exception>
    public PreparedSealingShare Take()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Interlocked.Increment(ref _taken);
        if (_ready is not null && _ready.Reader.TryRead(out var share))
        {
            return share;
        }

        Interlocked.Increment(ref _preparedOnTake);
        return PreparedSealingShare.Prepare(_recipientPublicKey);
    }

    private async Task ProduceAsync(CancellationToken stopping)
    {
        var ready = _ready!.Writer;
        try
        {
            while (await ready.WaitToWriteAsync(stopping).ConfigureAwait(false))
            {
                var share = PreparedSealingShare.Prepare(_recipientPublicKey);
                if (!ready.TryWrite(share))
                {
                    share.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Disposal; the shares already written are zeroed there.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A share that cannot be made ahead cannot be made at the take
            // either, and the take is where that failure belongs: on the
            // thread sealing a record, not in the disposal of whoever owns
            // the pool. Every take from here on makes its own.
        }
    }

    /// <summary>Stops the producer and zeroes every share still ready.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopping.Cancel();
        _ready?.Writer.TryComplete();

        // At most one preparation is under way, and it ends without waiting
        // on anything; the shares are drained only once nothing can add one.
        _producer.GetAwaiter().GetResult();
        while (_ready is not null && _ready.Reader.TryRead(out var share))
        {
            share.Dispose();
        }

        _stopping.Dispose();
    }
}
