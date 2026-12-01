using System.Runtime.CompilerServices;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>What a forensic scan is asked to recover — a scan MUST accept a target (specification 07 §10).</summary>
public abstract record ForensicTarget
{
    private ForensicTarget()
    {
    }

    /// <summary>The whole repository.</summary>
    public sealed record Everything : ForensicTarget;

    /// <summary>A named set of object identifiers.</summary>
    public sealed record Objects(IReadOnlySet<ObjectId> Ids) : ForensicTarget;

    /// <summary>One snapshot by its 16-byte identity.</summary>
    public sealed record Snapshot(ReadOnlyMemory<byte> SnapshotId) : ForensicTarget;

    /// <summary>
    /// One path of one snapshot, a file or a folder and everything beneath
    /// it: the folders from the snapshot's root to it are read, and nothing
    /// beside them (architecture 02 §8.2). Its separator is <c>/</c>, and an
    /// empty path is the whole snapshot.
    /// </summary>
    public sealed record SnapshotPath(ReadOnlyMemory<byte> SnapshotId, string Path) : ForensicTarget;
}

/// <summary>The outcome of a forensic rebuild — a report, never a repair (07 §10).</summary>
public sealed record ForensicReport(
    int MetadataBlobsScanned,
    int DataBlobsScanned,
    int RecordsIndexed,
    bool TargetSatisfied,
    IReadOnlyList<DamageFinding> Findings)
{
    /// <summary>
    /// Whether the repository holds what the target names: the snapshot, and
    /// the path within it. A target that is not there needs nothing, and is
    /// not satisfied for that.
    /// </summary>
    public bool TargetFound { get; init; } = true;

    /// <summary>
    /// How many findings the rebuild met and recorded in the catalogue.
    /// <see cref="Findings"/> holds the first of them, up to
    /// <see cref="ForensicRebuilder.FindingsHeld"/>.
    /// </summary>
    public long FindingsRecorded
    {
        get => _findingsRecorded ?? Findings.Count;
        init => _findingsRecorded = value;
    }

    private readonly long? _findingsRecorded;

    /// <summary>
    /// Whether this rebuild resumed one cut short in the same catalogue for
    /// the same target, from its last checkpoint (ADR-0209). Its counts are
    /// the whole rebuild's; <see cref="Findings"/> holds those this run met.
    /// </summary>
    public bool Resumed { get; init; }
}

/// <summary>
/// Rebuilds the index-free way (specification 07 §10; E2/E3; FR-MAN-009,
/// FR-MAN-010, FR-MAN-014; NFR-PERF-015): every recovery footer is
/// self-contained, snapshots enumerate from a bounded prefix, and the scan
/// is <b>targeted</b> — metadata blobs first (the small class, and where the
/// graph lives), then data blobs only until the target's dependency set is
/// located. Rebuild reports and never repairs: the scan issues no put and no
/// delete, and conflicting mappings are retained as findings.
/// </summary>
public sealed class ForensicRebuilder : IDisposable
{
    private readonly IObjectStore _store;
    private readonly RepositoryId _repositoryId;
    private readonly RepositoryWriteCredential _credential;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly StoreBlobKeyDeriver _storeKeyDeriver;

    // The target walk reads one metadata record at a time, and every read
    // needs the containing blob's record table to find the record's offset.
    // Opening a reader per record re-issues three range reads and re-decrypts
    // and re-decodes a table that can hold 65 536 entries — so a walk over a
    // blob's R records cost 4R range reads and O(R^2) table scanning, against
    // NFR-PERF-012's rate and NFR-PERF-015's time to first restored file.
    //
    // One blob is cached rather than many, because a footer's table can reach
    // 16 MiB and NFR-PERF-001 bounds memory by configured limits and not by
    // repository size. One is enough: manifests written together land in the
    // same blob and the walk descends the tree in the order it was written,
    // so consecutive reads hit the same blob nearly always. The index beside
    // it turns the table lookup from a scan into a probe.
    private BlobId? _cachedBlobId;
    private BlobReader? _cachedReader;
    private Dictionary<ObjectId, RecordTableEntry>? _cachedTable;

    // The run of the cached blob the walk read last, which the manifests of
    // a folder's next files are read from while it covers them (ADR-0210).
    // One is held, and it is released before the next is read.
    private BlobRun? _heldRun;

    // How many of a piece's next files a run looks at to see whose manifests
    // it can reach, so that a piece whose files lie in other blobs costs a
    // run's planning no more than this.
    private const int ManifestRunLookahead = 4_096;

    private readonly int _footersInFlight = 8;
    private readonly int _findingsHeld = 1_000;
    private readonly int _footersPerCheckpoint = 64;
    private readonly long _pageCacheBytes = 32 * 1024 * 1024;

    /// <summary>
    /// How many blobs' footers the scan reads at once (architecture 02 §8.2:
    /// parallel and bounded). Each is a round trip or more to the store, and
    /// each holds its record table until it is applied, which can be 16 MiB,
    /// so the bound is what keeps the scan's memory to a configured limit
    /// (NFR-PERF-001). Footers are applied one at a time in the order the
    /// store lists them, whatever this is.
    /// </summary>
    public int FootersInFlight
    {
        get => _footersInFlight;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _footersInFlight = value;
        }
    }

    /// <summary>
    /// How many findings the report holds, the first the rebuild meets. Every
    /// finding is recorded in the catalogue as it is met and the report counts
    /// them all, so a repository damaged throughout costs a rebuild no more
    /// memory than this many (NFR-PERF-001).
    /// </summary>
    public int FindingsHeld
    {
        get => _findingsHeld;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _findingsHeld = value;
        }
    }

    /// <summary>
    /// How many footers the scan applies between checkpoints, at each of
    /// which what it applied is made durable in the catalogue and how far it
    /// has got in its own file (ADR-0209). A rebuild cut short resumes from
    /// the last, so it applies again at most this many.
    /// </summary>
    public int FootersPerCheckpoint
    {
        get => _footersPerCheckpoint;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _footersPerCheckpoint = value;
        }
    }

    /// <summary>
    /// How many rows the scan writes to its own file between commits, so
    /// that a transaction there stays bounded. A test sets it low to see
    /// what a scan cut short between checkpoints had committed.
    /// </summary>
    internal int ScanWritesPerCommit { get; init; } = 262_144;

    /// <summary>What the last rebuild's scan cached, read from its connection as it began.</summary>
    internal long? ScanPageCacheBytes { get; private set; }

    /// <summary>
    /// How much of its file each of the rebuild's two SQLite connections, the
    /// catalogue's and the scan's, may cache while the rebuild runs
    /// (ADR-0213). A rebuild inserts at random places in tables that grow
    /// with the repository, and a page the cache holds is one it need not
    /// read again; the bound is what keeps that memory to a configured limit
    /// (NFR-PERF-001). The catalogue caches what it did before once the
    /// rebuild ends. Nothing leaves each connection's own.
    /// </summary>
    public long PageCacheBytes
    {
        get => _pageCacheBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _pageCacheBytes = value;
        }
    }

    /// <summary>
    /// The most one run of a folder's file manifests reads, and so the most
    /// the walk holds of them at once (ADR-0210, NFR-PERF-001). A manifest
    /// larger than this is read alone, and at nothing every record is: a
    /// test that cuts a walk at one of its reads needs a read a record.
    /// </summary>
    internal int ManifestRunBytes { get; init; } = 1024 * 1024;

    /// <summary>Creates a rebuilder over the write credential — footers and keys are all a scan needs (FR-MAN-007).</summary>
    public ForensicRebuilder(IObjectStore store, RepositoryId repositoryId, RepositoryWriteCredential credential)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);

        _store = store;
        _repositoryId = repositoryId;
        _credential = credential;
        _objectIdDeriver = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
        _storeKeyDeriver = new StoreBlobKeyDeriver(credential.KeyIdKey.ToArray());
    }

    // The reader asks for a blob's STRUCTURE class, which is the metadata
    // plane for every blob — a sealed data blob's footer derives from the
    // metadata key too (ADR-0042 §2). There is no data key to hand out.
    private byte[] DeriveClassKey(BlobClass blobClass, KeyGeneration generation) =>
        blobClass == BlobClass.Metadata
            ? _credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException("A repository holds no data class key (specification 03 §9.2).");

    /// <summary>Runs the scan into <paramref name="target"/>.</summary>
    public async ValueTask<ForensicReport> RebuildAsync(
        Catalogue target,
        ForensicTarget scope,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(target);
        ThrowHelper.ThrowIfNull(scope);

        // Where each metadata record is, what the walk needs and the scan has
        // not yet found, and how far the scan has got are this rebuild's own:
        // the catalogue it runs into may locate objects in blobs the store
        // has since lost. They are kept in a file beside the catalogue rather
        // than in memory, because at scale M they are tens of millions of
        // objects (NFR-PERF-001), and so that a rebuild cut short resumes
        // from its last checkpoint (ADR-0209).
        using var cached = _pageCacheBytes > 0 ? target.CachePages(_pageCacheBytes) : null;
        using var scan = ForensicScan.Begin(target, ScopeOf(scope), _footersPerCheckpoint, ScanWritesPerCommit, _pageCacheBytes);
        ScanPageCacheBytes = scan.PageCacheBytes;
        var counted = scan.Counted;
        var findings = new HeldFindings(_findingsHeld, counted.FindingsMet);

        // Phase 1: metadata blobs — the bounded class carrying the whole
        // graph. Always scanned in full; it is small by construction.
        if (scan.At == ForensicScan.Stage.MetadataFooters)
        {
            await foreach (var footer in OpenFootersAsync(ObjectPrefix.Parse("blobs/meta/"), scan.ResumeAfter, cancellationToken).ConfigureAwait(false))
            {
                var records = Apply(target, footer, findings, (blobId, table) => scan.NoteFound(blobId, table.Select(record => record.ObjectId)));
                counted = counted with
                {
                    MetadataBlobs = counted.MetadataBlobs + 1,
                    RecordsIndexed = counted.RecordsIndexed + records,
                    FindingsMet = findings.Recorded,
                };
                scan.FooterApplied(footer.Entry.ResumeToken, counted);
            }
        }

        // Resolve the target's needed object identifiers from the graph. A
        // walk cut short resumes at the folders it had not committed.
        bool found;
        long needed;
        if (scan.At == ForensicScan.Stage.DataFooters)
        {
            found = scan.TargetFound;
            needed = scan.Needed();
        }
        else
        {
            scan.BeginWalk(counted);
            findings.SettleAll();
            found = await ResolveTargetAsync(target, scan, scope, findings, cancellationToken).ConfigureAwait(false);
            needed = scan.BeginDataFooters(found, counted with { FindingsMet = findings.Recorded });
            counted = scan.Counted;
        }

        // Phase 2: data blobs — ordered scanning that stops the moment the
        // target's dependency set is located (07 §10's targeting rule;
        // restore becomes possible without waiting for the full repository).
        // Each footer strikes only its own records from what is needed, so
        // what a footer costs does not grow with what the scan has found.
        if (scope is ForensicTarget.Everything || needed > 0)
        {
            await foreach (var footer in OpenFootersAsync(ObjectPrefix.Parse("blobs/data/"), scan.ResumeAfter, cancellationToken).ConfigureAwait(false))
            {
                var records = Apply(target, footer, findings, (_, table) =>
                {
                    if (needed > 0)
                    {
                        needed -= scan.StrikeNeeded(table.Select(record => record.ObjectId));
                    }
                });
                counted = counted with
                {
                    DataBlobs = counted.DataBlobs + 1,
                    RecordsIndexed = counted.RecordsIndexed + records,
                    FindingsMet = findings.Recorded,
                };
                scan.FooterApplied(footer.Entry.ResumeToken, counted);

                if (scope is not ForensicTarget.Everything && needed == 0)
                {
                    break;
                }
            }
        }

        // Anything still needed after the scan is genuinely missing (01 §5:
        // a missing referenced object is a damage finding, never an inferred
        // invalid reference). A rebuild cut short while it reported them
        // reports them all again, and the catalogue holds each once.
        foreach (var missing in scan.EachNeeded())
        {
            var finding = new DamageFinding(
                DamageKind.MissingBlob,
                $"Object {missing} is referenced by the target but no scanned blob carries it (specification 01 §5).");
            findings.Add(finding);
            target.RecordFinding(finding, missing);
        }

        target.SetSource("forensic-rebuild");
        scan.Complete();

        return new ForensicReport(
            checked((int)counted.MetadataBlobs), checked((int)counted.DataBlobs), checked((int)counted.RecordsIndexed), found && needed == 0, findings.Held)
        {
            TargetFound = found,
            FindingsRecorded = findings.Recorded,
            Resumed = scan.Resumed,
        };
    }

    /// <summary>
    /// What a scan is for, as its file records it, so that only a rebuild for
    /// the same target resumes it.
    /// </summary>
    private static string ScopeOf(ForensicTarget scope) => scope switch
    {
        ForensicTarget.Everything => "everything",
        ForensicTarget.Snapshot snapshot => "snapshot " + Convert.ToHexStringLower(snapshot.SnapshotId.Span),
        ForensicTarget.SnapshotPath path => "path " + Convert.ToHexStringLower(path.SnapshotId.Span) + " " + path.Path,
        ForensicTarget.Objects objects => "objects " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            [.. objects.Ids.Select(id => id.ToArray()).Order(Comparer<byte[]>.Create((x, y) => x.AsSpan().SequenceCompareTo(y))).SelectMany(id => id)])),
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    /// <summary>The first findings a rebuild meets, up to a bound, and how many it met.</summary>
    private sealed class HeldFindings(int bound, long alreadyMet)
    {
        private readonly List<DamageFinding> _held = [];

        public IReadOnlyList<DamageFinding> Held => _held;

        public long Recorded { get; private set; } = alreadyMet;

        /// <summary>
        /// How many of <see cref="Recorded"/> a resumed walk would not meet
        /// again: those met before the walk, and those met in a tree it has
        /// walked whole.
        /// </summary>
        public long Settled { get; private set; } = alreadyMet;

        public void SettleAll() => Settled = Recorded;

        public void Settle(long count) => Settled += count;

        public void Add(DamageFinding finding)
        {
            Recorded++;
            if (_held.Count < bound)
            {
                _held.Add(finding);
            }
        }
    }

    /// <summary>A blob's footer as read, or why it could not be.</summary>
    private sealed record OpenedFooter(ObjectEntry Entry, BlobReader? Reader, BlobFormatException? Damage);

    /// <summary>
    /// The footers of every blob under <paramref name="prefix"/>, in the order
    /// the store lists them, with up to <see cref="FootersInFlight"/> being
    /// read at once. A consumer that stops early leaves those it had not
    /// taken read and dropped, never applied.
    /// </summary>
    private async IAsyncEnumerable<OpenedFooter> OpenFootersAsync(
        ObjectPrefix prefix, string? resumeAfter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var ahead = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new Queue<Task<OpenedFooter>>();
        try
        {
            await foreach (var entry in _store.ListAsync(prefix, new ListOptions { ResumeAfter = resumeAfter }, cancellationToken).ConfigureAwait(false))
            {
                pending.Enqueue(OpenFooterAsync(entry, ahead.Token));
                if (pending.Count == FootersInFlight)
                {
                    yield return await pending.Dequeue().ConfigureAwait(false);
                }
            }

            while (pending.Count > 0)
            {
                yield return await pending.Dequeue().ConfigureAwait(false);
            }
        }
        finally
        {
            await ahead.CancelAsync().ConfigureAwait(false);
            var dropped = pending.ToArray();
            await ((Task)Task.WhenAll(dropped)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach (var footer in dropped)
            {
                if (footer.IsCompletedSuccessfully)
                {
                    footer.Result.Reader?.Dispose();
                }
            }
        }
    }

    private async Task<OpenedFooter> OpenFooterAsync(ObjectEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            var reader = await BlobReader.OpenAsync(
                _store, entry.Key, entry.Length, _repositoryId, DeriveClassKey, _objectIdDeriver, cancellationToken)
                .ConfigureAwait(false);
            return new OpenedFooter(entry, reader, null);
        }
        catch (BlobFormatException exception)
        {
            return new OpenedFooter(entry, null, exception);
        }
    }

    /// <summary>
    /// Records one blob's footer into <paramref name="target"/>, hands its
    /// records to <paramref name="found"/>, and answers how many it holds.
    /// </summary>
    private int Apply(
        Catalogue target,
        OpenedFooter footer,
        HeldFindings findings,
        Action<BlobId, IReadOnlyList<RecordTableEntry>> found)
    {
        var (entry, reader, damage) = footer;
        if (reader is null)
        {
            // A damaged container is a finding, scoped to the blob — the
            // scan continues; corruption is local (04 §7).
            var finding = new DamageFinding(DamageKind.CorruptRecord, $"Blob object '{entry.Key}': {damage!.Message}");
            findings.Add(finding);
            target.RecordFinding(finding);
            return 0;
        }

        using (reader)
        {
            target.RecordBlob(
                reader.Envelope.BlobId,
                _storeKeyDeriver.Derive(reader.Envelope.BlobId),
                reader.Envelope.BlobClass,
                reader.Envelope.KeyGeneration,
                reader.RecordTable.Count,
                entry.Length,
                digest: default);

            // Forensic provenance: the envelope's writer and counter, and no
            // index generation — deterministic, footer-derived, and below any
            // entry a format-4 writer published (07 §10 reports; precedence
            // still decides).
            //
            // One delta for the whole blob, not one per record. The
            // catalogue's delta ledger is UNIQUE (writer_id, sequence) and
            // every record of a blob shares the blob's counter, so a delta
            // per record would be taken for a re-application of the first
            // and every record after it would be dropped — a rebuild that
            // reported a complete index holding one record per blob.
            target.ApplyDelta(
                DeltaId.FromBytes(System.Security.Cryptography.SHA256.HashData(
                    reader.Envelope.BlobId.ToArray()).AsSpan(0, 16)),
                new IndexDelta
                {
                    WriterId = reader.Envelope.WriterId,
                    Sequence = reader.Envelope.BlobCounter,
                    Generation = reader.Envelope.KeyGeneration.Value,
                    Entries =
                    [
                        .. reader.RecordTable.Select(record => new IndexEntry(
                            record.ObjectId,
                            reader.Envelope.BlobId,
                            record.PhysicalOffset,
                            record.StoredLength,
                            record.CompressionProfileValue,
                            record.EncryptionProfileValue,
                            IndexEntryType.Insertion)),
                    ],
                });

            found(reader.Envelope.BlobId, reader.RecordTable);
            return reader.RecordTable.Count;
        }
    }

    /// <summary>
    /// Resolves the object identifiers the target needs, walking snapshots →
    /// trees → file versions → segments through the metadata records the scan
    /// found.
    /// </summary>
    /// <returns>
    /// Whether the repository holds the snapshot and the path the target
    /// names. The identifiers are noted in <paramref name="catalogue"/>.
    /// </returns>
    private async ValueTask<bool> ResolveTargetAsync(
        Catalogue catalogue,
        ForensicScan scan,
        ForensicTarget scope,
        HeldFindings findings,
        CancellationToken cancellationToken)
    {
        if (scope is ForensicTarget.Objects objects)
        {
            scan.NoteNeeded(objects.Ids);
            return true;
        }

        ReadOnlyMemory<byte>? wanted = null;
        PathTarget? confined = null;
        if (scope is ForensicTarget.Snapshot snapshot)
        {
            wanted = snapshot.SnapshotId;
        }
        else if (scope is ForensicTarget.SnapshotPath target)
        {
            wanted = target.SnapshotId;
            confined = new PathTarget(target.Path);
        }

        var matched = false;

        await foreach (var entry in _store.ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            byte[] bytes;
            using (var read = await _store.OpenReadAsync(entry.Key, range: null, cancellationToken).ConfigureAwait(false))
            {
                if (read.Outcome != OpenReadOutcome.Found)
                {
                    continue;
                }

                using var memory = new MemoryStream();
                await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
                bytes = memory.ToArray();
            }

            DecodedSnapshot decoded;
            try
            {
                var record = StandaloneRecordFraming.Parse(bytes);
                var metadataKey = _credential.DeriveMetadataKey(record.KeyGeneration);
                try
                {
                    if (!StandaloneRecordCipher.TryOpen(record, _repositoryId, metadataKey, out var plaintext))
                    {
                        var finding = new DamageFinding(
                            DamageKind.CorruptRecord, $"Snapshot object '{entry.Key}' failed authentication.");
                        findings.Add(finding);
                        catalogue.RecordFinding(finding);
                        continue;
                    }

                    decoded = SnapshotManifestCodec.Decode(plaintext);
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(metadataKey);
                }
            }
            catch (FormatException exception)
            {
                var finding = new DamageFinding(
                    DamageKind.CorruptRecord, $"Snapshot object '{entry.Key}': {exception.Message}");
                findings.Add(finding);
                catalogue.RecordFinding(finding);
                continue;
            }

            if (wanted is { } id && !decoded.Manifest.SnapshotId.Span.SequenceEqual(id.Span))
            {
                continue;
            }

            matched = true;

            // Project the snapshot row — with the signature's verdict — so
            // the rebuilt catalogue answers `snapshots` (schema v2).
            int signatureState;
            using (var signer = RepositorySigner.Create(
                _credential, new KeyGeneration((uint)decoded.Manifest.PublicationGeneration)))
            {
                signatureState = signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span) ? 1 : 2;
            }

            var snapshotObjectId = _objectIdDeriver.Derive(ObjectType.SnapshotManifest, ContentHasher.Hash(
                SnapshotManifestCodec.Encode(decoded.Manifest, decoded.Signature.Span)));
            catalogue.RecordSnapshot(
                decoded.Manifest.SnapshotId.Span,
                decoded.Manifest.DeviceId.Span,
                decoded.Manifest.BackupSetId.Span,
                snapshotObjectId,
                decoded.Manifest.RootTree,
                decoded.Manifest.PublicationGeneration,
                decoded.Manifest.CaptureStatus,
                signatureState,
                decoded.Manifest.CaptureCompletedAt,
                decoded.Manifest.ConsistencyMethod,
                decoded.Manifest.ObservedClockSkewMs);

            // What the snapshot is made of besides its files, as the capture
            // records it, so damage to one of its own records can be traced
            // to it from a catalogue rebuilt from blobs alone (FR-VER-005).
            List<ObjectId> structure = [snapshotObjectId, decoded.Manifest.PolicyManifest];
            if (decoded.Manifest.ErrorManifest is { } errors)
            {
                structure.Add(errors);
            }

            // Walk root tree → subdirectories → file versions → segments
            // through the metadata records the scan found, projecting the
            // paths. Each folder, and the access time it states, goes in after
            // the row and the folders that reach it (ADR-0151, ADR-0153).
            // Each version the walk reads is a row and its contents; in one
            // batch they commit every few thousand versions, not twice each.
            using (catalogue.Batch(committed: () => scan.WalkCommitted(findings.Settled)))
            {
                await WalkTreeAsync(decoded.Manifest.RootTree, prefix: string.Empty, findings, catalogue, scan, confined, cancellationToken)
                    .ConfigureAwait(false);
            }

            catalogue.RecordSnapshotStructure(decoded.Manifest.SnapshotId.Span, structure);
        }

        return wanted is null || (matched && (confined is null || confined.Reached));
    }

    /// <summary>
    /// The path a walk is confined to, and whether the walk reached it. The
    /// folders leading to it are read, and everything at or beneath it.
    /// </summary>
    private sealed class PathTarget(string path)
    {
        private readonly string _path = path.Trim('/');

        public bool Reached { get; set; }

        /// <summary>Whether <paramref name="entry"/> is the target or lies beneath it.</summary>
        public bool Holds(string entry) =>
            _path.Length == 0
            || string.Equals(entry, _path, StringComparison.Ordinal)
            || entry.StartsWith(_path + "/", StringComparison.Ordinal);

        /// <summary>Whether <paramref name="folder"/> is a folder on the way to the target.</summary>
        public bool Leads(string folder) => _path.StartsWith(folder + "/", StringComparison.Ordinal);

        /// <summary>Notes the walk reaching <paramref name="entry"/>, if it is the target.</summary>
        public void Note(string entry)
        {
            if (string.Equals(entry, _path, StringComparison.Ordinal))
            {
                Reached = true;
            }
        }

        /// <summary>Whether the target is the root, which every walk reaches.</summary>
        public bool IsRoot => _path.Length == 0;
    }

    /// <summary>
    /// Walks the folder whose head tree is <paramref name="treeId"/>: reads its
    /// whole chain, records the folder, and then reads what it holds,
    /// descending into each subfolder.
    /// </summary>
    private async ValueTask WalkTreeAsync(
        ObjectId treeId,
        string prefix,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        PathTarget? target,
        CancellationToken cancellationToken)
    {
        if (target is { IsRoot: true })
        {
            target.Reached = true;
        }

        // A tree is named by its content, so one this rebuild has walked
        // whole holds nothing a second walk would find: its folder, its
        // versions and what they need are recorded, and so is any damage the
        // first walk met. A walk confined to a path reads only part of a
        // tree, so it neither skips one nor counts as having walked it.
        if (target is null && scan.IsWalked(treeId))
        {
            return;
        }

        // Noted as walked once everything beneath it is recorded, and so
        // committed with it, a tree a walk cut short had noted is one the
        // catalogue holds whole, and the findings met in it are not met
        // again (ADR-0209 Amendment 1).
        var metAtEntry = findings.Recorded;
        var settledAtEntry = findings.Settled;
        void Walked()
        {
            if (target is null)
            {
                scan.MarkWalked(treeId);
                findings.Settle(findings.Recorded - metAtEntry - (findings.Settled - settledAtEntry));
            }
        }

        // A sharded folder's entries span its chain, and all are its head's.
        // Each piece is recorded, and what it names walked, before the next
        // is read, so the walk holds a piece for each folder on its way down
        // and not a folder's whole chain (ADR-0207 Amendment 4). Each is
        // recorded before anything beneath it, so each folder the catalogue
        // holds is reached from the snapshot's row through folders it holds.
        ObjectId? next = treeId;
        var head = true;
        while (next is { } current)
        {
            if (!head)
            {
                // Named before it is read, so a continuation that will not
                // read is still traced to the snapshots holding its head
                // (ADR-0204).
                catalogue.RecordTreeContinuations([(treeId, current)]);
            }

            var plaintext = await ReadMetadataRecordAsync(current, scan, following: null, cancellationToken).ConfigureAwait(false);
            if (plaintext is null)
            {
                var finding = new DamageFinding(
                    DamageKind.MissingIndexObject, $"The tree manifest {current} is not present in any metadata blob.");
                findings.Add(finding);
                catalogue.RecordFinding(finding, current);
                break;
            }

            var piece = TreeManifestCodec.Decode(plaintext);
            if (piece.Metadata?.AccessedAt is { } accessedAt)
            {
                catalogue.RecordDirectoryAccessTimes([(current, accessedAt)]);
            }

            catalogue.RecordFolderPiece(treeId, piece.Entries.Select(entry =>
                new CatalogueFolderEntry(System.Text.Encoding.UTF8.GetString(entry.Name.Span), entry.EntryKind, entry.ObjectId)));
            head = false;
            next = piece.Continuation;
            await WalkEntriesAsync(piece, prefix, findings, catalogue, scan, target, cancellationToken).ConfigureAwait(false);
        }

        Walked();
    }

    /// <summary>
    /// Walks what one piece of a folder's chain names: descends into each
    /// subfolder and records each file version.
    /// </summary>
    private async ValueTask WalkEntriesAsync(
        TreeManifest piece,
        string prefix,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        PathTarget? target,
        CancellationToken cancellationToken)
    {
        // The files of this piece whose manifests the walk reads, in the
        // order it reads them, so that reading one can read those after it
        // that lie beside it in the same blob (ADR-0210).
        List<ObjectId> files = [];
        foreach (var entry in piece.Entries)
        {
            if (entry.EntryKind != EntryKind.DirectoryPlaceholder &&
                (target is null || target.Holds(PathOf(prefix, entry))))
            {
                files.Add(entry.ObjectId);
            }
        }

        var next = 0;
        foreach (var entry in piece.Entries)
        {
            var path = PathOf(prefix, entry);

            // Confined to a path, the walk records this folder whole, a piece
            // at a time, and reads only what is on the way to the path or
            // beneath it.
            target?.Note(path);
            var directory = entry.EntryKind == EntryKind.DirectoryPlaceholder;
            if (target is not null && !target.Holds(path) && !(directory && target.Leads(path)))
            {
                continue;
            }

            // A subdirectory entry names its child tree manifest
            // (ADR-0026 §Decision 6) — the walk descends it.
            if (directory)
            {
                await WalkTreeAsync(entry.ObjectId, path, findings, catalogue, scan, target, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            next++;
            var manifestBytes = await ReadMetadataRecordAsync(
                entry.ObjectId, scan, new Following(files, next), cancellationToken).ConfigureAwait(false);
            if (manifestBytes is null)
            {
                var finding = new DamageFinding(
                    DamageKind.MissingIndexObject, $"File version {entry.ObjectId} is not present in any metadata blob.");
                findings.Add(finding);
                catalogue.RecordFinding(finding, entry.ObjectId);
                continue;
            }

            var manifest = FileVersionManifestCodec.Decode(manifestBytes);
            catalogue.RecordFileVersion(
                entry.ObjectId,
                manifest.LogicalLength,
                manifest.Metadata.ModifiedAt,
                hasAlternateStreams: manifest.Metadata.AlternateStreams.Count > 0,
                metadataDigest: FileVersionManifestCodec.MetadataDigest(manifest.Metadata, MetadataRules.FileFlagsOf(manifest.CaptureDiagnostics)));
            catalogue.RecordVersionContents(entry.ObjectId, manifest.ContentObjects());

            scan.NoteNeeded(manifest.SegmentReferences.Select(reference => reference.ObjectId)
                .Concat(manifest.Metadata.AlternateStreams.Select(stream => stream.ObjectId)));

            await WalkRunsAsync(entry.ObjectId, manifest, findings, catalogue, scan, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads a large file's runs, which are metadata as its manifest is, and
    /// needs every segment they name as it needs the manifest's own (ADR-0202).
    /// A run that will not read, or does not follow the one before it, is a
    /// finding against it.
    /// </summary>
    private async ValueTask WalkRunsAsync(
        ObjectId versionId,
        FileVersionManifest manifest,
        HeldFindings findings,
        Catalogue catalogue,
        ForensicScan scan,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var run in ReferenceRunReader.ReadAsync(
                manifest, (runId, token) => ReadRunAsync(runId, scan, token), cancellationToken).ConfigureAwait(false))
            {
                catalogue.RecordVersionContents(versionId, run.SegmentReferences.Select(reference => reference.ObjectId));
                scan.NoteNeeded(run.SegmentReferences.Select(reference => reference.ObjectId));
            }
        }
        catch (ReferenceRunMissingException lost)
        {
            var finding = new DamageFinding(DamageKind.MissingIndexObject, $"File version {versionId}: {lost.Message}");
            findings.Add(finding);
            catalogue.RecordFinding(finding, lost.RunId);
        }
        catch (ManifestValidationException damaged)
        {
            var finding = new DamageFinding(DamageKind.CorruptRecord, $"File version {versionId}: {damaged.Message}");
            findings.Add(finding);
            catalogue.RecordFinding(finding, versionId);
        }
    }

    private async ValueTask<ReadOnlyMemory<byte>?> ReadRunAsync(
        ObjectId runId, ForensicScan scan, CancellationToken cancellationToken) =>
        await ReadMetadataRecordAsync(runId, scan, following: null, cancellationToken).ConfigureAwait(false) is { } plaintext
            ? new ReadOnlyMemory<byte>(plaintext)
            : default(ReadOnlyMemory<byte>?);

    private static string PathOf(string prefix, TreeEntry entry)
    {
        var name = System.Text.Encoding.UTF8.GetString(entry.Name.Span);
        return prefix.Length == 0 ? name : prefix + "/" + name;
    }

    /// <summary>The files after the one being read whose manifests the walk reads next.</summary>
    private readonly record struct Following(List<ObjectId> Files, int From);

    /// <summary>
    /// Reads the metadata record <paramref name="objectId"/> from the blob the
    /// scan found it in. Given the files the walk reads next, a record the
    /// held run does not cover is read in a run with theirs (ADR-0210).
    /// </summary>
    private async ValueTask<byte[]?> ReadMetadataRecordAsync(
        ObjectId objectId,
        ForensicScan scan,
        Following? following,
        CancellationToken cancellationToken)
    {
        if (scan.FoundIn(objectId) is not { } blobId)
        {
            return null;
        }

        if (!await EnsureCachedAsync(blobId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (!_cachedTable!.TryGetValue(objectId, out var entry))
        {
            return null;
        }

        if (following is { } next)
        {
            await HoldRunAsync(entry, next, cancellationToken).ConfigureAwait(false);
        }

        // From the held run when it covers the record, from a read of its own
        // when not; checked the same either way.
        var read = await _cachedReader!.ReadRecordAsync(entry, _heldRun, cancellationToken).ConfigureAwait(false);
        return read.Outcome == RecordReadOutcome.Ok ? read.Plaintext : null;
    }

    /// <summary>
    /// Holds a run of the cached blob that covers <paramref name="entry"/>,
    /// reading one unless the held run does: from the record to the end of
    /// the furthest of the next files' manifests in this blob that ends
    /// within <see cref="ManifestRunBytes"/> of it.
    /// </summary>
    private async ValueTask HoldRunAsync(RecordTableEntry entry, Following following, CancellationToken cancellationToken)
    {
        var reader = _cachedReader!;
        var start = (long)entry.PhysicalOffset;
        var end = start + reader.RecordLength(entry);
        if (_heldRun is { } held && held.TrySlice(start, end - start, out _))
        {
            return;
        }

        var last = Math.Min(following.Files.Count, following.From + ManifestRunLookahead);
        for (var index = following.From; index < last; index++)
        {
            if (_cachedTable!.TryGetValue(following.Files[index], out var next) &&
                (long)next.PhysicalOffset > start &&
                (long)next.PhysicalOffset + reader.RecordLength(next) - start <= ManifestRunBytes)
            {
                end = Math.Max(end, (long)next.PhysicalOffset + reader.RecordLength(next));
            }
        }

        _heldRun = null;
        try
        {
            _heldRun = new BlobRun(
                start, await BlobReader.ReadRangeAsync(_store, reader.StoreKey, start, end - start, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            // A run that will not read leaves the record to be read alone,
            // which says what is wrong with it, if anything is.
        }
    }

    /// <summary>
    /// Makes <paramref name="blobId"/> the cached blob, answering false when
    /// it cannot be opened. A blob that fails to open is not a finding here:
    /// the scan has already opened every blob it listed and recorded whatever
    /// damage it found, so a failure at this point means the object went away
    /// under us and the record is simply unreachable.
    /// </summary>
    private async ValueTask<bool> EnsureCachedAsync(BlobId blobId, CancellationToken cancellationToken)
    {
        if (_cachedBlobId is { } cached && cached.Equals(blobId))
        {
            return true;
        }

        ReleaseCached();

        var storeKey = BlobStoreKeys.ForBlob(BlobClass.Metadata, _storeKeyDeriver.Derive(blobId));

        var metadata = await _store.GetMetadataAsync(storeKey, cancellationToken).ConfigureAwait(false);
        if (!metadata.Found)
        {
            return false;
        }

        // A blob reached here was opened by the scan already, so a format
        // failure now is not the local corruption ScanBlobAsync records as a
        // finding — it is the object changing underneath a read-only pass.
        // It propagates, as it did before this blob was held across records.
        var reader = await BlobReader.OpenAsync(
            _store, storeKey, metadata.Metadata!.Length, _repositoryId, DeriveClassKey, _objectIdDeriver,
            cancellationToken)
            .ConfigureAwait(false);

        var table = new Dictionary<ObjectId, RecordTableEntry>(reader.RecordTable.Count);
        foreach (var record in reader.RecordTable)
        {
            table.TryAdd(record.ObjectId, record);
        }

        _cachedBlobId = blobId;
        _cachedReader = reader;
        _cachedTable = table;
        return true;
    }

    private void ReleaseCached()
    {
        _cachedReader?.Dispose();
        _cachedBlobId = null;
        _heldRun = null;
        _cachedReader = null;
        _cachedTable = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ReleaseCached();
        _objectIdDeriver.Dispose();
        _storeKeyDeriver.Dispose();
    }
}
