using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Index;
using System.Diagnostics;
using System.Text;
using FallbackPlan.Domain.Diagnostics;
using FallbackPlan.Repository.Catalogue.Resources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository.Catalogue;

/// <summary>One snapshot as the catalogue projects it (schema v2).</summary>
public sealed record CatalogueSnapshot(
    ReadOnlyMemory<byte> SnapshotId,
    ReadOnlyMemory<byte> DeviceId,
    ReadOnlyMemory<byte> BackupSetId,
    ObjectId ObjectId,
    ObjectId RootTree,
    ulong PublicationGeneration,
    byte CaptureStatus,
    int SignatureState,
    ulong CapturedAt,
    byte ConsistencyMethod = 1,
    long? ObservedClockSkewMs = null);

/// <summary>
/// One path within a snapshot (schema v17 <c>folder_entries</c>), joined with
/// the file-version columns the NFR-PERF-003 short-circuit compares. The
/// identity columns are scan-time local facts — never durable in the
/// repository — so they are null in a rebuilt catalogue, and a null
/// identity disables the short-circuit rather than weakening it.
/// </summary>
public sealed record CatalogueTreeEntry(
    string Path,
    EntryKind EntryKind,
    ObjectId ObjectId,
    ulong? LogicalLength,
    ulong? ModifiedAt,
    ulong? IdentityDevice,
    ulong? IdentityFileId,
    bool HasAlternateStreams = false,
    ReadOnlyMemory<byte>? MetadataDigest = null);

/// <summary>
/// One entry a folder's tree holds (schema v17 <c>folder_entries</c>;
/// ADR-0151): its name in the folder, its kind, and the object it names,
/// which for a folder is the folder's head tree.
/// </summary>
public readonly record struct CatalogueFolderEntry(string Name, EntryKind Kind, ObjectId ObjectId);

/// <summary>
/// A folder's head tree within one snapshot (schema v11), with the access time
/// that tree states, or <see langword="null"/> when it states none.
/// </summary>
public sealed record CatalogueDirectoryVersion(ObjectId TreeId, ulong? AccessedAt);

/// <summary>
/// A folder a snapshot holds, read whole (ADR-0186): its head tree, what
/// every folder at and below it holds, the access times those trees state,
/// and the continuations of each of those folders written as a chain, under
/// its head (ADR-0186 Amendment 1).
/// </summary>
public sealed record CatalogueSubtree(
    ObjectId TreeId,
    IReadOnlyList<(ObjectId TreeId, IReadOnlyList<CatalogueFolderEntry> Entries)> Folders,
    IReadOnlyList<(ObjectId TreeId, ulong AccessedAt)> AccessTimes,
    IReadOnlyList<(ObjectId Head, ObjectId Continuation)> Continuations);

/// <summary>
/// Where <see cref="Catalogue.ReadSubtreeInto"/> puts a folder a snapshot
/// holds as it reads it, a folder at a time, so the reader holds none of it
/// (ADR-0201 Amendment 8).
/// </summary>
public interface ICatalogueSubtreeSink
{
    /// <summary>The next folder at or below, and the access time its tree states; its entries follow.</summary>
    void Folder(ObjectId treeId, ulong? accessedAt);

    /// <summary>The next entry of the folder last given.</summary>
    void Entry(CatalogueFolderEntry entry);

    /// <summary>
    /// A continuation of a folder at or below whose tree was written as a
    /// chain, under its head tree; given once every folder has been
    /// (ADR-0186 Amendment 1).
    /// </summary>
    void Continuation(ObjectId head, ObjectId continuation);
}

/// <summary>
/// What the reuse decision needs to know about an object the index already
/// locates ([ADR-0006](../../docs/adr/0006-object-identifiers-and-dedup-trust-domains.md)):
/// who wrote the winning entry, and whether this device has already confirmed
/// its content.
/// </summary>
public sealed record ReuseCandidate(WriterId WriterId, bool Verified);

/// <summary>A resolved physical location: everything a targeted read needs to open one blob and one record.</summary>
/// <remarks>
/// <see cref="StoreBlobKey"/> comes from the blob row rather than the location
/// row and is null when no blob row exists — an index delta names locations
/// whether or not this catalogue has seen the blob that holds them, which is
/// the ordinary state of a rebuilt catalogue. A reader that needs to address
/// the blob derives its store key from <see cref="BlobId"/> instead.
/// <see cref="Generation"/>, <see cref="WriterId"/> and <see cref="Sequence"/>
/// are the winning entry's rank (07 §3): its generation is its delta's index
/// generation, or zero for a delta that predates format 4. A delta a
/// checkpoint carries ranks as it would read from its own key.
/// <see cref="BlobKeyGeneration"/> is the key generation recorded for the
/// blob by the backup that sealed it or a forensic rebuild that read its
/// footer, from the same row and null on the same terms: no row, or a
/// placeholder row, whose zero nobody recorded. It is a hint a read may
/// frame a record under and never a fact it rests on: a generation that
/// does not open the record sends the read to the blob's envelope
/// ([ADR-0167](../../docs/adr/0167-a-format-3-metadata-record-is-read-without-its-blobs-envelope.md)).
/// </remarks>
public sealed record ResolvedLocation(
    BlobId BlobId,
    StoreBlobKey? StoreBlobKey,
    ulong PhysicalOffset,
    uint StoredLength,
    ushort CompressionProfileValue,
    ushort EncryptionProfileValue,
    ulong Generation,
    WriterId WriterId,
    ulong Sequence,
    KeyGeneration? BlobKeyGeneration = null);

/// <summary>A blob the catalogue locates something in, and the store key recorded for it, if any.</summary>
/// <param name="BlobId">The blob.</param>
/// <param name="StoreBlobKey">The key a store holds it under, or null where none is recorded and it derives from the blob.</param>
public sealed record LocatedBlob(BlobId BlobId, StoreBlobKey? StoreBlobKey);

/// <summary>
/// What damaged blobs are needed by, as far as the catalogue can trace it
/// (FR-VER-005, specification 04 §7): the snapshots a restore of which would
/// meet the damage, and the paths in them.
/// </summary>
/// <param name="Snapshots">
/// Every snapshot that needs one of the damaged objects — for a file's
/// content or version, or for its own structure — by lowercase hex identity.
/// </param>
/// <param name="Files">Distinct paths whose version needs one of them, across those snapshots.</param>
/// <param name="FileSample">The first of those paths in ordinal order, as many as were asked for.</param>
/// <param name="Structures">Snapshots whose own records — manifest, policy, error manifest, a tree — one of them holds.</param>
/// <param name="Untraced">
/// Damaged objects, and damaged blobs, the catalogue cannot trace to anything
/// that needs them. Where any are, the damage may reach any snapshot, and a
/// caller must count every one as reached.
/// </param>
public sealed record DamageReach(
    IReadOnlySet<string> Snapshots, int Files, IReadOnlyList<string> FileSample, int Structures, int Untraced)
{
    /// <summary>Nothing damaged, and so nothing reached.</summary>
    public static DamageReach None { get; } = new(new HashSet<string>(StringComparer.Ordinal), 0, [], 0, 0);

    /// <summary>Whether every damaged object was traced, so that <see cref="Snapshots"/> is all that needs them.</summary>
    public bool Complete => Untraced == 0;
}

/// <summary>What a destination holds of one snapshot's files (ADR-0088 Amendment 1).</summary>
/// <param name="Total">The snapshot's files.</param>
/// <param name="Held">Of them, those whose content is all at the destination.</param>
/// <param name="Whole">Whether it holds the snapshot itself as well: every file, and the record naming them.</param>
public sealed record FilesDelivered(long Total, long Held, bool Whole);

/// <summary>One blob a snapshot's content is read from.</summary>
/// <param name="BlobId">The blob.</param>
/// <param name="StoreBlobKey">Its keyed store name, or null where the catalogue holds none and a reader derives it.</param>
/// <param name="Class">Which namespace the blob lives under.</param>
public sealed record ContentBlob(BlobId BlobId, StoreBlobKey? StoreBlobKey, BlobClass Class);

/// <summary>One blob a restore reads, by what names it at a store (ADR-0198 Amendment 2).</summary>
/// <param name="BlobId">The blob.</param>
/// <param name="StoreBlobKey">Its keyed store name, or null where the catalogue holds none and a reader derives it.</param>
public sealed record ClosureBlob(BlobId BlobId, StoreBlobKey? StoreBlobKey);

/// <summary>A snapshot's files as the blobs their content is read from (ADR-0088 Amendment 1).</summary>
/// <param name="Files">The snapshot's files, those with no content included.</param>
/// <param name="Blobs">Every blob any of its files' content is read from.</param>
/// <param name="FileBlobs">For each file with content, the indexes into <paramref name="Blobs"/> it needs.</param>
public sealed record SnapshotContent(long Files, IReadOnlyList<ContentBlob> Blobs, IReadOnlyList<int[]> FileBlobs);

/// <summary>
/// The local catalogue (architecture 02 §7; FR-MAN-002, FR-MAN-005;
/// NFR-PERF-004, NFR-PERF-010): a disposable SQLite cache of index and
/// manifest state. It is never authoritative — a schema or repository
/// mismatch drops and rebuilds, and nothing in it is required for
/// correctness, only for speed. The location resolver implements the exact
/// 07 §3 precedence order in SQL and is parity-tested against
/// <see cref="IndexPrecedence"/>.
/// </summary>
public sealed class Catalogue : IDisposable
{
    // The commands run for each version a capture records or a rebuild
    // walks, keyed by their text and held for the catalogue's life, so that
    // SQLite prepares each statement once rather than at every call
    // (ADR-0211).
    private readonly Dictionary<string, SqliteCommand> _held = new(StringComparer.Ordinal);

    // The statements run for each location a delta carries, each record a
    // restore reads and each segment a publish writes, bound by position and
    // prepared at their first run (ADR-0211 Amendments 2 and 3).
    private PositionalStatement? _insertLocation;
    private PositionalStatement? _queryWinners;
    private PositionalStatement? _findReuse;
    private PositionalStatement? _heldBy;
    private PositionalStatement? _recordVerified;

    /// <summary>
    /// How many commands this catalogue has made. SQLite prepares a
    /// command's statement when it first runs it, so this is how many
    /// statements it has prepared, but for a held one run again.
    /// </summary>
    internal long CommandsPrepared { get; private set; }

    /// <summary>How much of its file this catalogue's connection may cache, in bytes.</summary>
    internal long PageCacheBytes => SqlitePageCache.Bytes(_connection);

    /// <summary>
    /// Has this catalogue's connection cache up to <paramref name="bytes"/>
    /// of its file until the answer is disposed, which gives back what it
    /// cached before. A forensic rebuild asks it for the rebuild alone, so
    /// that what any other user of the catalogue holds is as it was
    /// (ADR-0213).
    /// </summary>
    internal IDisposable CachePages(long bytes)
    {
        var before = SqlitePageCache.Read(_connection);
        SqlitePageCache.Set(_connection, bytes);
        return new GiveBack(() => SqlitePageCache.Write(_connection, before));
    }

    private sealed class GiveBack(Action giveBack) : IDisposable
    {
        public void Dispose() => giveBack();
    }

    /// <summary>
    /// An entry's path, as a column of a query that joins the folder
    /// <c>d</c> a walk reached to the entry <c>t</c> its tree holds.
    /// </summary>
    private const string ChildPath = "CASE d.prefix WHEN '' THEN t.name ELSE d.prefix || '/' || t.name END";

    /// <summary>
    /// The folders snapshot <c>$snapshot</c> holds, as the common table
    /// <c>folders</c> of each folder's head tree and its path: the root tree,
    /// then each folder named by an entry of one already reached
    /// (ADR-0151). A tree's identity derives from what it holds, so no tree
    /// reaches itself.
    /// </summary>
    private static readonly string SnapshotFolders = $"""
        WITH RECURSIVE folders(tree_id, prefix) AS (
            SELECT root_tree, '' FROM snapshots WHERE snapshot_id = $snapshot
            UNION ALL
            SELECT t.object_id, {ChildPath}
            FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
            WHERE t.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
        )
        """;

    /// <summary>
    /// The folder snapshot <c>$snapshot</c> holds at the path
    /// <c>$folder</c>, as the common table <c>walk</c> of each folder's head
    /// tree and the rest of the path below it: its row with no rest left is
    /// that folder, and there is none when the snapshot holds no folder
    /// there. One statement, a key seek a name (ADR-0151).
    /// </summary>
    private static readonly string FolderAt = $"""
        WITH RECURSIVE walk(tree_id, rest) AS (
            SELECT root_tree, NULLIF($folder, '') FROM snapshots WHERE snapshot_id = $snapshot
            UNION ALL
            SELECT t.object_id, CASE instr(w.rest, '/') WHEN 0 THEN NULL ELSE substr(w.rest, instr(w.rest, '/') + 1) END
            FROM walk w CROSS JOIN folder_entries t
              ON t.tree_id = w.tree_id
             AND t.name = CASE instr(w.rest, '/') WHEN 0 THEN w.rest ELSE substr(w.rest, 1, instr(w.rest, '/') - 1) END
            WHERE w.rest IS NOT NULL AND t.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
        )
        """;

    private readonly SqliteConnection _connection;
    private readonly ILogger _log;

    /// <summary>
    /// The folder the last lookup resolved, and its tree, so the files of
    /// one folder, which a capture asks for in turn, resolve it once. A
    /// snapshot's trees never change, and this catalogue's own writes to
    /// snapshots and folders clear it.
    /// </summary>
    private (byte[] Snapshot, string Folder, ObjectId? Tree)? _lastFolder;

    /// <summary>How many file versions a batch records between commits, so that its write-ahead log stays bounded.</summary>
    internal const int VersionsPerBatchCommit = 4_096;

    private SqliteTransaction? _batch;

    private int _batchedVersions;

    private Action? _batchCommitted;

    private Catalogue(SqliteConnection connection, ILogger? logger)
    {
        _connection = connection;
        _log = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Opens (or creates) the catalogue at <paramref name="path"/> for
    /// <paramref name="repositoryId"/>. Any mismatch — schema version or
    /// repository identity — or a file SQLite cannot read deletes and
    /// recreates: it is a cache (FR-MAN-002).
    /// </summary>
    public static Catalogue Open(string path, RepositoryId repositoryId, ILogger? logger = null)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(path);

        var connection = ConnectUnlessUnreadable(path);
        var disposition = new LogLabel("reused");
        var recreated = false;

        if (connection is null || !IsCompatible(connection, repositoryId))
        {
            connection?.Dispose();
            File.Delete(path);
            connection = Connect(path);
            disposition = new LogLabel("discarded and recreated — unreadable, or schema version or repository identity did not match");
            recreated = true;
        }

        if (!HasSchema(connection))
        {
            if (!recreated)
            {
                disposition = new LogLabel("created");
            }

            using var create = connection.CreateCommand();
            create.CommandText = CatalogueSchema.Ddl;
            create.ExecuteNonQuery();

            // Created empty, and so marked: a new file holds nothing whatever
            // the repository holds, and it says so until a rebuild that read
            // everything clears it (FR-MAN-002).
            using var stamp = connection.CreateCommand();
            stamp.CommandText = """
                INSERT INTO catalogue_info (key, value) VALUES
                ('schema_version', $version),
                ('repository_id', $repository),
                ('source', 'live'),
                ('rebuild_pending', '1');
                """;
            stamp.Parameters.AddWithValue("$version", CatalogueSchema.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            stamp.Parameters.AddWithValue("$repository", Convert.ToHexStringLower(repositoryId.ToArray()));
            stamp.ExecuteNonQuery();
        }

        Log.CatalogueOpened(logger ?? NullLogger.Instance, repositoryId, disposition);

        return new Catalogue(connection, logger);
    }

    /// <summary>
    /// Whether this catalogue was created — new, or in place of one another
    /// schema or repository wrote — and has not since been rebuilt from its
    /// repository by a rebuild that read every record it needed (FR-MAN-002).
    /// </summary>
    /// <remarks>
    /// Held in the file rather than the process, so a rebuild cut short is
    /// tried again instead of being taken for one that finished. A catalogue
    /// that needs rebuilding answers as though its repository had no history,
    /// which is what a reader must not be left to believe.
    /// </remarks>
    public bool NeedsRebuild
    {
        get
        {
            using var command = CreateCommand();
            command.CommandText = "SELECT EXISTS (SELECT 1 FROM catalogue_info WHERE key = 'rebuild_pending');";
            return (long)command.ExecuteScalar()! > 0;
        }
    }

    /// <summary>Records that a rebuild read every record it needed into this catalogue.</summary>
    public void MarkRebuilt()
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM catalogue_info WHERE key = 'rebuild_pending';";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Marks how this catalogue was produced: live, checkpoint-rebuild, or
    /// forensic-rebuild. A catalogue so marked is no longer the one a
    /// forensic scan cut short in it left, so it names that scan no more,
    /// and the next forensic rebuild starts over (ADR-0209).
    /// </summary>
    public void SetSource(string source)
    {
        using var command = CreateCommand();
        command.CommandText = """
            UPDATE catalogue_info SET value = $value WHERE key = 'source';
            DELETE FROM catalogue_info WHERE key = 'forensic_scan';
            """;
        command.Parameters.AddWithValue("$value", source);
        command.ExecuteNonQuery();
    }

    /// <summary>Records one blob's physical facts, including the digest's catalogue-domain home (Q16).</summary>
    public void RecordBlob(
        BlobId blobId,
        StoreBlobKey storeBlobKey,
        BlobClass blobClass,
        KeyGeneration keyGeneration,
        int recordCount,
        long length,
        ReadOnlySpan<byte> digest)
    {
        using var command = CreateCommand();
        command.CommandText = """
            INSERT INTO blobs (blob_id, store_blob_key, blob_class, key_generation, record_count, length, digest)
            VALUES ($id, $key, $class, $generation, $records, $length, $digest)
            ON CONFLICT (blob_id) DO UPDATE SET digest = excluded.digest;
            """;
        command.Parameters.AddWithValue("$id", blobId.ToArray());
        command.Parameters.AddWithValue("$key", storeBlobKey.ToArray());
        command.Parameters.AddWithValue("$class", (int)blobClass);
        command.Parameters.AddWithValue("$generation", keyGeneration.Value);
        command.Parameters.AddWithValue("$records", recordCount);
        command.Parameters.AddWithValue("$length", length);
        command.Parameters.AddWithValue("$digest", digest.IsEmpty ? DBNull.Value : digest.ToArray());
        command.ExecuteNonQuery();
    }

    /// <summary>Marks a blob's lifecycle state (1 live, 2 tombstoned, 3 deleted) for precedence rule 3.</summary>
    /// <remarks>
    /// A blob no <see cref="RecordBlob"/> has described gets a placeholder
    /// row whose store key is its own id — the column is not null and
    /// unique, and the id is both. Readers treat that shape as "no store key
    /// recorded" and derive one (<see cref="QueryWinners"/>), so a placeholder
    /// never masquerades as a physical fact.
    /// </remarks>
    public void SetBlobState(BlobId blobId, BlobState state)
    {
        using var command = CreateCommand();
        command.CommandText = """
            INSERT INTO blobs (blob_id, store_blob_key, blob_class, key_generation, record_count, length, state)
            VALUES ($id, $id, 0, 0, 0, 0, $state)
            ON CONFLICT (blob_id) DO UPDATE SET state = excluded.state;
            """;
        command.Parameters.AddWithValue("$id", blobId.ToArray());
        command.Parameters.AddWithValue("$state", (int)state);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Applies one delta idempotently: the ledger row makes re-application a
    /// no-op, so replaying the same delta after a crash converges (07 §6).
    /// </summary>
    public void ApplyDelta(DeltaId deltaId, IndexDelta delta)
    {
        ThrowHelper.ThrowIfNull(delta);

        using var transaction = _connection.BeginTransaction();

        using (var ledger = CreateCommand())
        {
            ledger.Transaction = transaction;
            ledger.CommandText = """
                INSERT OR IGNORE INTO index_deltas
                    (delta_id, writer_id, sequence, generation, predecessor_delta_id, is_void, index_generation)
                VALUES ($id, $writer, $sequence, $generation, $predecessor, $void, $indexGeneration);
                """;
            ledger.Parameters.AddWithValue("$id", deltaId.ToArray());
            ledger.Parameters.AddWithValue("$writer", delta.WriterId.ToArray());
            ledger.Parameters.AddWithValue("$sequence", (long)delta.Sequence);
            ledger.Parameters.AddWithValue("$generation", (long)delta.Generation);
            ledger.Parameters.AddWithValue("$predecessor", delta.PredecessorDeltaId is { } p ? p.ToArray() : DBNull.Value);
            ledger.Parameters.AddWithValue("$void", delta.IsVoid ? 1 : 0);
            ledger.Parameters.AddWithValue(
                "$indexGeneration", delta.IndexGeneration is { } indexGeneration ? (long)indexGeneration : DBNull.Value);

            if (ledger.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return; // already applied
            }
        }

        // A delta's locations share its writer, and a footer's its blob, so
        // each is numbered once a delta rather than once a location
        // (ADR-0212). Numbered as a location first needs it, so a delta with
        // none numbers nothing.
        long? writerRef = null;
        Dictionary<BlobId, long> blobRefs = [];
        foreach (var entry in delta.Entries)
        {
            writerRef ??= Numbered(transaction, "location_writers", "writer_ref", "writer_id", delta.WriterId.ToArray());
            if (!blobRefs.TryGetValue(entry.BlobId, out var blobRef))
            {
                blobRef = Numbered(transaction, "location_blobs", "blob_ref", "blob_id", entry.BlobId.ToArray());
                blobRefs.Add(entry.BlobId, blobRef);
            }

            InsertLocation(entry, blobRef, writerRef.Value, delta.RankGeneration, delta.Sequence);
        }

        // The signed blob digests ride the delta (07 §2.2) so that a catalogue
        // rebuilt from the index plane alone holds them: they are what lets a
        // verifier prove a sealed blob it cannot open at a destination. A
        // delta that carries none records nothing about its blobs, and a row
        // RecordBlob already described keeps every physical fact it has.
        if (delta.CoveredBlobDigests.Count > 0 && delta.CoveredBlobDigests.Count == delta.CoveredBlobIds.Count)
        {
            for (var i = 0; i < delta.CoveredBlobIds.Count; i++)
            {
                UpsertDigest(transaction, delta.CoveredBlobIds[i], delta.CoveredBlobDigests[i]);
            }
        }

        // And the Merkle commitment beside it (07 §2.3), on the same terms:
        // a delta that carries none records nothing, and never clears a root
        // an earlier delta established.
        if (delta.CoveredBlobMerkleRoots.Count > 0
            && delta.CoveredBlobMerkleRoots.Count == delta.CoveredBlobIds.Count)
        {
            for (var i = 0; i < delta.CoveredBlobIds.Count; i++)
            {
                UpsertMerkleRoot(transaction, delta.CoveredBlobIds[i], delta.CoveredBlobMerkleRoots[i]);
            }
        }

        transaction.Commit();
    }

    /// <summary>
    /// Writes the delta ledger's row for each footer a forensic scan kept, in
    /// the order the footers were read, in one transaction; and answers, for
    /// each the ledger holds whose footer holds records, the numbers it gave
    /// the blob and the writer, numbered in that order as
    /// <see cref="ApplyDelta"/> would number them (ADR-0216). A delta the
    /// ledger holds under its own identity is held, as one written before a
    /// rebuild was cut short is. One whose writer and sequence the ledger
    /// holds under another identity is not, and locates nothing, as
    /// <see cref="ApplyDelta"/> would have it.
    /// </summary>
    internal List<WrittenDelta> WriteForensicLedger(IReadOnlyList<StagedDelta> deltas)
    {
        ThrowHelper.ThrowIfNull(deltas);
        if (_batch is not null)
        {
            throw new InvalidOperationException(Strings.Catalogue_LedgerOutsideBatch);
        }

        using var transaction = _connection.BeginTransaction();
        var ledger = Held(
            """
            INSERT OR IGNORE INTO index_deltas
                (delta_id, writer_id, sequence, generation, predecessor_delta_id, is_void, index_generation)
            VALUES ($id, $writer, $sequence, $generation, NULL, 0, NULL);
            """,
            transaction,
            "$id", "$writer", "$sequence", "$generation");
        var held = Held("SELECT COUNT(*) FROM index_deltas WHERE delta_id = $id;", transaction, "$id");
        List<WrittenDelta> written = [];
        foreach (var delta in deltas)
        {
            var id = delta.DeltaId.ToArray();
            ledger.Parameters["$id"].Value = id;
            ledger.Parameters["$writer"].Value = delta.WriterId.ToArray();
            ledger.Parameters["$sequence"].Value = (long)delta.Sequence;
            ledger.Parameters["$generation"].Value = (long)delta.Generation;
            ledger.ExecuteNonQuery();

            held.Parameters["$id"].Value = id;
            if (delta.Blob is not { } blob || (long)held.ExecuteScalar()! == 0)
            {
                continue;
            }

            var writerRef = Numbered(transaction, "location_writers", "writer_ref", "writer_id", delta.WriterId.ToArray());
            var blobRef = Numbered(transaction, "location_blobs", "blob_ref", "blob_id", blob.ToArray());
            written.Add(new WrittenDelta(delta.Number, blobRef, writerRef));
        }

        transaction.Commit();
        return written;
    }

    /// <summary>
    /// Copies the locations <paramref name="scan"/> kept into the locations
    /// table, from the scan's own file and in the table's order, a range of
    /// <paramref name="perCommit"/> to a transaction, telling
    /// <paramref name="committed"/> after each commit how many it has copied
    /// (ADR-0216, ADR-0220). SQLite copies each range in one statement, so no
    /// location is read out and written back a row at a time. A location
    /// already held is held once.
    /// </summary>
    internal void WriteForensicLocations(ForensicScan scan, int perCommit, Action<long>? committed)
    {
        ThrowHelper.ThrowIfNull(scan);
        var (path, count) = scan.OrderLocations();
        CopyFromScan(
            path,
            $"""
            INSERT OR IGNORE INTO object_locations
                (object_id, blob_ref, physical_offset, stored_length, compression_profile,
                 encryption_profile, entry_type, generation, writer_ref, sequence)
            SELECT object_id, blob_ref, physical_offset, stored_length, compression, encryption,
                   {(int)IndexEntryType.Insertion}, generation, writer_ref, sequence
            FROM scan.scan_ordered WHERE rowid > $from AND rowid <= $through ORDER BY rowid;
            """,
            count,
            perCommit,
            committed);
    }

    /// <summary>
    /// Copies <paramref name="count"/> rows a forensic scan numbered in its
    /// file at <paramref name="scanPath"/> into the catalogue with
    /// <paramref name="insert"/>, which reads the range of numbers after
    /// <c>$from</c> through <c>$through</c> from the attached file
    /// <c>scan</c>: one statement and one transaction a range of
    /// <paramref name="perCommit"/>, telling <paramref name="committed"/>
    /// after each commit how many it has copied (ADR-0220).
    /// </summary>
    private void CopyFromScan(string scanPath, string insert, long count, int perCommit, Action<long>? committed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(perCommit, 1);
        if (_batch is not null)
        {
            throw new InvalidOperationException(Strings.Catalogue_ScanCopyOutsideBatch);
        }

        using var command = CreateCommand();
        command.CommandText = "ATTACH DATABASE $path AS scan;";
        command.Parameters.AddWithValue("$path", scanPath);
        command.ExecuteNonQuery();
        try
        {
            // The scan keeps a write transaction open on its own file; a
            // deferred transaction here reads it without asking for the
            // write lock an immediate one takes on every attached file.
            command.Parameters.Clear();
            command.CommandText = insert;
            var from = command.Parameters.Add("$from", SqliteType.Integer);
            var through = command.Parameters.Add("$through", SqliteType.Integer);
            for (var written = 0L; written < count;)
            {
                var upTo = Math.Min(count, written + perCommit);
                using (var transaction = _connection.BeginTransaction(deferred: true))
                {
                    command.Transaction = transaction;
                    from.Value = written;
                    through.Value = upTo;
                    command.ExecuteNonQuery();
                    transaction.Commit();
                }

                command.Transaction = null;
                written = upTo;
                committed?.Invoke(written);
            }
        }
        finally
        {
            command.Transaction = null;
            command.Parameters.Clear();
            command.CommandText = "DETACH DATABASE scan;";
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Copies each file version's row a forensic walk kept in
    /// <paramref name="scan"/> (ADR-0218) into the versions table, as
    /// <see cref="RecordFileVersion"/> records one, from the scan's own file
    /// and in the table's order, a range of <paramref name="perCommit"/> to
    /// a statement and a transaction, telling <paramref name="committed"/>
    /// after each commit how many it has copied (ADR-0221). A version kept
    /// twice is held as kept last.
    /// </summary>
    internal void WriteForensicVersions(ForensicScan scan, int perCommit, Action<long>? committed)
    {
        ThrowHelper.ThrowIfNull(scan);
        var (path, count) = scan.OrderVersions();
        CopyFromScan(
            path,
            """
            INSERT OR REPLACE INTO file_versions
                (object_id, logical_length, modified_at, identity_device, identity_file_id, has_alternate_streams,
                 metadata_digest)
            SELECT object_id, logical_length, modified_at, NULL, NULL, has_alternate_streams, metadata_digest
            FROM scan.scan_versions_ordered WHERE number > $from AND number <= $through ORDER BY number;
            """,
            count,
            perCommit,
            committed);
    }

    /// <summary>
    /// Writes what a forensic walk kept each file version as needing
    /// (ADR-0218), as <see cref="RecordVersionContents"/> records it, given
    /// in the order of the contents table, <paramref name="perCommit"/> to a
    /// transaction; <paramref name="committed"/> is told after each commit
    /// how many it has written. What a version is already recorded as
    /// needing is not recorded twice, so writing them again records nothing.
    /// </summary>
    internal void WriteForensicContents(IEnumerable<StagedContents> contents, int perCommit, Action<long>? committed) =>
        WriteForensicRows(contents, perCommit, committed, (transaction, kept) => AppendVersionContents(transaction, kept.VersionId, kept.Contents));

    private void WriteForensicRows<T>(IEnumerable<T> rows, int perCommit, Action<long>? committed, Action<SqliteTransaction, T> write)
    {
        ThrowHelper.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfLessThan(perCommit, 1);
        if (_batch is not null)
        {
            throw new InvalidOperationException(Strings.Catalogue_WalkWriteOutsideBatch);
        }

        var written = 0L;
        var transaction = _connection.BeginTransaction();
        try
        {
            var inTransaction = 0;
            foreach (var row in rows)
            {
                write(transaction, row);
                written++;
                if (++inTransaction == perCommit)
                {
                    transaction.Commit();
                    transaction.Dispose();
                    transaction = _connection.BeginTransaction();
                    inTransaction = 0;
                    committed?.Invoke(written);
                }
            }

            transaction.Commit();
            if (inTransaction > 0)
            {
                committed?.Invoke(written);
            }
        }
        finally
        {
            transaction.Dispose();
        }
    }

    /// <summary>
    /// The signed digest of a blob's sealed bytes, or <see langword="null"/>
    /// when none is on record. It reached the catalogue either from a delta
    /// this reader authenticated or from this writer's own seal — never from
    /// a destination — so it is something to check a replica's bytes against.
    /// </summary>
    public ReadOnlyMemory<byte>? SignedDigestOf(BlobId blobId)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT digest FROM blobs WHERE blob_id = $id;";
        command.Parameters.AddWithValue("$id", blobId.ToArray());

        // Spelled out rather than as a conditional: a null byte[] converts
        // to an EMPTY memory, not to no memory, and "no digest on record"
        // must never read as "a digest of nothing".
        if (command.ExecuteScalar() is byte[] digest)
        {
            return digest;
        }

        return null;
    }

    /// <summary>
    /// The signed Merkle commitment over a blob's sealed bytes, or
    /// <see langword="null"/> when none is on record — which is every blob
    /// of a repository below format 3, and every blob whose delta a reader
    /// applied before this column existed.
    /// </summary>
    /// <remarks>
    /// Its provenance is the digest's: a delta this reader authenticated or
    /// this writer's own seal, never a destination. That is what makes it
    /// something to challenge a replica against rather than something to
    /// compare a replica with itself.
    /// </remarks>
    public ReadOnlyMemory<byte>? SignedMerkleRootOf(BlobId blobId)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT merkle_root FROM blobs WHERE blob_id = $id;";
        command.Parameters.AddWithValue("$id", blobId.ToArray());

        // Spelled out for the reason SignedDigestOf is: a null byte[] would
        // convert to an empty memory, and "no root on record" must never
        // read as "a root of nothing".
        if (command.ExecuteScalar() is byte[] root)
        {
            return root;
        }

        return null;
    }

    private static void UpsertDigest(SqliteTransaction transaction, BlobId blobId, ReadOnlyMemory<byte> digest)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO blobs (blob_id, store_blob_key, blob_class, key_generation, record_count, length, digest)
            VALUES ($id, $id, 0, 0, 0, 0, $digest)
            ON CONFLICT (blob_id) DO UPDATE SET digest = excluded.digest;
            """;
        command.Parameters.AddWithValue("$id", blobId.ToArray());
        command.Parameters.AddWithValue("$digest", digest.ToArray());
        command.ExecuteNonQuery();
    }

    private static void UpsertMerkleRoot(SqliteTransaction transaction, BlobId blobId, ReadOnlyMemory<byte> root)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;

        // Its own statement rather than a column on the digest's: a delta
        // that carries digests and no roots must leave a root already on
        // record alone, and one UPDATE over both columns would erase it.
        command.CommandText = """
            INSERT INTO blobs (blob_id, store_blob_key, blob_class, key_generation, record_count, length, merkle_root)
            VALUES ($id, $id, 0, 0, 0, 0, $root)
            ON CONFLICT (blob_id) DO UPDATE SET merkle_root = excluded.merkle_root;
            """;
        command.Parameters.AddWithValue("$id", blobId.ToArray());
        command.Parameters.AddWithValue("$root", root.ToArray());
        command.ExecuteNonQuery();
    }

    /// <summary>Records one checkpoint idempotently: its ledger row and any watermarks it states, which nothing ranks by.</summary>
    public void ApplyCheckpoint(CheckpointId checkpointId, Checkpoint checkpoint)
    {
        ThrowHelper.ThrowIfNull(checkpoint);

        using var transaction = _connection.BeginTransaction();

        using (var ledger = CreateCommand())
        {
            ledger.Transaction = transaction;
            ledger.CommandText = """
                INSERT OR IGNORE INTO checkpoints (checkpoint_id, generation, writer_id, predecessor_checkpoint_id)
                VALUES ($id, $generation, $writer, $predecessor);
                """;
            ledger.Parameters.AddWithValue("$id", checkpointId.ToArray());
            ledger.Parameters.AddWithValue("$generation", (long)checkpoint.Generation);
            ledger.Parameters.AddWithValue("$writer", checkpoint.WriterId.ToArray());
            ledger.Parameters.AddWithValue("$predecessor", checkpoint.PredecessorCheckpointId is { } p ? p.ToArray() : DBNull.Value);

            if (ledger.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return;
            }
        }

        foreach (var watermark in checkpoint.WriterWatermarks)
        {
            using var command = CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO checkpoint_watermarks (checkpoint_id, writer_id, highest_sequence)
                VALUES ($id, $writer, $sequence);
                """;
            command.Parameters.AddWithValue("$id", checkpointId.ToArray());
            command.Parameters.AddWithValue("$writer", watermark.WriterId.ToArray());
            command.Parameters.AddWithValue("$sequence", (long)watermark.HighestSequence);
            command.ExecuteNonQuery();
        }

        // A checkpoint's own entries, the earlier form, are recorded nowhere:
        // they would rank at the checkpoint rather than where each delta
        // ranks (ADR-0008 Amendment 1, constraint 1), and the loader does not
        // apply them either. The deltas a format-5 checkpoint carries reach
        // the catalogue through ApplyDelta, as every other delta does.
        transaction.Commit();
    }

    /// <summary>
    /// Records what the catalogue is asked of a file version. The length,
    /// the optional modification time and identity are the NFR-PERF-003
    /// short-circuit's comparison key; identity is catalogue-domain only
    /// (02 §2) and absent after any rebuild. Nothing else a manifest states
    /// is kept, since nothing asks it of the catalogue (ADR-0147).
    /// </summary>
    public void RecordFileVersion(
        ObjectId objectId,
        ulong logicalLength,
        ulong? modifiedAt = null,
        ulong? identityDevice = null,
        ulong? identityFileId = null,
        bool hasAlternateStreams = false,
        ReadOnlyMemory<byte>? metadataDigest = null)
    {
        CommitAsTheBatchFills();
        var command = Held(
            """
            INSERT OR REPLACE INTO file_versions
                (object_id, logical_length, modified_at, identity_device, identity_file_id, has_alternate_streams,
                 metadata_digest)
            VALUES ($id, $length, $modified, $device, $fileid, $streams, $metadata);
            """,
            _batch,
            "$id", "$length", "$modified", "$device", "$fileid", "$streams", "$metadata");
        command.Parameters["$id"].Value = objectId.ToArray();
        command.Parameters["$length"].Value = (long)logicalLength;
        command.Parameters["$modified"].Value = modifiedAt is { } m ? (long)m : DBNull.Value;
        command.Parameters["$device"].Value = identityDevice is { } d ? unchecked((long)d) : DBNull.Value;
        command.Parameters["$fileid"].Value = identityFileId is { } f ? unchecked((long)f) : DBNull.Value;
        command.Parameters["$streams"].Value = hasAlternateStreams ? 1 : 0;
        command.Parameters["$metadata"].Value = metadataDigest is { } digest ? digest.ToArray() : DBNull.Value;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// A path's fold: the invariant lowercase form of the NFC-normalised
    /// path — the same case regime rules-v1 matching uses (ADR-0026
    /// §Decision 8). Taken when a lookup or a plan asks for it, never stored
    /// (ADR-0146); stored paths keep their original form.
    /// </summary>
    public static string Casefold(string path)
    {
        ThrowHelper.ThrowIfNull(path);
        return path.Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
    }

    /// <summary>
    /// Records what the folder tree <paramref name="treeId"/> holds, as
    /// <see cref="RecordFolders"/> records a snapshot's folders.
    /// </summary>
    public void RecordFolder(ObjectId treeId, IEnumerable<CatalogueFolderEntry> entries) =>
        RecordFolders([(treeId, entries)]);

    /// <summary>
    /// Records what each folder tree holds (schema v17 <c>folder_entries</c>;
    /// ADR-0151), in one transaction or in the open <see cref="Batch"/>,
    /// passing over a tree whose entries are already recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tree's identity derives from what it holds, so a folder a snapshot
    /// left as it was is the tree an earlier snapshot recorded, and this one
    /// reaches the rows that one paid for. A tree's entries are recorded
    /// whole or not at all, so a tree that has any is passed over.
    /// </para>
    /// <para>
    /// Record the snapshot that reaches the folders first. Forgetting a
    /// snapshot lets go of every folder no recorded snapshot reaches
    /// (<see cref="ForgetSnapshots"/>), so a folder recorded before the row
    /// that reaches it could be let go of before that row lands.
    /// </para>
    /// </remarks>
    public void RecordFolders(IEnumerable<(ObjectId TreeId, IEnumerable<CatalogueFolderEntry> Entries)> folders)
    {
        ThrowHelper.ThrowIfNull(folders);
        _lastFolder = null;

        using var own = _batch is null ? _connection.BeginTransaction() : null;
        var transaction = own ?? _batch;
        using var held = CreateCommand();
        held.Transaction = transaction;
        held.CommandText = "SELECT EXISTS (SELECT 1 FROM folder_entries WHERE tree_id = $tree);";
        var heldTree = held.Parameters.Add("$tree", SqliteType.Blob);

        using var insert = CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO folder_entries (tree_id, name, entry_kind, object_id)
            VALUES ($tree, $name, $kind, $object);
            """;
        var tree = insert.Parameters.Add("$tree", SqliteType.Blob);
        var name = insert.Parameters.Add("$name", SqliteType.Text);
        var kind = insert.Parameters.Add("$kind", SqliteType.Integer);
        var named = insert.Parameters.Add("$object", SqliteType.Blob);
        foreach (var (treeId, entries) in folders)
        {
            ThrowHelper.ThrowIfNull(entries);
            heldTree.Value = tree.Value = treeId.ToArray();
            if ((long)held.ExecuteScalar()! > 0)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                ThrowHelper.ThrowIfNullOrEmpty(entry.Name);
                name.Value = entry.Name;
                kind.Value = (int)entry.Kind;
                named.Value = entry.ObjectId.ToArray();
                insert.ExecuteNonQuery();
            }
        }

        own?.Commit();
    }

    /// <summary>
    /// Adds <paramref name="entries"/>, one piece of a folder's chain, to the
    /// folder whose head tree is <paramref name="treeId"/>, keeping any it
    /// holds. Unlike <see cref="RecordFolders"/>, it adds to a folder held
    /// already, which is what a forensic walk recording a folder a piece at a
    /// time needs when it resumes one a walk cut short recorded in part
    /// (ADR-0207 Amendment 4).
    /// </summary>
    internal void RecordFolderPiece(ObjectId treeId, IEnumerable<CatalogueFolderEntry> entries)
    {
        ThrowHelper.ThrowIfNull(entries);
        _lastFolder = null;

        using var own = _batch is null ? _connection.BeginTransaction() : null;
        var insert = Held(
            "INSERT OR IGNORE INTO folder_entries (tree_id, name, entry_kind, object_id) VALUES ($tree, $name, $kind, $object);",
            own ?? _batch,
            "$tree", "$name", "$kind", "$object");
        insert.Parameters["$tree"].Value = treeId.ToArray();
        var name = insert.Parameters["$name"];
        var kind = insert.Parameters["$kind"];
        var named = insert.Parameters["$object"];
        foreach (var entry in entries)
        {
            ThrowHelper.ThrowIfNullOrEmpty(entry.Name);
            name.Value = entry.Name;
            kind.Value = (int)entry.Kind;
            named.Value = entry.ObjectId.ToArray();
            insert.ExecuteNonQuery();
        }

        own?.Commit();
    }

    /// <summary>
    /// Binds the snapshot and the folder path a <see cref="FolderAt"/> walk
    /// follows. The root is the empty string.
    /// </summary>
    private static void BindFolder(SqliteCommand command, ReadOnlySpan<byte> snapshotId, string folderPath)
    {
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$folder", folderPath);
    }

    /// <summary>
    /// The head tree of the folder a snapshot holds at
    /// <paramref name="folderPath"/>, or <see langword="null"/> when it holds
    /// none there. The root is the empty string.
    /// </summary>
    private ObjectId? FolderTree(ReadOnlySpan<byte> snapshotId, string folderPath)
    {
        if (_lastFolder is { } last
            && string.Equals(last.Folder, folderPath, StringComparison.Ordinal)
            && snapshotId.SequenceEqual(last.Snapshot))
        {
            return last.Tree;
        }

        using var command = CreateCommand();
        command.CommandText = $"""
            {FolderAt}
            SELECT tree_id FROM walk WHERE rest IS NULL;
            """;
        BindFolder(command, snapshotId, folderPath);
        var tree = command.ExecuteScalar() is byte[] bytes ? ObjectId.FromBytes(bytes) : (ObjectId?)null;
        _lastFolder = (snapshotId.ToArray(), folderPath, tree);
        return tree;
    }

    /// <summary>
    /// Records the access time each folder tree states (schema v11
    /// <c>directory_access_times</c>), in one transaction, so a later capture
    /// can rebuild the identity that tree has without reading it.
    /// </summary>
    /// <remarks>
    /// A writer records them after the row and the folders that reach them,
    /// as it does a snapshot's folders, so forgetting another snapshot in
    /// between cannot let go of a time this one states (ADR-0153).
    /// </remarks>
    public void RecordDirectoryAccessTimes(IEnumerable<(ObjectId TreeId, ulong AccessedAt)> times)
    {
        ThrowHelper.ThrowIfNull(times);

        using var own = _batch is null ? _connection.BeginTransaction() : null;
        var command = Held(
            "INSERT OR IGNORE INTO directory_access_times (object_id, accessed_at) VALUES ($object, $accessed);",
            own ?? _batch,
            "$object", "$accessed");
        var tree = command.Parameters["$object"];
        var accessed = command.Parameters["$accessed"];
        foreach (var (treeId, accessedAt) in times)
        {
            tree.Value = treeId.ToArray();
            accessed.Value = unchecked((long)accessedAt);
            command.ExecuteNonQuery();
        }

        own?.Commit();
    }

    /// <summary>How many content identifiers one block of a version's contents holds (ADR-0206).</summary>
    /// <remarks>
    /// Sixteen keeps a full block's row, about 550 bytes, inside what a page
    /// of a table without a rowid holds in place, so no block spills to an
    /// overflow page.
    /// </remarks>
    public const int ContentsPerBlock = 16;

    /// <summary>
    /// The slots of one block of a version's contents, as the common table
    /// <c>content_slots</c>: a block holds a content at each slot its length
    /// reaches, <see cref="ContentAtSlot"/> (ADR-0206).
    /// </summary>
    private static readonly string ContentSlots =
        $"content_slots(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM content_slots WHERE i + 1 < {ContentsPerBlock})";

    /// <summary>The join from a file entry <c>t</c> to each slot <c>s</c> of its version's blocks <c>vc</c>.</summary>
    private static readonly string EachContent = $"""
        JOIN version_contents vc ON vc.version_id = t.object_id
        JOIN content_slots s ON s.i < length(vc.contents) / {ObjectId.Size}
        """;

    /// <summary>The content at slot <c>s</c> of block <c>vc</c>.</summary>
    private static readonly string ContentAtSlot = $"substr(vc.contents, s.i * {ObjectId.Size} + 1, {ObjectId.Size})";

    /// <summary>
    /// Records the content objects <paramref name="versionId"/> needs — its
    /// segments and its alternate streams' content — so that damage to one
    /// can be traced to the version, and through it to the snapshots and
    /// paths holding it (FR-VER-005). Each is recorded once, however often it
    /// is named, and one the version already needs is not recorded again.
    /// </summary>
    public void RecordVersionContents(ObjectId versionId, IEnumerable<ObjectId> contents)
    {
        ThrowHelper.ThrowIfNull(contents);

        if (_batch is { } batch)
        {
            AppendVersionContents(batch, versionId, contents);
            return;
        }

        using var transaction = _connection.BeginTransaction();
        AppendVersionContents(transaction, versionId, contents);
        transaction.Commit();
    }

    /// <summary>
    /// Records that <paramref name="versionId"/> needs everything
    /// <paramref name="sameContentAs"/> is recorded as needing. A version
    /// rewritten from another without its content being read, as a rename
    /// is, needs that one's content, the segments its runs name among it.
    /// </summary>
    public void RecordVersionContentsOf(ObjectId versionId, ObjectId sameContentAs)
    {
        if (_batch is { } batch)
        {
            AppendVersionContents(batch, versionId, ReadVersionContents(batch, sameContentAs));
            return;
        }

        using var transaction = _connection.BeginTransaction();
        AppendVersionContents(transaction, versionId, ReadVersionContents(transaction, sameContentAs));
        transaction.Commit();
    }

    /// <summary>Every content <paramref name="versionId"/> is recorded as needing, from its blocks.</summary>
    private List<ObjectId> ReadVersionContents(SqliteTransaction transaction, ObjectId versionId)
    {
        var read = Held("SELECT contents FROM version_contents WHERE version_id = $version ORDER BY block;", transaction, "$version");
        read.Parameters["$version"].Value = versionId.ToArray();

        var contents = new List<ObjectId>();
        using var reader = read.ExecuteReader();
        while (reader.Read())
        {
            var block = (byte[])reader.GetValue(0);
            for (var offset = 0; offset + ObjectId.Size <= block.Length; offset += ObjectId.Size)
            {
                contents.Add(ObjectId.FromBytes(block.AsSpan(offset, ObjectId.Size)));
            }
        }

        return contents;
    }

    /// <summary>
    /// Appends to <paramref name="versionId"/>'s blocks each of
    /// <paramref name="contents"/> it is not yet recorded as needing, in
    /// blocks of <see cref="ContentsPerBlock"/> after its last.
    /// </summary>
    /// <remarks>
    /// What the version already needs is read whole, to leave out what it
    /// would state twice. A version's contents are what one manifest names,
    /// so that is never more than a manifest's worth.
    /// </remarks>
    private void AppendVersionContents(SqliteTransaction transaction, ObjectId versionId, IEnumerable<ObjectId> contents)
    {
        var last = Held("SELECT COALESCE(MAX(block) + 1, 0) FROM version_contents WHERE version_id = $version;", transaction, "$version");
        last.Parameters["$version"].Value = versionId.ToArray();
        var next = (long)last.ExecuteScalar()!;

        // A version that holds no block yet, which is every version a publish
        // creates, has nothing to read back (ADR-0236 §6).
        var held = next == 0 ? [] : new HashSet<ObjectId>(ReadVersionContents(transaction, versionId));

        var insert = Held(
            "INSERT INTO version_contents (version_id, block, contents) VALUES ($version, $block, $contents);",
            transaction,
            "$version", "$block", "$contents");
        insert.Parameters["$version"].Value = versionId.ToArray();
        var number = insert.Parameters["$block"];
        var packed = insert.Parameters["$contents"];

        var block = new byte[ContentsPerBlock * ObjectId.Size];
        var count = 0;
        foreach (var objectId in contents)
        {
            if (!held.Add(objectId))
            {
                continue;
            }

            objectId.CopyTo(block.AsSpan(count * ObjectId.Size));
            if (++count == ContentsPerBlock)
            {
                Write(count);
                count = 0;
            }
        }

        if (count > 0)
        {
            Write(count);
        }

        void Write(int filled)
        {
            number.Value = next++;
            packed.Value = block.AsSpan(0, filled * ObjectId.Size).ToArray();
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Records one of the records <paramref name="snapshotId"/> is made of
    /// besides its files' own and its trees: its manifest, its policy or its
    /// error manifest. Its trees are reached from its root (ADR-0204).
    /// </summary>
    public void RecordSnapshotStructure(ReadOnlySpan<byte> snapshotId, ObjectId objectId) =>
        RecordSnapshotStructure(snapshotId, [objectId]);

    /// <summary>Records records <paramref name="snapshotId"/> is made of, as <see cref="RecordSnapshotStructure(ReadOnlySpan{byte}, ObjectId)"/> does one.</summary>
    public void RecordSnapshotStructure(ReadOnlySpan<byte> snapshotId, IEnumerable<ObjectId> objectIds)
    {
        ThrowHelper.ThrowIfNull(objectIds);

        using var transaction = _connection.BeginTransaction();
        using var command = CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR IGNORE INTO snapshot_structure (object_id, snapshot_id) VALUES ($object, $snapshot);";
        var record = command.Parameters.Add("$object", SqliteType.Blob);
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        foreach (var objectId in objectIds)
        {
            record.Value = objectId.ToArray();
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Records the continuations of chained folders, each under its head tree
    /// (ADR-0204): a walk from a snapshot's root reaches a folder at its head
    /// and never at the continuations its manifest runs on to.
    /// </summary>
    public void RecordTreeContinuations(IEnumerable<(ObjectId Head, ObjectId Continuation)> continuations)
    {
        ThrowHelper.ThrowIfNull(continuations);

        using var own = _batch is null ? _connection.BeginTransaction() : null;
        var command = Held(
            "INSERT OR IGNORE INTO tree_continuations (head_id, continuation_id) VALUES ($head, $continuation);",
            own ?? _batch,
            "$head", "$continuation");
        var head = command.Parameters["$head"];
        var continuation = command.Parameters["$continuation"];
        foreach (var (headId, continuationId) in continuations)
        {
            head.Value = headId.ToArray();
            continuation.Value = continuationId.ToArray();
            command.ExecuteNonQuery();
        }

        own?.Commit();
    }

    /// <summary>Every blob some object is located in, once each — what a store key names is matched against.</summary>
    /// <remarks>
    /// A blob is numbered only in the command that places a location in it,
    /// and no location is ever removed, so every blob numbered holds one. A
    /// blob known deleted is left out: no store holds it and no read takes
    /// from it (precedence rule 3), so nothing may be asked to hold it.
    /// </remarks>
    public IReadOnlyList<BlobId> LocatedBlobs()
    {
        using var command = CreateCommand();
        command.CommandText = """
            SELECT n.blob_id FROM location_blobs n
            LEFT JOIN blobs b ON b.blob_id = n.blob_id
            WHERE COALESCE(b.state, 1) <> 3;
            """;

        var blobs = new List<BlobId>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            blobs.Add(BlobId.FromBytes((byte[])reader.GetValue(0)));
        }

        return blobs;
    }

    /// <summary>
    /// Every blob some object is located in and that is not known deleted,
    /// once each, with the store key recorded for it: null where none is,
    /// for the caller to derive, as <see cref="LiveLocations"/> gives it.
    /// </summary>
    /// <remarks>
    /// What a peer may be told to drop beside what this machine lists
    /// (ADR-0232 Amendment 6). A blob the catalogue numbers nowhere is not
    /// named, so whatever holds one the catalogue never learned of keeps it.
    /// </remarks>
    public IReadOnlyList<LocatedBlob> LocatedBlobKeys()
    {
        using var command = CreateCommand();
        command.CommandText = """
            SELECT n.blob_id,
                   CASE WHEN b.store_blob_key IS NULL OR b.store_blob_key = b.blob_id THEN NULL ELSE b.store_blob_key END
            FROM location_blobs n
            LEFT JOIN blobs b ON b.blob_id = n.blob_id
            WHERE COALESCE(b.state, 1) <> 3;
            """;

        var blobs = new List<LocatedBlob>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            blobs.Add(new LocatedBlob(
                BlobId.FromBytes((byte[])reader.GetValue(0)),
                reader.IsDBNull(1) ? null : StoreBlobKey.FromBytes((byte[])reader.GetValue(1))));
        }

        return blobs;
    }

    /// <summary>
    /// What <paramref name="blobs"/> reach, taken as damaged: the objects a
    /// read would take from them, the file versions that need those objects,
    /// and so the snapshots and paths holding those versions (FR-VER-005).
    /// </summary>
    /// <remarks>
    /// <para>
    /// An object is taken from a damaged blob only when its winning location
    /// is there (07 §3): a copy compaction has superseded is nothing a read
    /// would reach. An object nothing traces — no version needs it, it is no
    /// version, and no snapshot is built of it — is counted rather than
    /// dropped, because a caller that cannot place damage must not report the
    /// snapshots it could not rule out as untouched.
    /// </para>
    /// <para>
    /// The paths come from one walk of every snapshot's folders, since
    /// <c>folder_entries</c> keeps a folder's entries by its tree and not by
    /// version: the cost of every snapshot's listing, paid only when damage
    /// is outstanding. The objects come from one read of every location, for
    /// the same reason and at the same time: no index keeps locations by blob
    /// (ADR-0203). The versions needing them come from one read of every
    /// version's contents, which are kept by the version (ADR-0205).
    /// </para>
    /// </remarks>
    /// <param name="blobs">The damaged blobs.</param>
    /// <param name="sampleLimit">How many paths to name; the count covers them all.</param>
    public DamageReach ReachOf(IReadOnlyCollection<BlobId> blobs, int sampleLimit)
    {
        ThrowHelper.ThrowIfNull(blobs);
        ThrowHelper.ThrowIfLessThan(sampleLimit, 0);

        var damaged = blobs.ToHashSet();
        var reached = new HashSet<ObjectId>();
        foreach (var objectId in ObjectsLocatedIn(damaged))
        {
            if (QueryWinners(objectId).Live is { } winner && damaged.Contains(winner.BlobId))
            {
                reached.Add(objectId);
            }
        }

        var versions = new HashSet<ObjectId>();
        var structures = new HashSet<string>(StringComparer.Ordinal);
        var untraced = 0;
        // A tree is no file version and no version's content, so only what
        // neither traces is looked for among the snapshots' folders: a trace of
        // content alone makes no walk for trees.
        var maybeTrees = new HashSet<ObjectId>();
        var needing = VersionsNeeding(reached);
        foreach (var objectId in reached)
        {
            var traced = false;
            if (needing.TryGetValue(objectId, out var needingIt))
            {
                versions.UnionWith(needingIt);
                traced = true;
            }

            if (IsFileVersion(objectId))
            {
                versions.Add(objectId);
                traced = true;
            }

            foreach (var snapshot in SnapshotsBuiltOf(objectId))
            {
                structures.Add(snapshot);
                traced = true;
            }

            if (!traced)
            {
                maybeTrees.Add(objectId);
            }
        }

        var holders = SnapshotsHoldingTrees(maybeTrees);
        foreach (var objectId in maybeTrees)
        {
            if (holders.TryGetValue(objectId, out var holding))
            {
                structures.UnionWith(holding);
            }
            else
            {
                untraced++;
            }
        }

        var snapshots = new HashSet<string>(structures, StringComparer.Ordinal);
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (snapshot, path) in PathsHolding(versions))
        {
            snapshots.Add(snapshot);
            paths.Add(path);
        }

        return new DamageReach(snapshots, paths.Count, [.. paths.Take(sampleLimit)], structures.Count, untraced);
    }

    /// <summary>The objects located in any of <paramref name="blobs"/>, each once.</summary>
    /// <remarks>
    /// One read of every location, whatever the number of blobs: no index
    /// keeps locations by blob (ADR-0203). The blobs' own numbers go into the
    /// query as numbers, since the catalogue gives them and nothing else
    /// does.
    /// </remarks>
    private List<ObjectId> ObjectsLocatedIn(IReadOnlyCollection<BlobId> blobs)
    {
        var numbers = new List<long>();
        using (var numbering = CreateCommand())
        {
            numbering.CommandText = "SELECT blob_ref FROM location_blobs WHERE blob_id = $blob;";
            var blobId = numbering.Parameters.Add("$blob", SqliteType.Blob);
            foreach (var blob in blobs)
            {
                blobId.Value = blob.ToArray();
                if (numbering.ExecuteScalar() is long number)
                {
                    numbers.Add(number);
                }
            }
        }

        var objects = new List<ObjectId>();
        if (numbers.Count == 0)
        {
            return objects;
        }

        using var command = CreateCommand();
        command.CommandText =
            "SELECT DISTINCT object_id FROM object_locations WHERE blob_ref IN (" +
            string.Join(',', numbers.Select(number => number.ToString(System.Globalization.CultureInfo.InvariantCulture))) +
            ");";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            objects.Add(ObjectId.FromBytes((byte[])reader.GetValue(0)));
        }

        return objects;
    }

    /// <summary>The versions needing each of <paramref name="objects"/> that is one's content.</summary>
    /// <remarks>
    /// One read of every version's contents, whatever the number of objects:
    /// they are kept by the version, as every other read of them asks
    /// (ADR-0205), so a trace reads them back to the version as it reads
    /// every location back to the blob (ADR-0203). Each block is unpacked
    /// here, a content at a time (ADR-0206).
    /// </remarks>
    private Dictionary<ObjectId, List<ObjectId>> VersionsNeeding(HashSet<ObjectId> objects)
    {
        var needing = new Dictionary<ObjectId, List<ObjectId>>();
        if (objects.Count == 0)
        {
            return needing;
        }

        using var query = CreateCommand();
        query.CommandText = "SELECT version_id, contents FROM version_contents;";
        using var reader = query.ExecuteReader();
        while (reader.Read())
        {
            var block = (byte[])reader.GetValue(1);
            for (var offset = 0; offset + ObjectId.Size <= block.Length; offset += ObjectId.Size)
            {
                var objectId = ObjectId.FromBytes(block.AsSpan(offset, ObjectId.Size));
                if (!objects.Contains(objectId))
                {
                    continue;
                }

                if (!needing.TryGetValue(objectId, out var versions))
                {
                    needing[objectId] = versions = [];
                }

                versions.Add(ObjectId.FromBytes((byte[])reader.GetValue(0)));
            }
        }

        return needing;
    }

    private bool IsFileVersion(ObjectId objectId)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM file_versions WHERE object_id = $object);";
        command.Parameters.AddWithValue("$object", objectId.ToArray());
        return (long)command.ExecuteScalar()! > 0;
    }

    /// <summary>
    /// The snapshots holding each of <paramref name="objects"/> that is one of
    /// their folders' trees, a continuation through its chain's head, from one
    /// walk of every snapshot's folders (ADR-0204).
    /// </summary>
    private Dictionary<ObjectId, HashSet<string>> SnapshotsHoldingTrees(HashSet<ObjectId> objects)
    {
        var holders = new Dictionary<ObjectId, HashSet<string>>();
        if (objects.Count == 0)
        {
            return holders;
        }

        // Deferred, as PathsHolding's is: the only table written is the
        // connection's own temporary one.
        using var transaction = _connection.BeginTransaction(deferred: true);
        using (var create = CreateCommand())
        {
            create.Transaction = transaction;
            create.CommandText = """
                CREATE TEMP TABLE IF NOT EXISTS reach_trees (tree_id BLOB NOT NULL, object_id BLOB NOT NULL, PRIMARY KEY (tree_id, object_id)) WITHOUT ROWID;
                DELETE FROM reach_trees;
                """;
            create.ExecuteNonQuery();
        }

        using (var insert = CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO reach_trees (tree_id, object_id) VALUES ($id, $id);
                INSERT OR IGNORE INTO reach_trees (tree_id, object_id)
                    SELECT head_id, continuation_id FROM tree_continuations WHERE continuation_id = $id;
                """;
            var id = insert.Parameters.Add("$id", SqliteType.Blob);
            foreach (var objectId in objects)
            {
                id.Value = objectId.ToArray();
                insert.ExecuteNonQuery();
            }
        }

        using (var query = CreateCommand())
        {
            query.Transaction = transaction;
            query.CommandText = $"""
                WITH RECURSIVE folders(snapshot_id, tree_id) AS (
                    SELECT snapshot_id, root_tree FROM snapshots
                    UNION
                    SELECT d.snapshot_id, t.object_id
                    FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                    WHERE t.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
                )
                SELECT DISTINCT r.object_id, d.snapshot_id FROM folders d JOIN reach_trees r ON r.tree_id = d.tree_id;
                """;
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                var objectId = ObjectId.FromBytes((byte[])reader.GetValue(0));
                if (!holders.TryGetValue(objectId, out var snapshots))
                {
                    holders[objectId] = snapshots = new HashSet<string>(StringComparer.Ordinal);
                }

                snapshots.Add(Convert.ToHexStringLower((byte[])reader.GetValue(1)));
            }
        }

        using (var clear = CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM reach_trees;";
            clear.ExecuteNonQuery();
        }

        transaction.Commit();
        return holders;
    }

    private List<string> SnapshotsBuiltOf(ObjectId objectId)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT snapshot_id FROM snapshot_structure WHERE object_id = $object;";
        command.Parameters.AddWithValue("$object", objectId.ToArray());

        var snapshots = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            snapshots.Add(Convert.ToHexStringLower((byte[])reader.GetValue(0)));
        }

        return snapshots;
    }

    /// <summary>Every (snapshot, path) whose file entry is one of <paramref name="versions"/>.</summary>
    private List<(string Snapshot, string Path)> PathsHolding(HashSet<ObjectId> versions)
    {
        var held = new List<(string, string)>();
        if (versions.Count == 0)
        {
            return held;
        }

        // Deferred: the only table written is the connection's own temporary
        // one, so the catalogue's write lock is never taken. An immediate
        // transaction would stall a status read behind a capture's writes.
        using var transaction = _connection.BeginTransaction(deferred: true);
        using (var create = CreateCommand())
        {
            create.Transaction = transaction;
            create.CommandText = """
                CREATE TEMP TABLE IF NOT EXISTS reach_versions (id BLOB PRIMARY KEY) WITHOUT ROWID;
                DELETE FROM reach_versions;
                """;
            create.ExecuteNonQuery();
        }

        using (var insert = CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR IGNORE INTO reach_versions (id) VALUES ($id);";
            var id = insert.Parameters.Add("$id", SqliteType.Blob);
            foreach (var version in versions)
            {
                id.Value = version.ToArray();
                insert.ExecuteNonQuery();
            }
        }

        using (var query = CreateCommand())
        {
            query.Transaction = transaction;
            query.CommandText = $"""
                WITH RECURSIVE folders(snapshot_id, tree_id, prefix) AS (
                    SELECT snapshot_id, root_tree, '' FROM snapshots
                    UNION ALL
                    SELECT d.snapshot_id, t.object_id, {ChildPath}
                    FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                    WHERE t.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
                )
                SELECT d.snapshot_id, {ChildPath} FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                WHERE t.entry_kind <> {(int)EntryKind.DirectoryPlaceholder}
                  AND t.object_id IN (SELECT id FROM reach_versions);
                """;
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                held.Add((Convert.ToHexStringLower((byte[])reader.GetValue(0)), reader.GetString(1)));
            }
        }

        using (var clear = CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM reach_versions;";
            clear.ExecuteNonQuery();
        }

        transaction.Commit();
        return held;
    }

    /// <summary>
    /// Forgets a snapshot the store no longer holds, as
    /// <see cref="ForgetSnapshots"/> forgets several.
    /// </summary>
    /// <param name="snapshotId">The snapshot's 16-byte id.</param>
    public void ForgetSnapshot(ReadOnlySpan<byte> snapshotId) => ForgetSnapshots([snapshotId.ToArray()]);

    /// <summary>
    /// Forgets snapshots the store no longer holds: their rows, the records
    /// they were made of, and every folder no snapshot left reaches, with its
    /// access time (FR-GC-006, FR-GC-013; ADR-0151, ADR-0153). The catalogue
    /// is a cache of the store, and a snapshot a person or retention deleted
    /// is one nothing should list, offer to restore, or trace damage to. A folder another snapshot
    /// still holds stays, and so does what the forgotten snapshots' files
    /// shared.
    /// </summary>
    /// <remarks>
    /// Which folders are reached is found by walking every remaining
    /// snapshot from its root, a folder once however many hold it, so it
    /// costs a pass over the folders kept and is paid once for all the
    /// snapshots given; letting go of access times costs one more pass over
    /// the entries left. It is one transaction with the deletions, so a
    /// capture recording its folders sees either none of it or all of it.
    /// </remarks>
    /// <param name="snapshotIds">The snapshots' 16-byte ids.</param>
    public void ForgetSnapshots(IEnumerable<byte[]> snapshotIds)
    {
        ThrowHelper.ThrowIfNull(snapshotIds);

        var forgotten = snapshotIds.ToList();
        if (forgotten.Count == 0)
        {
            return;
        }

        _lastFolder = null;
        using var transaction = _connection.BeginTransaction();
        using (var forget = CreateCommand())
        {
            forget.Transaction = transaction;
            forget.CommandText = """
                DELETE FROM snapshot_structure WHERE snapshot_id = $snapshot;
                DELETE FROM snapshots WHERE snapshot_id = $snapshot;
                """;
            var snapshot = forget.Parameters.Add("$snapshot", SqliteType.Blob);
            foreach (var snapshotId in forgotten)
            {
                snapshot.Value = snapshotId;
                forget.ExecuteNonQuery();
            }
        }

        using (var release = CreateCommand())
        {
            release.Transaction = transaction;
            release.CommandText = $"""
                WITH RECURSIVE reached(tree_id) AS (
                    SELECT root_tree FROM snapshots
                    UNION
                    SELECT t.object_id FROM reached r CROSS JOIN folder_entries t ON t.tree_id = r.tree_id
                    WHERE t.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
                )
                DELETE FROM folder_entries WHERE tree_id NOT IN (SELECT tree_id FROM reached);
                """;
            release.ExecuteNonQuery();

            // Every entry left now belongs to a reached folder, so the
            // reached folders are the roots and the folders those entries
            // name, an empty one included (ADR-0153).
            release.CommandText = $"""
                DELETE FROM directory_access_times WHERE object_id NOT IN (
                    SELECT root_tree FROM snapshots
                    UNION
                    SELECT object_id FROM folder_entries WHERE entry_kind = {(int)EntryKind.DirectoryPlaceholder});
                DELETE FROM tree_continuations WHERE head_id NOT IN (
                    SELECT root_tree FROM snapshots
                    UNION
                    SELECT object_id FROM folder_entries WHERE entry_kind = {(int)EntryKind.DirectoryPlaceholder});
                """;
            release.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Every known snapshot, newest capture first.</summary>
    public IReadOnlyList<CatalogueSnapshot> EnumerateSnapshots()
    {
        using var command = CreateCommand();
        command.CommandText = """
            SELECT snapshot_id, device_id, backup_set_id, object_id, root_tree,
                   publication_generation, capture_status, signature_state, captured_at,
                   consistency_method, observed_clock_skew_ms
            FROM snapshots
            ORDER BY captured_at DESC, snapshot_id;
            """;

        var snapshots = new List<CatalogueSnapshot>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            snapshots.Add(new CatalogueSnapshot(
                (byte[])reader.GetValue(0),
                (byte[])reader.GetValue(1),
                (byte[])reader.GetValue(2),
                ObjectId.FromBytes((byte[])reader.GetValue(3)),
                ObjectId.FromBytes((byte[])reader.GetValue(4)),
                (ulong)reader.GetInt64(5),
                (byte)reader.GetInt64(6),
                (int)reader.GetInt64(7),
                (ulong)reader.GetInt64(8),
                (byte)reader.GetInt64(9),
                reader.IsDBNull(10) ? null : reader.GetInt64(10)));
        }

        return snapshots;
    }

    /// <summary>One snapshot's capture time, or <see langword="null"/> when it is unknown here.</summary>
    /// <param name="snapshotId">The snapshot, 16 bytes.</param>
    /// <remarks>
    /// Snapshot rows survive a catalogue rebuild — the projector reads the
    /// standalone snapshot objects — so this answers even when file-version
    /// identities do not.
    /// </remarks>
    public ulong? LookupSnapshotCaptureTime(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT captured_at FROM snapshots WHERE snapshot_id = $snapshot LIMIT 1;";
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());

        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : (ulong)Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Whether this snapshot's file versions carry the scan-time identity the
    /// incremental path compares.
    /// </summary>
    /// <param name="snapshotId">The snapshot, 16 bytes.</param>
    /// <remarks>
    /// The gate on consulting the durable source-identity hints (06 §11).
    /// Identity is scan-time local fact and is not durable (02 §2), so a
    /// rebuilt catalogue has none and the hints are the only remaining answer;
    /// a warm one has them all and answering from the store would be a
    /// round trip to learn what is already in hand.
    /// </remarks>
    public bool HasIdentities(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = $"""
            {SnapshotFolders}
            SELECT 1
            FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
            JOIN file_versions f ON f.object_id = t.object_id
            WHERE f.identity_file_id IS NOT NULL
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());

        return command.ExecuteScalar() is not (null or DBNull);
    }

    /// <summary>
    /// Finds a snapshot's version of a file by the source's **stable
    /// identity** rather than by its path.
    /// </summary>
    /// <param name="snapshotId">The snapshot to look in.</param>
    /// <param name="device">The source device number or volume identifier.</param>
    /// <param name="fileId">The inode or file identifier.</param>
    /// <returns>The prior entry, or <see langword="null"/> when this snapshot has no file with that identity.</returns>
    /// <remarks>
    /// <para>
    /// This is what makes a rename or a move recognisable as the same file
    /// rather than a delete plus a create (architecture 06 §1). Keyed on path,
    /// a moved file misses entirely, and the engine re-reads and re-hashes
    /// every byte of a file whose content did not change — and writes a
    /// version with no ancestor, permanently severing the history a user
    /// renamed rather than replaced.
    /// </para>
    /// <para>
    /// Identity alone is not sufficient to reuse content, and this does not
    /// claim it is: an inode is reused after its file is deleted. The caller
    /// still checks size and modification time, exactly as it does for a
    /// path match.
    /// </para>
    /// </remarks>
    public CatalogueTreeEntry? LookupIdentity(ReadOnlySpan<byte> snapshotId, ulong device, ulong fileId)
    {
        var started = Stopwatch.GetTimestamp();

        // A file no earlier version shares an identity with, which is every
        // new file, is answered from the identity index alone, before any
        // walk of the snapshot's folders.
        using var command = CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM file_versions WHERE identity_device = $device AND identity_file_id = $fileId);";
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$device", (long)device);
        command.Parameters.AddWithValue("$fileId", (long)fileId);

        CatalogueTreeEntry? entry = null;
        if ((long)command.ExecuteScalar()! > 0)
        {
            command.CommandText = $"""
                {SnapshotFolders}
                SELECT {ChildPath}, t.entry_kind, t.object_id, f.logical_length, f.modified_at, f.identity_device, f.identity_file_id, f.has_alternate_streams, f.metadata_digest
                FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                JOIN file_versions f ON f.object_id = t.object_id
                WHERE f.identity_device = $device AND f.identity_file_id = $fileId
                LIMIT 1;
                """;
            using var reader = command.ExecuteReader();
            entry = reader.Read() ? ReadTreeEntry(reader) : null;
        }

        EngineDiagnostics.CatalogueLookupDuration.Record(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        return entry;
    }

    /// <summary>
    /// Resolves one path within a snapshot — the NFR-PERF-004 lookup.
    /// Case-insensitive resolution folds through the ADR-0026 §Decision 8
    /// key; an exact match always wins over a folded one.
    /// </summary>
    public CatalogueTreeEntry? LookupPath(ReadOnlySpan<byte> snapshotId, string path, bool caseInsensitive = false)
    {
        ThrowHelper.ThrowIfNullOrEmpty(path);
        var started = Stopwatch.GetTimestamp();

        // A path is names joined by a separator, so one that begins with a
        // separator names an empty one first, which no folder holds.
        CatalogueTreeEntry? entry = null;
        if ((caseInsensitive ? FoldedPath(snapshotId, path) : path) is { } found
            && found.LastIndexOf('/') is var slash && slash != 0
            && FolderTree(snapshotId, slash < 0 ? string.Empty : found[..slash]) is { } folder)
        {
            using var command = CreateCommand();
            command.CommandText = """
                SELECT $path, t.entry_kind, t.object_id, f.logical_length, f.modified_at, f.identity_device, f.identity_file_id, f.has_alternate_streams, f.metadata_digest
                FROM folder_entries t
                LEFT JOIN file_versions f ON f.object_id = t.object_id
                WHERE t.tree_id = $tree AND t.name = $name;
                """;
            command.Parameters.AddWithValue("$tree", folder.ToArray());
            command.Parameters.AddWithValue("$path", found);
            command.Parameters.AddWithValue("$name", found[(slash + 1)..]);

            using var reader = command.ExecuteReader();
            entry = reader.Read() ? ReadTreeEntry(reader) : null;
        }

        EngineDiagnostics.CatalogueLookupDuration.Record(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        return entry;
    }

    /// <summary>
    /// The path in a snapshot whose every component folds as
    /// <paramref name="path"/>'s does, found a folder at a time through each
    /// folder's listing, since no fold is stored (ADR-0146): the path itself
    /// where the snapshot holds it, and otherwise the first such path in
    /// ordinal order. Every folder whose name folds alike is followed, since
    /// only one of them may hold the rest.
    /// </summary>
    private string? FoldedPath(ReadOnlySpan<byte> snapshotId, string path)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT root_tree FROM snapshots WHERE snapshot_id = $snapshot;";
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        if (command.ExecuteScalar() is not byte[] root)
        {
            return null;
        }

        command.CommandText = "SELECT name, object_id FROM folder_entries WHERE tree_id = $tree;";
        var tree = command.Parameters.Add("$tree", SqliteType.Blob);

        List<(string Path, byte[] Tree)> candidates = [(string.Empty, root)];
        foreach (var component in path.Split('/'))
        {
            var folded = Casefold(component);
            List<(string Path, byte[] Tree)> matching = [];
            foreach (var candidate in candidates)
            {
                tree.Value = candidate.Tree;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var name = reader.GetString(0);
                    if (string.Equals(Casefold(name), folded, StringComparison.Ordinal))
                    {
                        matching.Add((candidate.Path.Length == 0 ? name : candidate.Path + "/" + name, (byte[])reader.GetValue(1)));
                    }
                }
            }

            if (matching.Count == 0)
            {
                return null;
            }

            candidates = matching;
        }

        var found = candidates.ConvertAll(candidate => candidate.Path);
        return found.Contains(path, StringComparer.Ordinal) ? path : found.Min(StringComparer.Ordinal);
    }

    /// <summary>
    /// A folder's head tree within one snapshot, and the access time it
    /// states, or <see langword="null"/> when the snapshot holds no folder at
    /// <paramref name="path"/>. The root is the empty string.
    /// </summary>
    public CatalogueDirectoryVersion? LookupDirectory(ReadOnlySpan<byte> snapshotId, string path)
    {
        ThrowHelper.ThrowIfNull(path);

        if (FolderTree(snapshotId, path) is not { } tree)
        {
            return null;
        }

        using var command = CreateCommand();
        command.CommandText = "SELECT accessed_at FROM directory_access_times WHERE object_id = $tree;";
        command.Parameters.AddWithValue("$tree", tree.ToArray());
        return new CatalogueDirectoryVersion(tree, command.ExecuteScalar() is long accessedAt ? unchecked((ulong)accessedAt) : null);
    }

    /// <summary>
    /// The folder a snapshot holds at <paramref name="path"/>, read whole, or
    /// <see langword="null"/> where the snapshot holds none there. The root is
    /// the empty string. A folder written as a chain is read as any other,
    /// with its continuations, which the catalogue keeps under its head
    /// (ADR-0204), so a snapshot that reuses it can record them again
    /// (ADR-0186 Amendment 1).
    /// </summary>
    /// <remarks>
    /// One read, so a snapshot forgotten on another connection is forgotten
    /// wholly before it or wholly after: a folder found here is found with
    /// everything below it (ADR-0151 §4).
    /// </remarks>
    /// <param name="snapshotId">The snapshot's 16-byte id.</param>
    /// <param name="path">The folder's path in the snapshot.</param>
    public CatalogueSubtree? ReadSubtree(ReadOnlySpan<byte> snapshotId, string path)
    {
        var whole = new WholeSubtree();
        return ReadSubtreeInto(snapshotId, path, whole) is { } head
            ? new CatalogueSubtree(head, whole.Folders, whole.AccessTimes, whole.Continuations)
            : null;
    }

    /// <summary>
    /// Reads the folder a snapshot holds at <paramref name="path"/> into
    /// <paramref name="sink"/>, a folder at a time and each folder's entries
    /// together, as <see cref="ReadSubtree"/> reads it whole, and returns its
    /// head tree, or <see langword="null"/> where <see cref="ReadSubtree"/>
    /// finds none. The continuations of the folders written as chains come
    /// after every folder.
    /// </summary>
    /// <remarks>
    /// One read, as <see cref="ReadSubtree"/> is. The rows come ordered by
    /// tree so that each folder's entries come together; the ordering is
    /// SQLite's, in its own memory and temporary storage, so this holds none
    /// of the subtree in managed memory (ADR-0201 Amendment 8).
    /// </remarks>
    /// <param name="snapshotId">The snapshot's 16-byte id.</param>
    /// <param name="path">The folder's path in the snapshot.</param>
    /// <param name="sink">Where each folder and its entries go, and each chained folder's continuations.</param>
    public ObjectId? ReadSubtreeInto(ReadOnlySpan<byte> snapshotId, string path, ICatalogueSubtreeSink sink)
    {
        ThrowHelper.ThrowIfNull(path);
        ThrowHelper.ThrowIfNull(sink);

        // Deferred, and only read: the catalogue's write lock is never taken.
        using var transaction = _connection.BeginTransaction(deferred: true);
        ObjectId head;
        using (var find = CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = $"""
                {FolderAt}
                SELECT tree_id FROM walk WHERE rest IS NULL;
                """;
            BindFolder(find, snapshotId, path);
            if (find.ExecuteScalar() is not byte[] found)
            {
                return null;
            }

            head = ObjectId.FromBytes(found);
        }

        using (var read = CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = $"""
                WITH RECURSIVE below(tree_id) AS (
                    SELECT $head
                    UNION
                    SELECT e.object_id FROM below b CROSS JOIN folder_entries e ON e.tree_id = b.tree_id
                    WHERE e.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
                )
                SELECT b.tree_id, a.accessed_at, e.name, e.entry_kind, e.object_id
                FROM below b
                LEFT JOIN directory_access_times a ON a.object_id = b.tree_id
                LEFT JOIN folder_entries e ON e.tree_id = b.tree_id
                ORDER BY b.tree_id, e.name;
                """;
            read.Parameters.AddWithValue("$head", head.ToArray());
            using var reader = read.ExecuteReader();
            ObjectId? current = null;
            while (reader.Read())
            {
                var tree = ObjectId.FromBytes((byte[])reader.GetValue(0));
                if (current != tree)
                {
                    current = tree;
                    sink.Folder(tree, reader.IsDBNull(1) ? null : unchecked((ulong)reader.GetInt64(1)));
                }

                if (!reader.IsDBNull(2))
                {
                    sink.Entry(new CatalogueFolderEntry(
                        reader.GetString(2), (EntryKind)reader.GetInt32(3), ObjectId.FromBytes((byte[])reader.GetValue(4))));
                }
            }
        }

        // In the same read, so a forget on another connection takes the
        // continuations with the folders or leaves both (ADR-0151 §4).
        using (var chains = CreateCommand())
        {
            chains.Transaction = transaction;
            chains.CommandText = $"""
                WITH RECURSIVE below(tree_id) AS (
                    SELECT $head
                    UNION
                    SELECT e.object_id FROM below b CROSS JOIN folder_entries e ON e.tree_id = b.tree_id
                    WHERE e.entry_kind = {(int)EntryKind.DirectoryPlaceholder}
                )
                SELECT c.head_id, c.continuation_id FROM below b CROSS JOIN tree_continuations c ON c.head_id = b.tree_id;
                """;
            chains.Parameters.AddWithValue("$head", head.ToArray());
            using var reader = chains.ExecuteReader();
            while (reader.Read())
            {
                sink.Continuation(ObjectId.FromBytes((byte[])reader.GetValue(0)), ObjectId.FromBytes((byte[])reader.GetValue(1)));
            }
        }

        transaction.Commit();
        return head;
    }

    /// <summary>A subtree read whole into memory, for <see cref="ReadSubtree"/>.</summary>
    private sealed class WholeSubtree : ICatalogueSubtreeSink
    {
        private List<CatalogueFolderEntry>? _entries;

        public List<(ObjectId TreeId, IReadOnlyList<CatalogueFolderEntry> Entries)> Folders { get; } = [];

        public List<(ObjectId TreeId, ulong AccessedAt)> AccessTimes { get; } = [];

        public List<(ObjectId Head, ObjectId Continuation)> Continuations { get; } = [];

        public void Continuation(ObjectId head, ObjectId continuation) => Continuations.Add((head, continuation));

        public void Folder(ObjectId treeId, ulong? accessedAt)
        {
            _entries = [];
            Folders.Add((treeId, _entries));
            if (accessedAt is { } time)
            {
                AccessTimes.Add((treeId, time));
            }
        }

        public void Entry(CatalogueFolderEntry entry) => _entries!.Add(entry);
    }

    /// <summary>
    /// Lists a directory's immediate children within a snapshot, in path
    /// order. The root is the empty string.
    /// </summary>
    public IReadOnlyList<CatalogueTreeEntry> ListDirectory(ReadOnlySpan<byte> snapshotId, string parentPath)
    {
        ThrowHelper.ThrowIfNull(parentPath);

        var entries = new List<CatalogueTreeEntry>();
        if (FolderTree(snapshotId, parentPath) is not { } tree)
        {
            return entries;
        }

        using var command = CreateCommand();
        command.CommandText = """
            SELECT CASE $parent WHEN '' THEN t.name ELSE $parent || '/' || t.name END, t.entry_kind, t.object_id, f.logical_length, f.modified_at, f.identity_device, f.identity_file_id, f.has_alternate_streams, f.metadata_digest
            FROM folder_entries t
            LEFT JOIN file_versions f ON f.object_id = t.object_id
            WHERE t.tree_id = $tree
            ORDER BY t.name;
            """;
        command.Parameters.AddWithValue("$tree", tree.ToArray());
        command.Parameters.AddWithValue("$parent", parentPath);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(ReadTreeEntry(reader));
        }

        return entries;
    }

    /// <summary>
    /// Every non-directory entry of one snapshot, in path order — the
    /// baseline a source comparison walks against (FR-SVC-009).
    /// </summary>
    public IReadOnlyList<CatalogueTreeEntry> EnumerateLeaves(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = $"""
            {SnapshotFolders}
            SELECT {ChildPath} AS path, t.entry_kind, t.object_id, f.logical_length, f.modified_at, f.identity_device, f.identity_file_id, f.has_alternate_streams, f.metadata_digest
            FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
            LEFT JOIN file_versions f ON f.object_id = t.object_id
            WHERE t.entry_kind <> $directory
            ORDER BY path;
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$directory", (long)EntryKind.DirectoryPlaceholder);

        var entries = new List<CatalogueTreeEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(ReadTreeEntry(reader));
        }

        return entries;
    }

    /// <summary>How many non-directory entries one snapshot holds.</summary>
    public long CountFiles(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = $"""
            {SnapshotFolders}
            SELECT COUNT(*) FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
            WHERE t.entry_kind <> $directory;
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$directory", (long)EntryKind.DirectoryPlaceholder);
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    /// <summary>
    /// What a destination holds of one snapshot's files, given the watermark
    /// its ledger records (ADR-0088 Amendment 1): it holds everything
    /// published at or before the snapshot that watermark names, so a file
    /// is held when every content object it needs was published by then.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The watermark is a snapshot record's counter, which is its run's write
    /// intent, and the run publishes its content later, in its index delta.
    /// So the watermark is first moved to the delta that published the next
    /// snapshot record after it: that run's own, and the last whose content
    /// the destination was given. Content another writer published is taken
    /// as held, since this writer's counters say nothing of it.
    /// </para>
    /// <para>
    /// A file with no content needs nothing beyond the snapshot that names it.
    /// That record is what <see cref="FilesDelivered.Whole"/> waits on, and a
    /// copy sends it last.
    /// </para>
    /// </remarks>
    /// <param name="snapshotId">The snapshot counted against, ordinarily the set's newest.</param>
    /// <param name="writer">The writer whose counters the watermark is in.</param>
    /// <param name="syncedSequence">The destination's watermark; positive.</param>
    public FilesDelivered FilesDeliveredThrough(ReadOnlySpan<byte> snapshotId, WriterId writer, ulong syncedSequence)
    {
        ThrowHelper.ThrowIfZero(syncedSequence);

        var total = CountFiles(snapshotId);
        long through;
        using (var bound = CreateCommand())
        {
            bound.CommandText = """
                SELECT MIN(l.sequence) FROM snapshots s
                JOIN located l ON l.object_id = s.object_id
                WHERE l.writer_id = $writer AND l.sequence > $synced;
                """;
            bound.Parameters.AddWithValue("$writer", writer.ToArray());
            bound.Parameters.AddWithValue("$synced", (long)syncedSequence);
            through = bound.ExecuteScalar() is long sequence ? sequence : long.MaxValue;
        }

        using var missing = CreateCommand();
        missing.CommandText = $"""
            {SnapshotFolders},
            {ContentSlots}
            SELECT COUNT(*) FROM (
                SELECT DISTINCT d.prefix, t.name FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                {EachContent}
                WHERE t.entry_kind <> $directory
                  AND NOT EXISTS (
                      SELECT 1 FROM located l
                      LEFT JOIN blobs b ON b.blob_id = l.blob_id
                      WHERE l.object_id = {ContentAtSlot}
                        AND COALESCE(b.state, 1) <> 3
                        AND (l.writer_id <> $writer OR l.sequence <= $through)));
            """;
        missing.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        missing.Parameters.AddWithValue("$directory", (long)EntryKind.DirectoryPlaceholder);
        missing.Parameters.AddWithValue("$writer", writer.ToArray());
        missing.Parameters.AddWithValue("$through", through);
        var lacking = (long)(missing.ExecuteScalar() ?? 0L);

        using var record = CreateCommand();
        record.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM snapshots s
                JOIN located l ON l.object_id = s.object_id
                WHERE s.snapshot_id = $snapshot AND (l.writer_id <> $writer OR l.sequence <= $through));
            """;
        record.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        record.Parameters.AddWithValue("$writer", writer.ToArray());
        record.Parameters.AddWithValue("$through", through);
        var named = (long)record.ExecuteScalar()! > 0;

        return new FilesDelivered(total, total - lacking, named && lacking == 0);
    }

    /// <summary>
    /// One snapshot's files as the blobs their content is read from (ADR-0088
    /// Amendment 1): what a sync counts as content lands. Each content object
    /// is taken from its winning live location, the blob a restore reads it
    /// from (07 §3).
    /// </summary>
    /// <param name="snapshotId">The snapshot, ordinarily the set's newest.</param>
    public SnapshotContent ContentOf(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = $"""
            {SnapshotFolders},
            {ContentSlots}
            SELECT {ChildPath}, {ContentAtSlot}, l.blob_id, b.store_blob_key, b.blob_class,
                   l.generation, l.writer_id, l.sequence
            FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
            {EachContent}
            JOIN located l ON l.object_id = {ContentAtSlot}
            LEFT JOIN blobs b ON b.blob_id = l.blob_id
            WHERE t.entry_kind <> $directory AND COALESCE(b.state, 1) <> 3;
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$directory", (long)EntryKind.DirectoryPlaceholder);

        // Per object, its winner by 07 §3's order; per file, the objects it needs.
        var winners = new Dictionary<ObjectId, (ContentBlob Blob, ulong Generation, byte[] Writer, ulong Sequence)>();
        var needs = new Dictionary<string, HashSet<ObjectId>>(StringComparer.Ordinal);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var path = reader.GetString(0);
                var objectId = ObjectId.FromBytes((byte[])reader.GetValue(1));
                var blobBytes = (byte[])reader.GetValue(2);
                var blobId = BlobId.FromBytes(blobBytes);

                // A blob the catalogue knows only as a placeholder carries its
                // own id as its store key and no class; a reader derives the
                // key, and file content is only ever in data blobs.
                StoreBlobKey? storeKey = reader.IsDBNull(3) || ((byte[])reader.GetValue(3)).AsSpan().SequenceEqual(blobBytes)
                    ? null
                    : StoreBlobKey.FromBytes((byte[])reader.GetValue(3));
                var blobClass = !reader.IsDBNull(4) && (BlobClass)reader.GetInt64(4) == BlobClass.Metadata
                    ? BlobClass.Metadata
                    : BlobClass.Data;
                var generation = (ulong)reader.GetInt64(5);
                var writer = (byte[])reader.GetValue(6);
                var sequence = (ulong)reader.GetInt64(7);

                if (!needs.TryGetValue(path, out var objects))
                {
                    needs[path] = objects = [];
                }

                objects.Add(objectId);
                var candidate = (new ContentBlob(blobId, storeKey, blobClass), generation, writer, sequence);
                if (!winners.TryGetValue(objectId, out var standing) || Outranks(candidate, standing))
                {
                    winners[objectId] = candidate;
                }
            }
        }

        var blobs = new List<ContentBlob>();
        var indexOf = new Dictionary<BlobId, int>();
        var fileBlobs = new List<int[]>();
        foreach (var objects in needs.Values)
        {
            var needed = new HashSet<int>();
            foreach (var objectId in objects)
            {
                var blob = winners[objectId].Blob;
                if (!indexOf.TryGetValue(blob.BlobId, out var index))
                {
                    indexOf[blob.BlobId] = index = blobs.Count;
                    blobs.Add(blob);
                }

                needed.Add(index);
            }

            fileBlobs.Add([.. needed]);
        }

        return new SnapshotContent(CountFiles(snapshotId), blobs, fileBlobs);

        static bool Outranks(
            (ContentBlob Blob, ulong Generation, byte[] Writer, ulong Sequence) candidate,
            (ContentBlob Blob, ulong Generation, byte[] Writer, ulong Sequence) standing) =>
            Catalogue.Outranks(
                (candidate.Generation, candidate.Writer, candidate.Sequence),
                (standing.Generation, standing.Writer, standing.Sequence));
    }

    /// <summary>
    /// Every blob a restore of one snapshot reads, once each (ADR-0198
    /// Amendment 2): those its record, its structure, its folders and its
    /// files' versions are located in, and those its files' content is. Each
    /// object is taken from its winning live location, as a restore takes it
    /// (07 §3).
    /// </summary>
    /// <remarks>
    /// An object the catalogue locates nowhere names no blob, so the answer
    /// is never more than the catalogue knows. No class is given: a catalogue
    /// rebuilt from the index does not always know it, and the keyed store
    /// name is the blob's own either way.
    /// </remarks>
    /// <param name="snapshotId">The snapshot, ordinarily the set's newest.</param>
    public IReadOnlyList<ClosureBlob> ClosureOf(ReadOnlySpan<byte> snapshotId)
    {
        using var command = CreateCommand();
        command.CommandText = $"""
            {SnapshotFolders},
            {ContentSlots},
            needed(object_id) AS (
                SELECT object_id FROM snapshots WHERE snapshot_id = $snapshot
                UNION SELECT object_id FROM snapshot_structure WHERE snapshot_id = $snapshot
                UNION SELECT tree_id FROM folders
                UNION SELECT c.continuation_id FROM folders d CROSS JOIN tree_continuations c ON c.head_id = d.tree_id
                UNION SELECT t.object_id FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                    WHERE t.entry_kind <> $directory
                UNION SELECT {ContentAtSlot} FROM folders d CROSS JOIN folder_entries t ON t.tree_id = d.tree_id
                    {EachContent}
                    WHERE t.entry_kind <> $directory
            )
            SELECT n.object_id, l.blob_id, b.store_blob_key, l.generation, l.writer_id, l.sequence
            FROM needed n
            JOIN located l ON l.object_id = n.object_id
            LEFT JOIN blobs b ON b.blob_id = l.blob_id
            WHERE COALESCE(b.state, 1) <> 3;
            """;
        command.Parameters.AddWithValue("$snapshot", snapshotId.ToArray());
        command.Parameters.AddWithValue("$directory", (long)EntryKind.DirectoryPlaceholder);

        var winners = new Dictionary<ObjectId, (ClosureBlob Blob, ulong Generation, byte[] Writer, ulong Sequence)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var objectId = ObjectId.FromBytes((byte[])reader.GetValue(0));
                var blobBytes = (byte[])reader.GetValue(1);
                StoreBlobKey? storeKey = reader.IsDBNull(2) || ((byte[])reader.GetValue(2)).AsSpan().SequenceEqual(blobBytes)
                    ? null
                    : StoreBlobKey.FromBytes((byte[])reader.GetValue(2));
                var candidate = (
                    Blob: new ClosureBlob(BlobId.FromBytes(blobBytes), storeKey),
                    Generation: (ulong)reader.GetInt64(3),
                    Writer: (byte[])reader.GetValue(4),
                    Sequence: (ulong)reader.GetInt64(5));
                if (!winners.TryGetValue(objectId, out var standing)
                    || Outranks(
                        (candidate.Generation, candidate.Writer, candidate.Sequence),
                        (standing.Generation, standing.Writer, standing.Sequence)))
                {
                    winners[objectId] = candidate;
                }
            }
        }

        var seen = new HashSet<BlobId>();
        var blobs = new List<ClosureBlob>();
        foreach (var (blob, _, _, _) in winners.Values)
        {
            if (seen.Add(blob.BlobId))
            {
                blobs.Add(blob);
            }
        }

        return blobs;
    }

    /// <summary>
    /// Whether one location outranks another by 07 §3's order: the later
    /// generation, then the writer whose id sorts higher, then the later
    /// sequence.
    /// </summary>
    private static bool Outranks(
        (ulong Generation, byte[] Writer, ulong Sequence) candidate,
        (ulong Generation, byte[] Writer, ulong Sequence) standing) =>
        candidate.Generation != standing.Generation
            ? candidate.Generation > standing.Generation
            : candidate.Writer.AsSpan().SequenceCompareTo(standing.Writer) is var order && order != 0
                ? order > 0
                : candidate.Sequence > standing.Sequence;

    /// <summary>
    /// Whether a location ranked <paramref name="generation"/>,
    /// <paramref name="writer"/>, <paramref name="sequence"/> outranks one a
    /// lookup already holds, by the 07 §3 order, its writer compared as the
    /// row holds it.
    /// </summary>
    private static bool Outranks(
        ulong generation,
        ReadOnlySpan<byte> writer,
        ulong sequence,
        ulong standingGeneration,
        WriterId standingWriter,
        ulong standingSequence)
    {
        if (generation != standingGeneration)
        {
            return generation > standingGeneration;
        }

        Span<byte> standing = stackalloc byte[WriterId.Size];
        standingWriter.CopyTo(standing);
        var order = writer.SequenceCompareTo(standing);
        return order != 0 ? order > 0 : sequence > standingSequence;
    }

    private static CatalogueTreeEntry ReadTreeEntry(SqliteDataReader reader) => new(
        reader.GetString(0),
        (EntryKind)reader.GetInt64(1),
        ObjectId.FromBytes((byte[])reader.GetValue(2)),
        reader.IsDBNull(3) ? null : (ulong)reader.GetInt64(3),
        reader.IsDBNull(4) ? null : (ulong)reader.GetInt64(4),
        reader.IsDBNull(5) ? null : unchecked((ulong)reader.GetInt64(5)),
        reader.IsDBNull(6) ? null : unchecked((ulong)reader.GetInt64(6)),
        !reader.IsDBNull(7) && reader.GetInt64(7) > 0,
        reader.IsDBNull(8) ? null : (byte[])reader.GetValue(8));

    /// <summary>Records a snapshot's projection with its signature verdict (1 verified, 2 failed, 3 unverified).</summary>
    public void RecordSnapshot(
        ReadOnlySpan<byte> snapshotId,
        ReadOnlySpan<byte> deviceId,
        ReadOnlySpan<byte> backupSetId,
        ObjectId objectId,
        ObjectId rootTree,
        ulong publicationGeneration,
        byte captureStatus,
        int signatureState,
        ulong capturedAt = 0,
        byte consistencyMethod = 1,
        long? observedClockSkewMs = null)
    {
        _lastFolder = null;
        using var command = CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO snapshots
                (snapshot_id, device_id, backup_set_id, object_id, root_tree, publication_generation, capture_status, signature_state, captured_at, consistency_method, observed_clock_skew_ms)
            VALUES ($id, $device, $set, $object, $root, $generation, $status, $signature, $captured, $consistency, $skew);
            """;
        command.Parameters.AddWithValue("$id", snapshotId.ToArray());
        command.Parameters.AddWithValue("$device", deviceId.ToArray());
        command.Parameters.AddWithValue("$set", backupSetId.ToArray());
        command.Parameters.AddWithValue("$object", objectId.ToArray());
        command.Parameters.AddWithValue("$root", rootTree.ToArray());
        command.Parameters.AddWithValue("$generation", (long)publicationGeneration);
        command.Parameters.AddWithValue("$status", captureStatus);
        command.Parameters.AddWithValue("$signature", signatureState);
        command.Parameters.AddWithValue("$captured", (long)capturedAt);
        command.Parameters.AddWithValue("$consistency", consistencyMethod);
        command.Parameters.AddWithValue("$skew", observedClockSkewMs is { } skew ? skew : DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Records a damage finding (FR-MAN-011) unless the catalogue holds it
    /// already, with the same kind, object, blob and detail (ADR-0208).
    /// </summary>
    /// <returns>Whether the catalogue did not already hold it.</returns>
    public bool RecordFinding(DamageFinding finding, ObjectId? objectId = null, BlobId? blobId = null)
    {
        ThrowHelper.ThrowIfNull(finding);

        using var command = CreateCommand();
        command.Transaction = _batch;
        command.CommandText = """
            INSERT OR IGNORE INTO damage_findings (kind, object_id, blob_id, detail, fingerprint)
            VALUES ($kind, $object, $blob, $detail, $fingerprint);
            """;
        command.Parameters.AddWithValue("$kind", (int)finding.Kind);
        command.Parameters.AddWithValue("$object", objectId is { } o ? o.ToArray() : DBNull.Value);
        command.Parameters.AddWithValue("$blob", blobId is { } b ? b.ToArray() : DBNull.Value);
        command.Parameters.AddWithValue("$detail", finding.Detail);
        command.Parameters.AddWithValue("$fingerprint", FingerprintOf(finding, objectId, blobId));
        if (command.ExecuteNonQuery() == 0)
        {
            return false;
        }

        // Every finding funnels through here — live projection, checkpoint
        // rebuild and the forensic walk alike — so one call site covers all
        // three rather than three that can drift apart.
        Log.DamageFound(_log, finding.Kind, finding.Detail);
        return true;
    }

    /// <summary>
    /// What tells one finding from another: its kind, whether it names an
    /// object and a blob and which, and its detail, each part framed so that
    /// no two findings encode alike.
    /// </summary>
    private static byte[] FingerprintOf(DamageFinding finding, ObjectId? objectId, BlobId? blobId)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<byte> kind = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(kind, (int)finding.Kind);
        hash.AppendData(kind);
        hash.AppendData(objectId is { } o ? [1, .. o.ToArray()] : [0]);
        hash.AppendData(blobId is { } b ? [1, .. b.ToArray()] : [0]);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(finding.Detail));
        return hash.GetHashAndReset().AsSpan(0, 16).ToArray();
    }

    /// <summary>Every recorded finding, in insertion order.</summary>
    public IReadOnlyList<DamageFinding> Findings()
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT kind, detail FROM damage_findings ORDER BY id;";

        var findings = new List<DamageFinding>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            findings.Add(new DamageFinding((DamageKind)reader.GetInt32(0), reader.GetString(1)));
        }

        return findings;
    }

    /// <summary>
    /// Resolves the winning location for an object — the NFR-PERF-004/010
    /// lookup path, honouring 07 §3 in SQL: highest generation, then writer
    /// bytes, then sequence, with deleted-blob winners excluded and reported
    /// (rule 3).
    /// </summary>
    public ResolvedLocation? ResolveLocation(ObjectId objectId)
    {
        // The raw winner includes deleted blobs, to detect the rule-3 case;
        // both are ranked from the one set of rows.
        var (raw, live) = QueryWinners(objectId);
        if (raw is null)
        {
            return null;
        }

        if (live is null || !raw.BlobId.Equals(live.BlobId))
        {
            RecordFinding(new DamageFinding(
                DamageKind.MissingBlob,
                Strings.FormatCatalogue_DeletedWinner(objectId, raw.BlobId)));
        }

        return live;
    }

    /// <summary>
    /// The location <see cref="ResolveLocation"/> resolves
    /// <paramref name="objectId"/> to, without the rule-3 finding it records.
    /// </summary>
    /// <remarks>
    /// For a writer asking whether an entry it has yet to publish would
    /// outrank the one that holds an object (ADR-0017 Amendment 2). That is
    /// asked of records whose resolution the same pass has already read
    /// through <see cref="ResolveLocation"/>, and a second finding for one
    /// damaged entry would report it twice.
    /// </remarks>
    public ResolvedLocation? WinningLocation(ObjectId objectId) => QueryWinners(objectId).Live;

    /// <summary>
    /// Every location of <paramref name="objectId"/> whose blob is not known
    /// deleted: each copy of it, not only the one
    /// <see cref="ResolveLocation"/> resolves to.
    /// </summary>
    /// <remarks>
    /// For a destination's keep-set, which must keep every blob that holds
    /// what it keeps, as it cannot know which copy a later read will take
    /// (ADR-0232 §3). Empty where nothing places the object, which a caller
    /// must read as "not known", never as "held nowhere".
    /// </remarks>
    public IReadOnlyList<ResolvedLocation> LiveLocations(ObjectId objectId)
    {
        var command = Held(
            """
            SELECT n.blob_id,
                   CASE WHEN b.store_blob_key = b.blob_id THEN NULL ELSE b.store_blob_key END,
                   l.physical_offset, l.stored_length,
                   l.compression_profile, l.encryption_profile, l.generation,
                   (SELECT writer_id FROM location_writers WHERE writer_ref = l.writer_ref), l.sequence,
                   CASE WHEN b.blob_class = 0 THEN NULL ELSE b.key_generation END
            FROM object_locations l
            JOIN location_blobs n ON n.blob_ref = l.blob_ref
            LEFT JOIN blobs b ON b.blob_id = n.blob_id
            WHERE l.object_id = $object AND COALESCE(b.state, 1) <> 3;
            """,
            _batch,
            "$object");
        command.Parameters["$object"].Value = objectId.ToArray();

        var locations = new List<ResolvedLocation>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            locations.Add(new ResolvedLocation(
                BlobId.FromBytes((byte[])reader.GetValue(0)),
                reader.IsDBNull(1) ? null : StoreBlobKey.FromBytes((byte[])reader.GetValue(1)),
                (ulong)reader.GetInt64(2),
                (uint)reader.GetInt64(3),
                (ushort)reader.GetInt64(4),
                (ushort)reader.GetInt64(5),
                (ulong)reader.GetInt64(6),
                WriterId.FromBytes((byte[])reader.GetValue(7)),
                (ulong)reader.GetInt64(8),
                reader.IsDBNull(9) ? null : new KeyGeneration((uint)reader.GetInt64(9))));
        }

        return locations;
    }

    /// <summary>
    /// Whether any live index entry locates <paramref name="objectId"/> —
    /// the segment-reuse test (NFR-PERF-010). Keyed by object identifier
    /// rather than content identifier so the answer survives a catalogue
    /// rebuild: locations come from durable deltas, while content mappings
    /// are catalogue-domain and lost with the file (02 §2).
    /// </summary>
    public bool HasLocation(ObjectId objectId)
    {
        var started = Stopwatch.GetTimestamp();
        using var command = CreateCommand();
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM object_locations l
                JOIN location_blobs n ON n.blob_ref = l.blob_ref
                LEFT JOIN blobs b ON b.blob_id = n.blob_id
                WHERE l.object_id = $object AND COALESCE(b.state, 1) <> 3
            );
            """;
        command.Parameters.AddWithValue("$object", objectId.ToArray());
        var exists = (long)command.ExecuteScalar()! > 0;
        EngineDiagnostics.CatalogueLookupDuration.Record(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        return exists;
    }

    /// <summary>
    /// Whether a live index entry that <paramref name="writerId"/> published
    /// locates <paramref name="objectId"/>: the writer's own copy, whether or
    /// not it is the one the 07 §3 order picks.
    /// </summary>
    /// <remarks>
    /// Live as <see cref="HasLocation"/> counts it, so a copy whose blob is
    /// known deleted is no copy. Keyed by the entry's <c>writer_id</c>, which a
    /// rebuild recovers, so the answer survives losing the catalogue.
    /// </remarks>
    public bool HasLocationBy(ObjectId objectId, WriterId writerId)
    {
        var started = Stopwatch.GetTimestamp();

        // Bound by position, as the reuse candidate it follows is.
        var statement = _heldBy ??= Prepare(
            """
            SELECT EXISTS (
                SELECT 1 FROM object_locations l
                JOIN location_blobs n ON n.blob_ref = l.blob_ref
                LEFT JOIN blobs b ON b.blob_id = n.blob_id
                WHERE l.object_id = ?1
                  AND l.writer_ref = (SELECT writer_ref FROM location_writers WHERE writer_id = ?2)
                  AND COALESCE(b.state, 1) <> 3
            );
            """);
        Span<byte> id = stackalloc byte[ObjectId.Size];
        objectId.CopyTo(id);
        Span<byte> writer = stackalloc byte[WriterId.Size];
        writerId.CopyTo(writer);
        statement.Bind(1, id);
        statement.Bind(2, writer);
        bool exists;
        try
        {
            exists = statement.Next() && statement.Int64(0) > 0;
        }
        finally
        {
            statement.Reset();
        }
        EngineDiagnostics.CatalogueLookupDuration.Record(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        return exists;
    }

    /// <summary>
    /// The reuse candidate for <paramref name="objectId"/>, or
    /// <see langword="null"/> when no live index entry locates it — the
    /// trust-domain-aware form of <see cref="HasLocation"/> (ADR-0006;
    /// specification 09 §5).
    /// </summary>
    /// <remarks>
    /// The winner is chosen by the 07 §3 precedence order, the same order
    /// <see cref="ResolveLocation"/> uses, so the writer reported here is the
    /// writer of the entry a read would resolve to. No damage finding, and
    /// the query is held for the catalogue's life: a publish asks this for
    /// every segment and manifest it writes, on the NFR-PERF-010 path
    /// (ADR-0211 Amendment 1).
    /// </remarks>
    public ReuseCandidate? FindReuseCandidate(ObjectId objectId)
    {
        var started = Stopwatch.GetTimestamp();
        // Bound by position: a publish asks this of every segment and
        // manifest it writes (ADR-0211 Amendment 3).
        var statement = _findReuse ??= Prepare(
            """
            SELECT l.generation, (SELECT writer_id FROM location_writers WHERE writer_ref = l.writer_ref), l.sequence,
                   EXISTS (SELECT 1 FROM verified_objects v WHERE v.object_id = l.object_id)
            FROM object_locations l
            JOIN location_blobs n ON n.blob_ref = l.blob_ref
            LEFT JOIN blobs b ON b.blob_id = n.blob_id
            WHERE l.object_id = ?1 AND COALESCE(b.state, 1) <> 3;
            """);
        Span<byte> id = stackalloc byte[ObjectId.Size];
        objectId.CopyTo(id);
        statement.Bind(1, id);

        // Ranked here, by the 07 §3 order: an ORDER BY on the writer's id,
        // which a location holds by number, sorts on every lookup.
        ReuseCandidate? candidate = null;
        (ulong Generation, WriterId Writer, ulong Sequence) standing = default;
        try
        {
            while (statement.Next())
            {
                var generation = (ulong)statement.Int64(0);
                var writer = statement.Bytes(1);
                var sequence = (ulong)statement.Int64(2);
                if (candidate is null || Outranks(generation, writer, sequence, standing.Generation, standing.Writer, standing.Sequence))
                {
                    standing = (generation, WriterId.FromBytes(writer), sequence);
                    candidate = new ReuseCandidate(standing.Writer, statement.Int64(3) > 0);
                }
            }
        }
        finally
        {
            statement.Reset();
        }

        EngineDiagnostics.CatalogueLookupDuration.Record(Stopwatch.GetElapsedTime(started).TotalMicroseconds);
        return candidate;
    }

    /// <summary>
    /// Remembers that <paramref name="objectId"/> was fetched, decrypted, and
    /// confirmed, so the next reuse does not pay for the read again.
    /// </summary>
    /// <remarks>
    /// Idempotent, because two segments in flight can verify the same object
    /// at once. Not restored by a rebuild — see <see cref="CatalogueSchema"/>.
    /// </remarks>
    public void RecordVerified(ObjectId objectId)
    {
        var statement = _recordVerified ??= Prepare("INSERT OR IGNORE INTO verified_objects (object_id) VALUES (?1);");
        Span<byte> id = stackalloc byte[ObjectId.Size];
        objectId.CopyTo(id);
        statement.Bind(1, id);
        statement.Execute();
    }

    /// <summary>
    /// The data blobs the placement hint part at <paramref name="storeKey"/>
    /// names, as <see cref="RecordPlacementPart"/> kept them, or null when
    /// the catalogue has not been told (FR-GC-015).
    /// </summary>
    /// <param name="storeKey">The part's store key.</param>
    /// <returns>The blobs, or null.</returns>
    public IReadOnlyList<BlobId>? PlacementPartBlobs(string storeKey)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT blob_ids FROM placement_parts WHERE store_key = $key;";
        command.Parameters.AddWithValue("$key", storeKey);
        if (command.ExecuteScalar() is not byte[] packed)
        {
            return null;
        }

        var blobs = new BlobId[packed.Length / BlobId.Size];
        for (var index = 0; index < blobs.Length; index++)
        {
            blobs[index] = BlobId.FromBytes(packed.AsSpan(index * BlobId.Size, BlobId.Size));
        }

        return blobs;
    }

    /// <summary>
    /// Keeps the data blobs the placement hint part at
    /// <paramref name="storeKey"/> names. A part is never rewritten, so a
    /// second call for one key changes nothing.
    /// </summary>
    /// <param name="storeKey">The part's store key.</param>
    /// <param name="blobs">The blobs its placements name.</param>
    public void RecordPlacementPart(string storeKey, IReadOnlyCollection<BlobId> blobs)
    {
        ThrowHelper.ThrowIfNull(blobs);

        var packed = new byte[blobs.Count * BlobId.Size];
        var offset = 0;
        foreach (var blob in blobs)
        {
            blob.CopyTo(packed.AsSpan(offset, BlobId.Size));
            offset += BlobId.Size;
        }

        using var command = CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO placement_parts (store_key, blob_ids) VALUES ($key, $blobs);";
        command.Parameters.AddWithValue("$key", storeKey);
        command.Parameters.AddWithValue("$blobs", packed);
        command.ExecuteNonQuery();
    }

    /// <summary>Forgets the placement hint part at <paramref name="storeKey"/>, once it has been collected.</summary>
    /// <param name="storeKey">The part's store key.</param>
    public void ForgetPlacementPart(string storeKey)
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM placement_parts WHERE store_key = $key;";
        command.Parameters.AddWithValue("$key", storeKey);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// The version <see cref="RecordIdentityPackWitness"/> last kept for the
    /// source-identity pack at <paramref name="storeKey"/>, or null when it
    /// has kept none (FR-GC-016).
    /// </summary>
    /// <param name="storeKey">The pack's store key.</param>
    /// <returns>The witness, or null.</returns>
    public ObjectId? IdentityPackWitness(string storeKey)
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT object_id FROM identity_pack_witnesses WHERE store_key = $key;";
        command.Parameters.AddWithValue("$key", storeKey);
        return command.ExecuteScalar() is byte[] { Length: ObjectId.Size } witness
            ? ObjectId.FromBytes(witness)
            : null;
    }

    /// <summary>
    /// Keeps <paramref name="witness"/>, a version the pack at
    /// <paramref name="storeKey"/> names that is still held, in place of any
    /// witness kept for it before.
    /// </summary>
    /// <param name="storeKey">The pack's store key.</param>
    /// <param name="witness">The held version.</param>
    public void RecordIdentityPackWitness(string storeKey, ObjectId witness)
    {
        using var command = CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO identity_pack_witnesses (store_key, object_id) VALUES ($key, $witness);";
        command.Parameters.AddWithValue("$key", storeKey);
        command.Parameters.AddWithValue("$witness", witness.ToArray());
        command.ExecuteNonQuery();
    }

    /// <summary>Forgets the witness of the pack at <paramref name="storeKey"/>, once the pack has been collected.</summary>
    /// <param name="storeKey">The pack's store key.</param>
    public void ForgetIdentityPackWitness(string storeKey)
    {
        using var command = CreateCommand();
        command.CommandText = "DELETE FROM identity_pack_witnesses WHERE store_key = $key;";
        command.Parameters.AddWithValue("$key", storeKey);
        command.ExecuteNonQuery();
    }

    /// <summary>The number of applied deltas — the idempotence ledger's size.</summary>
    public long AppliedDeltaCount()
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM index_deltas;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// The highest index generation any applied delta carries, or zero when
    /// none carries one (07 §2.4): what a format-4 writer publishes one
    /// above.
    /// </summary>
    public ulong MaxIndexGeneration()
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(index_generation), 0) FROM index_deltas;";
        return (ulong)(long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// The 07 §3 winner among every location of <paramref name="objectId"/>,
    /// and among those whose blob is not deleted, from one query held for
    /// the catalogue's life: a restore asks this once for every record it
    /// reads (ADR-0227).
    /// </summary>
    private (ResolvedLocation? Raw, ResolvedLocation? Live) QueryWinners(ObjectId objectId)
    {
        // Bound by position: a restore asks this of every record it reads,
        // one at a time (ADR-0211 Amendment 3).
        var statement = _queryWinners ??= Prepare(
            """
            SELECT n.blob_id,
                   CASE WHEN b.store_blob_key = b.blob_id THEN NULL ELSE b.store_blob_key END,
                   l.physical_offset, l.stored_length,
                   l.compression_profile, l.encryption_profile, l.generation,
                   (SELECT writer_id FROM location_writers WHERE writer_ref = l.writer_ref), l.sequence,
                   CASE WHEN b.blob_class = 0 THEN NULL ELSE b.key_generation END,
                   COALESCE(b.state, 1) = 3
            FROM object_locations l
            JOIN location_blobs n ON n.blob_ref = l.blob_ref
            LEFT JOIN blobs b ON b.blob_id = n.blob_id
            WHERE l.object_id = ?1;
            """);
        Span<byte> id = stackalloc byte[ObjectId.Size];
        objectId.CopyTo(id);
        statement.Bind(1, id);

        // Ranked here, by the 07 §3 order: an ORDER BY on the writer's id,
        // which a location holds by number, sorts on every lookup.
        ResolvedLocation? raw = null;
        ResolvedLocation? live = null;
        try
        {
            while (statement.Next())
            {
                var generation = (ulong)statement.Int64(6);
                var writer = statement.Bytes(7);
                var sequence = (ulong)statement.Int64(8);
                var outranksRaw = raw is null || Outranks(generation, writer, sequence, raw.Generation, raw.WriterId, raw.Sequence);
                var outranksLive = statement.Int64(10) == 0
                    && (live is null || Outranks(generation, writer, sequence, live.Generation, live.WriterId, live.Sequence));
                if (!outranksRaw && !outranksLive)
                {
                    continue;
                }

                var location = new ResolvedLocation(
                    BlobId.FromBytes(statement.Bytes(0)),
                    statement.IsNull(1) ? null : StoreBlobKey.FromBytes(statement.Bytes(1)),
                    (ulong)statement.Int64(2),
                    (uint)statement.Int64(3),
                    (ushort)statement.Int64(4),
                    (ushort)statement.Int64(5),
                    generation,
                    WriterId.FromBytes(writer),
                    sequence,
                    statement.IsNull(9) ? null : new KeyGeneration((uint)statement.Int64(9)));

                if (outranksRaw)
                {
                    raw = location;
                }

                if (outranksLive)
                {
                    live = location;
                }
            }
        }
        finally
        {
            statement.Reset();
        }

        return (raw, live);
    }

    /// <summary>
    /// The number <paramref name="table"/> gives <paramref name="id"/>, a
    /// blob's or a writer's, numbering it first if it has none.
    /// </summary>
    private long Numbered(SqliteTransaction transaction, string table, string number, string column, byte[] id)
    {
        var insert = Held($"INSERT OR IGNORE INTO {table} ({column}) VALUES ($id);", transaction, "$id");
        insert.Parameters["$id"].Value = id;
        insert.ExecuteNonQuery();

        var select = Held($"SELECT {number} FROM {table} WHERE {column} = $id;", transaction, "$id");
        select.Parameters["$id"].Value = id;
        return (long)select.ExecuteScalar()!;
    }

    private void InsertLocation(IndexEntry entry, long blobRef, long writerRef, ulong generation, ulong sequence)
    {
        // Bound by position: a location is the one statement a delta runs for
        // each entry, on the projection a publish waits for after its walk
        // (ADR-0211 Amendment 2). It runs in the transaction ApplyDelta holds,
        // whose ledger row has taken the write lock, so no other writer can
        // keep it waiting.
        var statement = _insertLocation ??= Prepare(
            """
            INSERT OR IGNORE INTO object_locations
                (object_id, blob_ref, physical_offset, stored_length, compression_profile,
                 encryption_profile, entry_type, generation, writer_ref, sequence)
            VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10);
            """);
        Span<byte> objectId = stackalloc byte[ObjectId.Size];
        entry.ObjectId.CopyTo(objectId);
        statement.Bind(1, objectId);
        statement.Bind(2, blobRef);
        statement.Bind(3, (long)entry.PhysicalOffset);
        statement.Bind(4, entry.StoredLength);
        statement.Bind(5, entry.CompressionProfileValue);
        statement.Bind(6, entry.EncryptionProfileValue);
        statement.Bind(7, (long)entry.EntryType);
        statement.Bind(8, (long)generation);
        statement.Bind(9, writerRef);
        statement.Bind(10, (long)sequence);
        statement.Execute();
    }

    /// <summary>Prepares a statement bound by position, counted as every command made is (ADR-0211 §2).</summary>
    private PositionalStatement Prepare(string sql)
    {
        CommandsPrepared++;
        return new PositionalStatement(_connection, sql);
    }

    private static SqliteConnection Connect(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Unpooled. Microsoft.Data.Sqlite's pool marks a connection it hands
        // out active before it records who holds it, and a pool clear that
        // lands between the two disposes the connection under the caller
        // (ADR-0010 Amendment 3). An unpooled connection is in no pool for a
        // clear to reach, and lets go of its file when disposed.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        try
        {
            connection.Open();

            // WAL keeps every commit atomic and the file consistent through a
            // crash or a power loss; synchronous = NORMAL stops each commit
            // flushing the log to disk, so a power loss can take the newest
            // commits. That is the protection a cache gets (ADR-0010 Amendment 2):
            // it leaves the catalogue behind the store, which costs a rewrite,
            // never a restore. The default, FULL, flushes once for every row a
            // publication records, and a flush on Windows costs milliseconds.
            using var pragmas = connection.CreateCommand();
            pragmas.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;";
            pragmas.ExecuteNonQuery();

            return connection;
        }
        catch
        {
            // Released before anyone deletes the file, which Windows refuses
            // while a handle on it is open.
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Connects to the file at <paramref name="path"/>, or answers
    /// <see langword="null"/> when SQLite cannot read it as a database at all.
    /// </summary>
    private static SqliteConnection? ConnectUnlessUnreadable(string path)
    {
        try
        {
            return Connect(path);
        }
        catch (SqliteException exception) when (IsUnreadable(exception))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a connection failed on the file's contents rather than on
    /// access to it (ADR-0010 Amendment 6). Only the contents make the file
    /// the cache's to throw away: one busy or locked is held by another
    /// connection, and one that cannot be written is the operator's to fix,
    /// and deleting either would pull it from under whoever holds it. What a
    /// connection that was made then reads wrongly is
    /// <see cref="IsCompatible"/>'s to judge.
    /// </summary>
    internal static bool IsUnreadable(SqliteException exception) =>
        exception.SqliteErrorCode is SQLitePCL.raw.SQLITE_NOTADB or SQLitePCL.raw.SQLITE_CORRUPT;

    private static bool HasSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'catalogue_info';";
        return (long)command.ExecuteScalar()! > 0;
    }

    private static bool IsCompatible(SqliteConnection connection, RepositoryId repositoryId)
    {
        if (!HasSchema(connection))
        {
            return true; // empty file: initialise in place
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT key, value FROM catalogue_info WHERE key IN ('schema_version', 'repository_id');";

            string? version = null, repository = null;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(0) == "schema_version")
                {
                    version = reader.GetString(1);
                }
                else
                {
                    repository = reader.GetString(1);
                }
            }

            return version == CatalogueSchema.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && repository == Convert.ToHexStringLower(repositoryId.ToArray());
        }
        catch (SqliteException)
        {
            return false; // corrupt cache: rebuild
        }
    }

    /// <summary>
    /// The journal mode and synchronous level this connection runs with, as
    /// SQLite reports them: read back rather than assumed, because SQLite
    /// ignores a pragma it cannot honour instead of refusing it.
    /// </summary>
    internal (string JournalMode, long Synchronous) Durability()
    {
        using var command = CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        var journalMode = (string)command.ExecuteScalar()!;

        command.CommandText = "PRAGMA synchronous;";
        return (journalMode, (long)command.ExecuteScalar()!);
    }

    /// <summary>
    /// How many pages of its file this connection has read since it opened,
    /// because its cache did not hold them: what writing a table costs,
    /// counted rather than timed.
    /// </summary>
    internal long PagesRead()
    {
        _ = SQLitePCL.raw.sqlite3_db_status(_connection.Handle, SQLitePCL.raw.SQLITE_DBSTATUS_CACHE_MISS, out var misses, out _, 0);
        return misses;
    }

    /// <summary>
    /// How many pages this connection has asked SQLite's pager for since it
    /// opened, whether its cache held them or the file was read: what a
    /// lookup costs, counted rather than timed, so a search by key is told
    /// apart from a scan at any size.
    /// </summary>
    internal long PagesTouched()
    {
        _ = SQLitePCL.raw.sqlite3_db_status(_connection.Handle, SQLitePCL.raw.SQLITE_DBSTATUS_CACHE_HIT, out var hits, out _, 0);
        _ = SQLitePCL.raw.sqlite3_db_status(_connection.Handle, SQLitePCL.raw.SQLITE_DBSTATUS_CACHE_MISS, out var misses, out _, 0);
        return (long)hits + misses;
    }

    /// <summary>
    /// Opens a batch: until it is disposed, each file version's row, its
    /// contents and each finding recorded join one transaction, which
    /// commits every <see cref="VersionsPerBatchCommit"/> versions and as the
    /// batch ends, rather than once or twice for each. What a batch records
    /// is what the same calls record one at a time. Nothing else may be
    /// recorded while it is open.
    /// </summary>
    /// <param name="committed">
    /// Called after each of the batch's commits, between its transactions,
    /// once what it committed can be read: what a forensic walk waits for
    /// before it says it has walked what that commit covers (ADR-0209
    /// Amendment 1).
    /// </param>
    /// <exception cref="InvalidOperationException">A batch is already open.</exception>
    public IDisposable Batch(Action? committed = null)
    {
        if (_batch is not null)
        {
            throw new InvalidOperationException(Strings.Catalogue_BatchAlreadyOpen);
        }

        _batch = _connection.BeginTransaction();
        _batchedVersions = 0;
        _batchCommitted = committed;
        return new BatchScope(this);
    }

    /// <summary>
    /// Counts toward the open batch's next commit a file version its caller
    /// keeps elsewhere, so that the batch commits as often as it would had it
    /// recorded the version: a forensic walk keeps each version's row in its
    /// scan until the end (ADR-0218), and says it has walked what a commit
    /// covers as each commit ends.
    /// </summary>
    internal void CountBatchedVersion() => CommitAsTheBatchFills();

    private void CommitAsTheBatchFills()
    {
        if (_batch is null || ++_batchedVersions <= VersionsPerBatchCommit)
        {
            return;
        }

        _batch.Commit();
        _batch.Dispose();
        _batch = null;
        _batchCommitted?.Invoke();
        _batch = _connection.BeginTransaction();
        _batchedVersions = 1;
    }

    private void EndBatch()
    {
        if (_batch is { } batch)
        {
            _batch = null;
            batch.Commit();
            batch.Dispose();
            var committed = _batchCommitted;
            _batchCommitted = null;
            committed?.Invoke();
        }
    }

    private sealed class BatchScope(Catalogue catalogue) : IDisposable
    {
        public void Dispose() => catalogue.EndBatch();
    }

    /// <summary>The file this catalogue is kept in.</summary>
    internal string FilePath => _connection.DataSource;

    /// <summary>
    /// Another connection to the same file, which writes beside this one:
    /// SQLite lets one of them write at a time and shows each the other's
    /// commits (ADR-0010 Amendment 5). It neither checks nor recreates the
    /// file, which this connection has already done.
    /// </summary>
    public Catalogue Beside() => new(Connect(FilePath), _log);

    /// <summary>
    /// The token of the forensic scan this catalogue names, if a forensic
    /// rebuild into it is under way or was cut short (ADR-0209).
    /// </summary>
    internal string? ForensicScanBinding()
    {
        using var command = CreateCommand();
        command.CommandText = "SELECT value FROM catalogue_info WHERE key = 'forensic_scan';";
        return command.ExecuteScalar() as string;
    }

    /// <summary>Names the forensic scan running into this catalogue, or, given none, names none.</summary>
    internal void BindForensicScan(string? binding)
    {
        using var command = CreateCommand();
        command.CommandText = binding is null
            ? "DELETE FROM catalogue_info WHERE key = 'forensic_scan';"
            : "INSERT OR REPLACE INTO catalogue_info (key, value) VALUES ('forensic_scan', $binding);";
        if (binding is not null)
        {
            command.Parameters.AddWithValue("$binding", binding);
        }

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Makes every transaction this catalogue has committed durable, which a
    /// commit alone is not (ADR-0010 Amendment 2): a transaction committed
    /// with synchronous = FULL forces the write-ahead log to disk, and the
    /// log holds every commit before it.
    /// </summary>
    /// <remarks>
    /// A forensic scan checkpoints only once the footers it says it applied
    /// would survive a power loss here (ADR-0209). The catalogue names that
    /// scan while it runs, so there is always a row to write.
    /// </remarks>
    internal void Flush()
    {
        using var command = CreateCommand();
        command.CommandText = """
            PRAGMA synchronous = FULL;
            UPDATE catalogue_info SET value = value WHERE key = 'forensic_scan';
            PRAGMA synchronous = NORMAL;
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Counts the transactions this connection commits until disposed, an
    /// autocommitted statement's among them: what a batch saves, counted
    /// rather than timed.
    /// </summary>
    internal CommitCounter CountCommits() => new(_connection.Handle!);

    /// <summary>
    /// Counts the statements this catalogue runs while the counter is held,
    /// through SQLite's trace, which is called as each begins to run.
    /// </summary>
    internal StatementCounter CountStatements() => new(_connection.Handle!);

    /// <summary>The statements a connection ran while it was counted.</summary>
    internal sealed class StatementCounter : IDisposable
    {
        private readonly SQLitePCL.sqlite3 _handle;
        private long _statements;

        public StatementCounter(SQLitePCL.sqlite3 handle)
        {
            _handle = handle;
            SQLitePCL.raw.sqlite3_trace(handle, (SQLitePCL.strdelegate_trace)((_, _) => Interlocked.Increment(ref _statements)), null);
        }

        public long Statements => Interlocked.Read(ref _statements);

        public void Dispose() => SQLitePCL.raw.sqlite3_trace(_handle, (SQLitePCL.strdelegate_trace?)null, null);
    }

    /// <summary>The commits a connection made while it was counted.</summary>
    internal sealed class CommitCounter : IDisposable
    {
        private readonly SQLitePCL.sqlite3 _handle;
        private long _commits;

        public CommitCounter(SQLitePCL.sqlite3 handle)
        {
            _handle = handle;
            SQLitePCL.raw.sqlite3_commit_hook(handle, _ => { Interlocked.Increment(ref _commits); return 0; }, null);
        }

        public long Commits => Interlocked.Read(ref _commits);

        public void Dispose() => SQLitePCL.raw.sqlite3_commit_hook(_handle, null, null);
    }

    private SqliteCommand CreateCommand()
    {
        CommandsPrepared++;
        return _connection.CreateCommand();
    }

    /// <summary>
    /// The command held for <paramref name="sql"/>, made with
    /// <paramref name="parameters"/> the first time it is asked for, and
    /// joined to <paramref name="transaction"/> each time. A caller sets its
    /// parameters' values and does not dispose it.
    /// </summary>
    private SqliteCommand Held(string sql, SqliteTransaction? transaction, params ReadOnlySpan<string> parameters)
    {
        if (!_held.TryGetValue(sql, out var command))
        {
            command = CreateCommand();
            command.CommandText = sql;
            foreach (var name in parameters)
            {
                command.Parameters.Add(new SqliteParameter { ParameterName = name });
            }

            _held.Add(sql, command);
        }

        command.Transaction = transaction;
        return command;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        EndBatch();
        foreach (var command in _held.Values)
        {
            command.Dispose();
        }

        _held.Clear();
        _insertLocation?.Dispose();
        _queryWinners?.Dispose();
        _findReuse?.Dispose();
        _heldBy?.Dispose();
        _recordVerified?.Dispose();

        // Connection pooling keeps the file handle alive past Dispose, and
        // Windows cannot delete an open file — but a disposed catalogue
        // must be deletable: it is a cache, and drop-and-rebuild is its
        // whole lifecycle. Open() already clears pools before its own
        // rebuild delete; Dispose owes the same release.
        SqliteConnection.ClearPool(_connection);
        _connection.Dispose();
    }
}
