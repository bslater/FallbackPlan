using System.Diagnostics;
using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository;

/// <summary>
/// How much of a run's counted plan is backed up (FR-SVC-006, ADR-0088 and
/// its Amendment 1), in bytes and in files: content the store has
/// acknowledged, and content the run did not write because the store already
/// holds it.
/// </summary>
/// <remarks>
/// <para>
/// Content counts in the order it was archived, and only once the blob holding
/// it and every blob opened before that one have been acknowledged. Blobs
/// upload several at a time and land in any order, so the count is the plan
/// bytes archived before the oldest blob still unacknowledged — a watermark,
/// which never moves back.
/// </para>
/// <para>
/// A file contributes exactly its planned length. Its segments count up to
/// that length and no further, so a file read again because it changed under
/// the reader, or archived beside its alternate streams, never counts twice;
/// whatever its segments did not cover — a sparse file's holes, a file that
/// failed partway or shrank — counts where the file ended. Each file in
/// flight has its own share of the count, a <see cref="FileTally"/>, so files
/// archived at once never spend each other's lengths (ADR-0229 §6).
/// </para>
/// <para>
/// A segment reused from another this run claimed but has not yet appended —
/// the same content twice in flight, the later copy winning the claim —
/// counts where that claimant is appended, never ahead of the blob that will
/// hold it, or where the claimant lets the claim go unwritten.
/// </para>
/// <para>
/// A file counts once everything archived up to its end has been
/// acknowledged, measured in records rather than bytes: a record the plan
/// does not count, such as an alternate stream's, still waits for its blob.
/// A file open alone for its whole life ends at every record appended by
/// then. A file in flight beside others ends after its own last record
/// (ADR-0229 §6): files in flight are recorded in walk order, and another
/// may have appended since. A file counts once its own end is
/// acknowledged, whichever ended first: files in flight append in either
/// order, and the files counted then name the same files as the bytes. The
/// count still never moves back. An unchanged or renamed file counts at
/// once, and a file that failed never does, since none of it reached the
/// store.
/// </para>
/// </remarks>
internal sealed class BackedUpTally
{
    private readonly Lock _gate = new();
    private readonly Dictionary<BlobId, Position> _uploading = [];
    private readonly Dictionary<ObjectId, long> _awaitingClaimant = [];
    private readonly PriorityQueue<long, long> _fileEnds = new();
    private long _archived;
    private long _records;
    private long _alreadyStored;
    private Position? _openStart;
    private long _filesBackedUp;
    private int _filesOpen;
    private long _filesBegun;

    /// <summary>
    /// Called after an acknowledgement moves the count forward, outside the
    /// tally's lock and on the uploading thread.
    /// </summary>
    public Action? Advanced { get; set; }

    /// <summary>The plan's bytes backed up so far.</summary>
    public long BackedUp => Read().Bytes;

    /// <summary>The plan's files backed up so far.</summary>
    public long FilesBackedUp => Read().Files;

    /// <summary>Both measures, taken together so a report never pairs two moments.</summary>
    public (long Bytes, long Files) Read()
    {
        lock (_gate)
        {
            var bytes = _archived;
            var records = _records;
            if (_openStart is { } open)
            {
                bytes = Math.Min(bytes, open.Bytes);
                records = Math.Min(records, open.Records);
            }

            foreach (var start in _uploading.Values)
            {
                bytes = Math.Min(bytes, start.Bytes);
                records = Math.Min(records, start.Records);
            }

            while (_fileEnds.TryPeek(out _, out var end) && end <= records)
            {
                _fileEnds.Dequeue();
                _filesBackedUp++;
            }

            return (bytes + _alreadyStored, _filesBackedUp);
        }
    }

    /// <summary>A planned file begins: its segments may count up to <paramref name="plannedBytes"/>.</summary>
    /// <param name="plannedBytes">The file's length as the walk saw it.</param>
    /// <returns>The file's share of the count, which its archive and its end are given.</returns>
    public FileTally BeginFile(long plannedBytes)
    {
        lock (_gate)
        {
            var alone = _filesOpen++ == 0;
            return new FileTally(this, Math.Max(0, plannedBytes))
            {
                Through = _records,
                BegunAt = ++_filesBegun,
                BegunAlone = alone,
            };
        }
    }

    /// <summary>
    /// The rest of <paramref name="file"/> is content the store already holds
    /// — an unchanged or renamed file — so it counts now.
    /// </summary>
    public void RestAlreadyStored(FileTally file)
    {
        ArgumentNullException.ThrowIfNull(file);
        Debug.Assert(ReferenceEquals(file.Owner, this), "a file's share is ended by the tally that began it");
        lock (_gate)
        {
            _alreadyStored += file.Budget - file.Counted;
            file.Counted = file.Budget;
            file.AlreadyStored = true;
        }
    }

    /// <summary><paramref name="file"/> ends: whatever its segments did not cover counts here.</summary>
    /// <param name="file">The file's share of the count.</param>
    /// <param name="published">Whether the file made it into the snapshot, rather than failing.</param>
    public void EndFile(FileTally file, bool published)
    {
        ArgumentNullException.ThrowIfNull(file);
        Debug.Assert(ReferenceEquals(file.Owner, this), "a file's share is ended by the tally that began it");
        lock (_gate)
        {
            _filesOpen--;
            _archived += file.Budget - file.Counted;
            file.Counted = file.Budget;
            if (published && file.AlreadyStored)
            {
                _filesBackedUp++;
            }
            else if (published)
            {
                // A file open for its whole life alone appended everything
                // since it began, its alternate streams' records included.
                // Beside another, its end is after its own last record.
                var alone = file.BegunAlone && file.BegunAt == _filesBegun;
                var end = alone || file.AwaitedClaimant ? _records : file.Through;
                _fileEnds.Enqueue(end, end);
            }
        }
    }

    /// <summary>
    /// A claim was let go unwritten: what other segments counted on its
    /// append counts here, where the claimant ended (ADR-0229 §5).
    /// </summary>
    /// <param name="objectId">The claimed record.</param>
    public void ClaimReleased(ObjectId objectId)
    {
        lock (_gate)
        {
            if (_awaitingClaimant.Remove(objectId, out var waiting))
            {
                _archived += waiting;
            }
        }
    }

    /// <summary>A blob was opened to append to; what is archived from here waits on it.</summary>
    public void BlobOpened()
    {
        lock (_gate)
        {
            _openStart = new Position(_archived, _records);
        }
    }

    /// <summary>The open blob was sealed and handed to the uploaders.</summary>
    /// <param name="blobId">The sealed blob.</param>
    public void BlobSealed(BlobId blobId)
    {
        lock (_gate)
        {
            if (_openStart is { } start)
            {
                _uploading[blobId] = start;
            }

            _openStart = null;
        }
    }

    /// <summary>The store acknowledged a blob.</summary>
    /// <param name="blobId">The acknowledged blob.</param>
    public void BlobAcknowledged(BlobId blobId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _uploading.Remove(blobId);
        }

        if (removed)
        {
            Advanced?.Invoke();
        }
    }

    /// <summary>A segment's record was appended to the open blob.</summary>
    /// <param name="file">The file it is part of, or <see langword="null"/> for one the plan does not count.</param>
    /// <param name="objectId">The record's object identifier.</param>
    /// <param name="length">Its logical length, or zero for content the plan did not count.</param>
    public void RecordAppended(FileTally? file, ObjectId objectId, long length)
    {
        lock (_gate)
        {
            _archived += Counted(file, length);
            _records++;
            if (file is not null)
            {
                file.Through = _records;
            }

            if (_awaitingClaimant.Remove(objectId, out var waiting))
            {
                _archived += waiting;
            }
        }
    }

    /// <summary>A segment needed no new record of its own.</summary>
    /// <param name="file">The file it is part of, or <see langword="null"/> for one the plan does not count.</param>
    /// <param name="objectId">The record it refers to.</param>
    /// <param name="length">Its logical length, or zero for content the plan did not count.</param>
    /// <param name="claimantPending">
    /// Whether that record was claimed by another segment of this run and is
    /// not yet appended, so it counts when that one is.
    /// </param>
    public void SegmentReused(FileTally? file, ObjectId objectId, long length, bool claimantPending)
    {
        lock (_gate)
        {
            var counted = Counted(file, length);
            if (claimantPending)
            {
                _awaitingClaimant[objectId] = _awaitingClaimant.GetValueOrDefault(objectId) + counted;
                if (file is not null)
                {
                    file.AwaitedClaimant = true;
                }
            }
            else
            {
                _archived += counted;

                // The record is somewhere before here, this run's or an
                // earlier run's.
                if (file is not null)
                {
                    file.Through = _records;
                }
            }
        }
    }

    private static long Counted(FileTally? file, long length)
    {
        if (file is null)
        {
            return 0;
        }

        var counted = Math.Min(length, file.Budget - file.Counted);
        file.Counted += counted;
        return counted;
    }

    /// <summary>A point in the archive order: the plan's bytes archived, and records appended, before it.</summary>
    private readonly record struct Position(long Bytes, long Records);
}
