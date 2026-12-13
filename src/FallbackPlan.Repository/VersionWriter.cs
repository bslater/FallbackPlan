using Bodu;
using FallbackPlan.Domain.Identifiers;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository;

/// <summary>
/// What the catalogue records of one file version a tree snapshot created
/// (architecture 02 §7): its length, the identity and time the next
/// incremental compares, and its metadata digest.
/// </summary>
/// <param name="ObjectId">The version's manifest.</param>
/// <param name="LogicalLength">The version's length.</param>
/// <param name="ModifiedAt">The modification time the next incremental compares.</param>
/// <param name="IdentityDevice">The device of the file's identity at scan time.</param>
/// <param name="IdentityFileId">The file's identity on that device at scan time.</param>
/// <param name="HasAlternateStreams">Whether the version has alternate streams.</param>
/// <param name="MetadataDigest">The digest of the version's metadata, which the next incremental compares.</param>
/// <param name="ContentsOf">
/// A version whose content is another's, the version it was rewritten from,
/// when its own manifest names none of its segments (ADR-0202): what the
/// version needs is then that version's.
/// </param>
internal readonly record struct CapturedFileFacts(
    ObjectId ObjectId,
    ulong LogicalLength,
    ulong? ModifiedAt,
    ulong? IdentityDevice,
    ulong? IdentityFileId,
    bool HasAlternateStreams,
    ReadOnlyMemory<byte>? MetadataDigest,
    ObjectId? ContentsOf);

/// <summary>Where a <see cref="VersionWriter"/> records what it is handed.</summary>
internal interface IVersionRows : IDisposable
{
    /// <summary>Opens a transaction that commits when disposed.</summary>
    IDisposable Batch();

    /// <summary>Records one version's row and the objects it needs.</summary>
    void Record(in CapturedFileFacts facts, IReadOnlyList<ObjectId> contents);
}

/// <summary>
/// Records each file version a publish creates in the live catalogue as the
/// walk publishes it, through a connection of its own, beside the walk
/// (ADR-0236).
/// </summary>
/// <remarks>
/// <para>
/// SQLite lets one connection write at a time, and a set's sync, retention
/// and deletion each write the catalogue through a connection of their own
/// beside its backup (ADR-0010 Amendment 5). So the writer records whatever
/// waits in one transaction and commits as soon as nothing more waits: none
/// of them waits for the walk, only for one of its transactions.
/// </para>
/// <para>
/// A writer that keeps up with the walk would open a transaction for every
/// few versions it is handed. So once woken it gathers, holding no
/// transaction, until <see cref="GatherBeforeWriting"/> versions wait or its
/// window has passed, and writes them in one (ADR-0236 Amendment 1). A walk
/// held at either bound, and a finish, end the gathering at once.
/// </para>
/// <para>
/// What waits is bounded by <see cref="MostVersionsWaiting"/> and
/// <see cref="MostContentsWaiting"/>, and the walk waits at either bound. A
/// version whose contents alone pass the second goes alone, once nothing else
/// waits, rather than never.
/// </para>
/// <para>
/// A writer that fails drops what waits and what it is handed after, so it
/// never holds the walk, and <see cref="FinishAsync"/> throws what it failed
/// with: the projection fails as it did when it recorded the versions itself,
/// over a snapshot already durable (ADR-0236 §5).
/// </para>
/// </remarks>
internal sealed class VersionWriter : IAsyncDisposable
{
    /// <summary>At most this many versions wait to be recorded.</summary>
    internal const int MostVersionsWaiting = 4_096;

    /// <summary>At most this many objects of their contents wait.</summary>
    internal const int MostContentsWaiting = 65_536;

    /// <summary>A writer opens a transaction once this many versions wait, or its window has passed.</summary>
    internal const int GatherBeforeWriting = 1_024;

    /// <summary>How long a writer gathers, from when it is woken, before it writes what waits.</summary>
    internal static readonly TimeSpan GatherAtMost = TimeSpan.FromMilliseconds(50);

    private readonly IVersionRows _rows;
    private readonly Action? _beforeBatch;
    private readonly TimeSpan _gatherAtMost;
    private readonly Lock _lock = new();
    private readonly Queue<(CapturedFileFacts Facts, ObjectId[] Contents)> _waiting = new();
    private readonly ManualResetEventSlim _room = new(true);
    private readonly Task _writing;
    private TaskCompletionSource? _handed;
    private int _wakeAt = 1;
    private int _contentsWaiting;
    private bool _finished;
    private bool _stopped;
    private Exception? _fault;
    private bool _disposed;

    /// <summary>Starts a writer that records into <paramref name="rows"/>, which it owns.</summary>
    /// <param name="rows">Where versions are recorded.</param>
    /// <param name="beforeBatch">Called on the writer before each transaction it opens.</param>
    /// <param name="gatherAtMost">How long it gathers before it writes; <see cref="GatherAtMost"/> if not given.</param>
    internal VersionWriter(IVersionRows rows, Action? beforeBatch = null, TimeSpan? gatherAtMost = null)
    {
        _rows = rows;
        _beforeBatch = beforeBatch;
        _gatherAtMost = gatherAtMost ?? GatherAtMost;
        _writing = Task.Run(WriteAsync, CancellationToken.None);
    }

    /// <summary>A writer through a connection of its own to <paramref name="catalogue"/>'s file.</summary>
    internal static VersionWriter Beside(CatalogueDb catalogue, Action? beforeBatch = null) =>
        new(new CatalogueRows(catalogue.Beside()), beforeBatch);

    /// <summary>
    /// Hands one version to be recorded, waiting while the bounds are full.
    /// A writer that has failed or stopped takes nothing.
    /// </summary>
    public void Hand(in CapturedFileFacts facts, ObjectId[] contents)
    {
        ThrowHelper.ThrowIfNull(contents);
        while (true)
        {
            TaskCompletionSource? handed = null;
            var queued = false;
            lock (_lock)
            {
                if (_stopped)
                {
                    return;
                }

                if (_finished)
                {
                    throw new InvalidOperationException(Resources.Strings.VersionWriter_HandedAfterFinish);
                }

                if (_waiting.Count == 0
                    || (_waiting.Count < MostVersionsWaiting && _contentsWaiting + contents.Length <= MostContentsWaiting))
                {
                    _waiting.Enqueue((facts, contents));
                    _contentsWaiting += contents.Length;
                    if (_waiting.Count >= _wakeAt)
                    {
                        handed = _handed;
                        _handed = null;
                    }

                    queued = true;
                }
                else
                {
                    // Set again by the writer as it takes a version, or as it
                    // stops: either may come before the wait below. A writer
                    // still gathering is woken, or the walk would wait out
                    // its window.
                    _room.Reset();
                    handed = _handed;
                    _handed = null;
                }
            }

            handed?.TrySetResult();
            if (queued)
            {
                return;
            }

            _room.Wait();
        }
    }

    /// <summary>
    /// Waits for every version handed to be recorded, and throws what the
    /// writer failed with, if it did.
    /// </summary>
    public async Task FinishAsync()
    {
        Wake(finish: true, stop: false);
        await _writing.ConfigureAwait(false);
        if (_fault is { } fault)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fault);
        }
    }

    /// <summary>Stops the writer, recording nothing that still waits, and closes its connection.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Wake(finish: true, stop: true);
        await _writing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _rows.Dispose();
        _room.Dispose();
    }

    private void Wake(bool finish, bool stop)
    {
        TaskCompletionSource? handed;
        lock (_lock)
        {
            _finished |= finish;
            if (stop)
            {
                _stopped = true;
                _waiting.Clear();
                _contentsWaiting = 0;
            }

            handed = _handed;
            _handed = null;
            _room.Set();
        }

        handed?.TrySetResult();
    }

    private async Task WriteAsync()
    {
        try
        {
            while (true)
            {
                Task? more = null;
                lock (_lock)
                {
                    if (_waiting.Count == 0)
                    {
                        if (_finished || _stopped)
                        {
                            return;
                        }

                        _wakeAt = 1;
                        _handed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        more = _handed.Task;
                    }
                }

                if (more is not null)
                {
                    await more.ConfigureAwait(false);
                    continue;
                }

                await GatherAsync().ConfigureAwait(false);
                _beforeBatch?.Invoke();
                using (_rows.Batch())
                {
                    while (Take(out var next))
                    {
                        _rows.Record(next.Facts, next.Contents);
                    }
                }
            }
        }
        catch (Exception failure)
        {
            lock (_lock)
            {
                _fault = failure;
                _stopped = true;
                _waiting.Clear();
                _contentsWaiting = 0;
                _room.Set();
            }
        }
    }

    private async Task GatherAsync()
    {
        Task gathered;
        lock (_lock)
        {
            // A walk that found no room before the writer came here hands
            // nothing more until the writer takes one; it is not gathered for.
            if (_waiting.Count >= GatherBeforeWriting || _finished || _stopped || !_room.IsSet)
            {
                return;
            }

            _wakeAt = GatherBeforeWriting;
            _handed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gathered = _handed.Task;
        }

        await Task.WhenAny(gathered, Task.Delay(_gatherAtMost)).ConfigureAwait(false);
        lock (_lock)
        {
            _handed = null;
        }
    }

    private bool Take(out (CapturedFileFacts Facts, ObjectId[] Contents) next)
    {
        lock (_lock)
        {
            if (_stopped || !_waiting.TryDequeue(out next))
            {
                next = default;
                return false;
            }

            _contentsWaiting -= next.Contents.Length;
            _room.Set();
            return true;
        }
    }

    /// <summary>Rows recorded through a catalogue connection the writer owns.</summary>
    private sealed class CatalogueRows(CatalogueDb catalogue) : IVersionRows
    {
        public IDisposable Batch() => catalogue.Batch();

        public void Record(in CapturedFileFacts facts, IReadOnlyList<ObjectId> contents)
        {
            catalogue.RecordFileVersion(
                facts.ObjectId,
                facts.LogicalLength,
                facts.ModifiedAt,
                facts.IdentityDevice,
                facts.IdentityFileId,
                facts.HasAlternateStreams,
                facts.MetadataDigest);
            catalogue.RecordVersionContents(facts.ObjectId, contents);
            if (facts.ContentsOf is { } rewrittenFrom)
            {
                catalogue.RecordVersionContentsOf(facts.ObjectId, rewrittenFrom);
            }
        }

        public void Dispose() => catalogue.Dispose();
    }
}
