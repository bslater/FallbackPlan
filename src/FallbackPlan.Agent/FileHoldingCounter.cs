using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Repository.Catalogue;

namespace FallbackPlan.Agent;

/// <summary>
/// Counts a destination's files of one snapshot as the blobs their content is
/// read from land there (ADR-0088 Amendment 1). A file is held once every
/// blob it needs is; a file with no content needs none.
/// </summary>
/// <remarks>
/// Fed every key the destination holds, those it held before the sync and
/// those the sync delivers alike, so a destination that already holds most of
/// a backup is counted from where it stands rather than from nothing.
/// </remarks>
internal sealed class FileHoldingCounter
{
    private readonly Dictionary<string, int> _blobOfKey = new(StringComparer.Ordinal);
    private readonly List<int>[] _filesOfBlob;
    private readonly int[] _missing;
    private readonly bool[] _landed;
    private long _held;

    /// <summary>Builds the counter from the snapshot's content and the key each blob is stored under.</summary>
    /// <param name="content">The snapshot's files as the blobs they need.</param>
    /// <param name="keyOf">The store key of one of those blobs.</param>
    public FileHoldingCounter(SnapshotContent content, Func<ContentBlob, string> keyOf)
    {
        Total = content.Files;
        _held = content.Files - content.FileBlobs.Count;
        _landed = new bool[content.Blobs.Count];
        _filesOfBlob = new List<int>[content.Blobs.Count];
        for (var blob = 0; blob < content.Blobs.Count; blob++)
        {
            _blobOfKey[keyOf(content.Blobs[blob])] = blob;
            _filesOfBlob[blob] = [];
        }

        _missing = new int[content.FileBlobs.Count];
        for (var file = 0; file < content.FileBlobs.Count; file++)
        {
            _missing[file] = content.FileBlobs[file].Length;
            foreach (var blob in content.FileBlobs[file])
            {
                _filesOfBlob[blob].Add(file);
            }
        }
    }

    /// <summary>The snapshot's files.</summary>
    public long Total { get; }

    /// <summary>Of them, how many the destination holds.</summary>
    public long Held => _held;

    /// <summary>The destination holds <paramref name="key"/>.</summary>
    /// <param name="key">A store key it holds, whether or not any file needs it.</param>
    /// <returns>Whether that brought a file in.</returns>
    public bool Landed(string key)
    {
        if (!_blobOfKey.TryGetValue(key, out var blob) || _landed[blob])
        {
            return false;
        }

        _landed[blob] = true;
        var moved = false;
        foreach (var file in _filesOfBlob[blob])
        {
            if (--_missing[file] == 0)
            {
                _held++;
                moved = true;
            }
        }

        return moved;
    }
}

/// <summary>
/// One sync's live count of the newest backup's files at its destination
/// (ADR-0088 Amendment 1), published where the status reads it until the sync
/// ends. The ledger's own figure moves only once a pass has succeeded.
/// </summary>
/// <remarks>
/// <para>
/// It also crosses off, from what the same keys say, the blobs a restore of
/// the backup the sync carries reads, so the sync can tell whether it leaves
/// the destination whole (ADR-0198 Amendment 2).
/// </para>
/// <para>
/// An older backup the pass carries is judged when its record is asked
/// about, from every blob the destination was found holding (Amendment 4).
/// Its closure is asked of the catalogue only where the destination lacks
/// some blob the catalogue locates: a pass that carries a destination's
/// whole history, as its first does, pays one closure for each backup only
/// where the destination is short of something.
/// </para>
/// </remarks>
internal sealed class SyncCount : IDisposable
{
    private const string BlobPrefix = "blobs/";

    private readonly FileHoldingCounter _counter;
    private readonly LiveHolding _live;
    private readonly SnapshotClosure? _closure;
    private readonly string? _carried;
    private readonly ArchiveHandle _archive;
    private readonly Dictionary<string, byte[]> _older;
    private readonly Microsoft.Extensions.Logging.ILogger _log;
    private readonly LogLabel _set;
    private readonly LogLabel _destination;
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);
    private readonly HashSet<string> _olderLacking = new(StringComparer.Ordinal);
    private int _olderWithheld;
    private bool? _holdsEveryLocated;
    private bool _withheld;

    private SyncCount(
        FileHoldingCounter counter, LiveHolding live, SnapshotClosure? closure, string? carried,
        ArchiveHandle archive, Dictionary<string, byte[]> older,
        Microsoft.Extensions.Logging.ILogger log, LogLabel set, LogLabel destination)
    {
        _log = log;
        _set = set;
        _destination = destination;
        _counter = counter;
        _live = live;
        _closure = closure;
        _carried = carried;
        _archive = archive;
        _older = older;
    }

    /// <summary>
    /// Starts counting, or returns null when the set has no backup yet and so
    /// nothing to count against, or when its catalogue cannot say what the
    /// backup's files need: the count is a display, and the sync goes on
    /// without it.
    /// </summary>
    /// <param name="runtime">Where the count is published.</param>
    /// <param name="set">The set being synced.</param>
    /// <param name="destination">The destination being filled.</param>
    /// <param name="archive">The set's archive, whose catalogue says what each file needs.</param>
    /// <param name="carried">
    /// The store key of the snapshot the sync carries and the destination is
    /// owed, whose blobs are crossed off as they are found there; null for none.
    /// </param>
    public static SyncCount? Start(
        ServiceRuntime runtime, BackupSetConfiguration set, string destination, ArchiveHandle archive,
        string? carried = null)
    {
        try
        {
            return Build(runtime, set, destination, archive, carried);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.SyncCountUnavailable(
                runtime.LoggerFor<SyncCount>(), new LogLabel(set.Name), new LogLabel(destination), exception.Message);
            return null;
        }
    }

    private static SyncCount? Build(
        ServiceRuntime runtime, BackupSetConfiguration set, string destination, ArchiveHandle archive,
        string? carried)
    {
        using var catalogue = archive.OpenReadCatalogue();
        var setId = Convert.FromHexString(set.Id);
        var snapshots = catalogue.EnumerateSnapshots()
            .Where(row => row.BackupSetId.Span.SequenceEqual(setId))
            .ToList();
        if (snapshots.Count == 0)
        {
            return null;
        }

        using var derive = new Repository.Crypto.StoreBlobKeyDeriver(archive.Repository.Keys.KeyIdKey);
        string KeyOf(ContentBlob blob) =>
            Repository.Packing.BlobStoreKeys.ForBlob(blob.Class, blob.StoreBlobKey ?? derive.Derive(blob.BlobId)).Value;

        var counter = new FileHoldingCounter(catalogue.ContentOf(snapshots[0].SnapshotId.Span), KeyOf);

        // The catalogue may not hold the snapshot the sync carries yet; then
        // it cannot say what that snapshot needs, and nothing is crossed off.
        var owed = carried is null
            ? null
            : snapshots.FirstOrDefault(row => string.Equals(
                Repository.Packing.MetadataStoreKeys.Snapshot(row.DeviceId.Span, row.BackupSetId.Span, row.SnapshotId.Span).Value,
                carried,
                StringComparison.Ordinal));
        var closure = owed is null
            ? null
            : new SnapshotClosure([.. catalogue.ClosureOf(owed.SnapshotId.Span)
                .Select(blob => (blob.StoreBlobKey ?? derive.Derive(blob.BlobId)).ToBase32())]);

        // Every other backup of the set, by its record's key, judged only if
        // the pass asks to send its record (Amendment 4).
        var older = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var row in snapshots)
        {
            var key = Repository.Packing.MetadataStoreKeys.Snapshot(row.DeviceId.Span, row.BackupSetId.Span, row.SnapshotId.Span).Value;
            if (!string.Equals(key, carried, StringComparison.Ordinal))
            {
                older[key] = row.SnapshotId.ToArray();
            }
        }

        return new SyncCount(
            counter, runtime.Holdings.Track(set.Id, destination, counter.Total), closure, closure is null ? null : carried,
            archive, older, runtime.LoggerFor<SyncCount>(), new LogLabel(set.Name), new LogLabel(destination));
    }

    /// <summary>
    /// Starts counting from what the destination already holds under
    /// <c>blobs/</c>, or returns null as <see cref="Start"/> does.
    /// </summary>
    /// <param name="runtime">Where the count is published.</param>
    /// <param name="set">The set being synced.</param>
    /// <param name="destination">The destination being filled.</param>
    /// <param name="archive">The set's archive.</param>
    /// <param name="replica">The destination's store, listed once for what it holds.</param>
    /// <param name="carried">As <see cref="Start"/> takes it.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    public static async ValueTask<SyncCount?> StartAsync(
        ServiceRuntime runtime, BackupSetConfiguration set, string destination, ArchiveHandle archive,
        Storage.Abstractions.IObjectStore replica, string? carried, CancellationToken cancellationToken)
    {
        var count = Start(runtime, set, destination, archive, carried);
        if (count is null)
        {
            return null;
        }

        try
        {
            await foreach (var held in replica.ListAsync(
                Storage.Abstractions.ObjectPrefix.Parse("blobs/"), Storage.Abstractions.ListOptions.Default,
                cancellationToken).ConfigureAwait(false))
            {
                count.Landed(held.Key.Value);
            }
        }
        catch
        {
            count.Dispose();
            throw;
        }

        count._live.Report(count._counter.Held);
        return count;
    }

    /// <summary>What the destination held before anything was sent, counted at once.</summary>
    /// <param name="keys">Every key it declared holding.</param>
    public void Seed(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            Landed(key);
        }

        _live.Report(_counter.Held);
    }

    /// <summary>The destination holds <paramref name="key"/> now.</summary>
    /// <param name="key">A key the sync found held or delivered.</param>
    public void Holds(string key)
    {
        if (Landed(key))
        {
            _live.Report(_counter.Held);
        }
    }

    /// <summary>
    /// What the destination still lacks of the snapshot the sync carries, in
    /// the ledger's words, or null where it lacks nothing or the catalogue
    /// could not say what the snapshot needs.
    /// </summary>
    public string? Shortfall() => ShortfallOf(_closure, _withheld, _olderWithheld, _olderLacking);

    /// <summary>
    /// What a destination lacks, in the ledger's words: of the carried
    /// snapshot's <paramref name="closure"/>, its record held back where
    /// <paramref name="withheld"/>, and of <paramref name="olderWithheld"/>
    /// older backups held back for want of <paramref name="olderLacking"/>;
    /// or null where it lacks none of them.
    /// </summary>
    internal static string? ShortfallOf(
        SnapshotClosure? closure, bool withheld, int olderWithheld, IReadOnlyCollection<string> olderLacking)
    {
        if (closure is { Lacking: > 0 })
        {
            return (withheld, olderWithheld > 0) switch
            {
                (false, false) => Strings.FormatSyncCount_NewestShort(closure.Lacking, closure.FirstLacking),
                (true, false) => Strings.FormatSyncCount_NewestShortWithheld(closure.Lacking, closure.FirstLacking),
                (false, true) => Strings.FormatSyncCount_NewestShortOlderWithheld(
                    closure.Lacking, closure.FirstLacking, olderWithheld),
                (true, true) => Strings.FormatSyncCount_NewestShortBothWithheld(
                    closure.Lacking, closure.FirstLacking, olderWithheld),
            };
        }

        return olderWithheld > 0
            ? Strings.FormatSyncCount_OlderShort(olderWithheld, olderLacking.Count, olderLacking.Min(StringComparer.Ordinal))
            : null;
    }

    /// <summary>
    /// Whether the sync holds back the record at <paramref name="key"/>: the
    /// carried snapshot's, while the destination lacks any blob it needs
    /// (ADR-0198 Amendment 3), or an older backup's of the set, while the
    /// destination lacks any blob a restore of it reads (Amendment 4). Asked
    /// once every blob has been offered.
    /// </summary>
    /// <param name="key">A snapshot record the destination lacks.</param>
    public bool Withholds(string key)
    {
        if (string.Equals(key, _carried, StringComparison.Ordinal))
        {
            if (_closure is not { Lacking: > 0 })
            {
                return false;
            }

            _withheld = true;
            return true;
        }

        if (!_older.TryGetValue(key, out var snapshotId))
        {
            return false;
        }

        List<string> lacking;
        try
        {
            if (HoldsEveryLocated())
            {
                return false;
            }

            lacking = [.. OlderClosure(snapshotId).Where(name => !_held.Contains(name))];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.SyncOlderUnjudged(_log, _set, _destination, exception.Message);
            return false;
        }

        if (lacking.Count == 0)
        {
            return false;
        }

        _olderLacking.UnionWith(lacking);
        _olderWithheld++;
        return true;
    }

    /// <summary>
    /// How many blobs the destination lacks of the backups whose records the
    /// pass held back, the carried one's and any older one's, and the first.
    /// </summary>
    public (int Lacking, string? First) Lacking
    {
        get
        {
            var lacking = new HashSet<string>(_olderLacking, StringComparer.Ordinal);
            if (_closure is { } closure)
            {
                lacking.UnionWith(closure.LackingNames);
            }

            return (lacking.Count, lacking.Count == 0 ? null : lacking.Min(StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Whether the destination was found holding every blob the catalogue
    /// locates any object in, which holds every backup's closure: asked once,
    /// when every blob has been offered.
    /// </summary>
    private bool HoldsEveryLocated()
    {
        if (_holdsEveryLocated is { } known)
        {
            return known;
        }

        using var catalogue = _archive.OpenReadCatalogue();
        using var derive = new Repository.Crypto.StoreBlobKeyDeriver(_archive.Repository.Keys.KeyIdKey);
        var holds = catalogue.LocatedBlobs().All(blob => _held.Contains(derive.Derive(blob).ToBase32()));
        _holdsEveryLocated = holds;
        return holds;
    }

    private List<string> OlderClosure(byte[] snapshotId)
    {
        using var catalogue = _archive.OpenReadCatalogue();
        using var derive = new Repository.Crypto.StoreBlobKeyDeriver(_archive.Repository.Keys.KeyIdKey);
        return [.. catalogue.ClosureOf(snapshotId)
            .Select(blob => (blob.StoreBlobKey ?? derive.Derive(blob.BlobId)).ToBase32())];
    }

    private bool Landed(string key)
    {
        if (key.StartsWith(BlobPrefix, StringComparison.Ordinal))
        {
            _held.Add(key[(key.LastIndexOf('/') + 1)..]);
        }

        _closure?.Landed(key);
        return _counter.Landed(key);
    }

    /// <inheritdoc />
    public void Dispose() => _live.Dispose();
}
