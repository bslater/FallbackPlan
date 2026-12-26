using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Catalogue.Resources;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using Microsoft.Data.Sqlite;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>
/// A forensic rebuild's own state: the trees its walk has walked, what its
/// scan has found and where, what its walk still needs, what its footers
/// locate until it writes them into the catalogue, and how far it has got. It is kept in a file beside the catalogue, so that a rebuild cut
/// short resumes from its last checkpoint rather than from the first blob
/// (ADR-0209), and so that none of it costs memory that grows with the
/// repository (ADR-0207).
/// </summary>
/// <remarks>
/// <para>
/// A checkpoint says how far the rebuild has got only once what it wrote to
/// the catalogue would survive a power loss, so the scan never claims a
/// footer, or a tree walked, the catalogue could lose. A walk checkpoints
/// as the catalogue commits each batch of what it records. The scan's own commits need no such
/// care: one lost puts the rebuild back to an earlier checkpoint, and
/// applying a footer again records nothing twice.
/// </para>
/// <para>
/// The scan is bound to the catalogue it runs into, by a token the
/// catalogue holds while the scan does, and to its target. A catalogue
/// created since, one whose source a backup or a finished rebuild has set
/// since, or a rebuild for another target, starts the scan over.
/// </para>
/// </remarks>
internal sealed class ForensicScan : IDisposable
{
    /// <summary>The scan's file is the catalogue's with this after it.</summary>
    internal const string Suffix = ".forensic";

    /// <summary>
    /// How this build lays out a scan's file, which the file states. A file
    /// another layout wrote is started over rather than resumed: one an
    /// earlier build wrote says where a record is by its blob alone
    /// (ADR-0214), keeps no mark of the versions its walk has recorded
    /// (ADR-0215), keeps none of what its footers located, having written
    /// each into the catalogue as it read it (ADR-0216), keeps what its
    /// walk needs by identifier as the walk notes it (ADR-0217), keeps none
    /// of the file versions its walk read, having recorded each in the
    /// catalogue as it read it (ADR-0218), keeps what its metadata
    /// footers found by identifier as each is read (ADR-0219), or keeps no
    /// blobs its placement hints named and no stage for reading them
    /// (ADR-0240).
    /// </summary>
    internal const int Layout = 7;

    private readonly SqliteConnection _connection;
    private readonly Catalogue _catalogue;
    private readonly string _path;
    private readonly int _footersPerCheckpoint;
    private readonly int _writesPerCommit;
    private SqliteTransaction _open;

    // The commands run for each version the walk reads or each record a
    // footer names, held for the scan's life so each is prepared once.
    private readonly Dictionary<string, SqliteCommand> _held = new(StringComparer.Ordinal);
    private int _footersSinceCheckpoint;
    private int _writesSinceCommit;
    private bool _completed;

    /// <summary>Where a rebuild is: which of its stages, in order.</summary>
    internal enum Stage
    {
        /// <summary>Reading the metadata blobs' footers.</summary>
        MetadataFooters = 0,

        /// <summary>Walking the snapshots through the records those footers name.</summary>
        Walk = 1,

        /// <summary>
        /// Reading the placement hints for the blobs that hold what the walk
        /// needs (ADR-0240). A stage cut short is read again whole.
        /// </summary>
        Hints = 2,

        /// <summary>Reading the footers of the blobs the hints named, in key order.</summary>
        HintedFooters = 3,

        /// <summary>Reading the data blobs' footers, in the order the store lists them.</summary>
        DataFooters = 4,

        /// <summary>Writing what every footer read located into the catalogue, in key order.</summary>
        Locations = 5,
    }

    /// <summary>What a rebuild has counted so far.</summary>
    internal readonly record struct Counts(long MetadataBlobs, long DataBlobs, long RecordsIndexed, long FindingsMet);

    /// <summary>
    /// Where the scan found a record: the blob, by the number the scan gave
    /// it, and the entry its footer's table holds for the record; and
    /// whether the walk has recorded it, as a file version.
    /// </summary>
    internal readonly record struct Found(long Blob, RecordTableEntry Entry, bool Walked = false);

    /// <summary>
    /// What a record of a blob the scan found is read with but where it is:
    /// the blob's identity and length, and its envelope as the footer it
    /// authenticated was read with.
    /// </summary>
    internal readonly record struct Framing(BlobId BlobId, long Length, byte[] Envelope);

    private ForensicScan(
        Catalogue catalogue, SqliteConnection connection, string path, int footersPerCheckpoint, int writesPerCommit, long pageCacheBytes, bool resumed)
    {
        if (pageCacheBytes > 0)
        {
            SqlitePageCache.Set(connection, pageCacheBytes);
        }

        _catalogue = catalogue;
        _connection = connection;
        _path = path;
        _footersPerCheckpoint = footersPerCheckpoint;
        _writesPerCommit = writesPerCommit;
        Resumed = resumed;
        _open = connection.BeginTransaction();
    }

    /// <summary>The stage the rebuild resumes at, or is in.</summary>
    public Stage At { get; private set; }

    /// <summary>The key of the last footer applied in this stage, which its listing resumes after.</summary>
    public string? ResumeAfter { get; private set; }

    /// <summary>Whether this scan resumes one cut short.</summary>
    public bool Resumed { get; }

    /// <summary>Whether the walk found what its target names, once it has walked.</summary>
    public bool TargetFound { get; private set; }

    /// <summary>What the rebuild has counted, as of its last checkpoint and since.</summary>
    public Counts Counted { get; private set; }

    /// <summary>
    /// Resumes the scan a rebuild into <paramref name="catalogue"/> for
    /// <paramref name="scope"/> was cut short in, or begins one. The scan
    /// commits what it writes every <paramref name="writesPerCommit"/> rows
    /// between checkpoints, so that one transaction stays bounded.
    /// </summary>
    public static ForensicScan Begin(
        Catalogue catalogue, string scope, int footersPerCheckpoint, int writesPerCommit, long pageCacheBytes = 0)
    {
        var path = catalogue.FilePath + Suffix;
        if (catalogue.ForensicScanBinding() is { } binding
            && TryResume(catalogue, path, binding, scope, footersPerCheckpoint, writesPerCommit, pageCacheBytes) is { } resumed)
        {
            return resumed;
        }

        Delete(path);

        // The catalogue names the scan before the scan exists, so a scan file
        // is never taken for one the catalogue did not name.
        var fresh = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        catalogue.BindForensicScan(fresh);

        var connection = Connect(path);
        using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE progress (
                    only           INTEGER PRIMARY KEY CHECK (only = 1),
                    binding        TEXT NOT NULL,
                    scope          TEXT NOT NULL,
                    stage          INTEGER NOT NULL,
                    resume_after   TEXT,
                    target_found   INTEGER NOT NULL,
                    metadata_blobs INTEGER NOT NULL,
                    data_blobs     INTEGER NOT NULL,
                    records        INTEGER NOT NULL,
                    findings       INTEGER NOT NULL
                );
                CREATE TABLE walked_trees (tree_id BLOB PRIMARY KEY) WITHOUT ROWID;
                CREATE TABLE scan_blobs (
                    number   INTEGER PRIMARY KEY,
                    blob_id  BLOB NOT NULL UNIQUE,
                    length   INTEGER NOT NULL,
                    envelope BLOB NOT NULL
                );
                CREATE TABLE scan_found (
                    object_id       BLOB PRIMARY KEY,
                    blob            INTEGER NOT NULL,
                    physical_offset INTEGER NOT NULL,
                    stored_length   INTEGER NOT NULL,
                    ordinal         INTEGER NOT NULL,
                    logical_length  INTEGER NOT NULL,
                    object_type     INTEGER NOT NULL,
                    compression     INTEGER NOT NULL,
                    encryption      INTEGER NOT NULL
                ) WITHOUT ROWID;
                CREATE TABLE scan_seen (
                    object_id       BLOB NOT NULL,
                    blob            INTEGER NOT NULL,
                    physical_offset INTEGER NOT NULL,
                    stored_length   INTEGER NOT NULL,
                    ordinal         INTEGER NOT NULL,
                    logical_length  INTEGER NOT NULL,
                    object_type     INTEGER NOT NULL,
                    compression     INTEGER NOT NULL,
                    encryption      INTEGER NOT NULL
                );
                CREATE TABLE walked_versions (
                    blob            INTEGER NOT NULL,
                    physical_offset INTEGER NOT NULL,
                    PRIMARY KEY (blob, physical_offset)
                ) WITHOUT ROWID;
                CREATE TABLE scan_needed (object_id BLOB PRIMARY KEY) WITHOUT ROWID;
                CREATE TABLE scan_hinted (
                    store_key TEXT PRIMARY KEY,
                    length    INTEGER NOT NULL,
                    read      INTEGER NOT NULL
                ) WITHOUT ROWID;
                CREATE TABLE scan_wanted (object_id BLOB NOT NULL);
                CREATE TABLE scan_deltas (
                    number     INTEGER PRIMARY KEY,
                    delta_id   BLOB NOT NULL UNIQUE,
                    writer_id  BLOB NOT NULL,
                    sequence   INTEGER NOT NULL,
                    generation INTEGER NOT NULL,
                    rank       INTEGER NOT NULL,
                    blob_id    BLOB,
                    blob_ref   INTEGER,
                    writer_ref INTEGER
                );
                CREATE TABLE scan_locations (
                    delta           INTEGER NOT NULL,
                    object_id       BLOB NOT NULL,
                    physical_offset INTEGER NOT NULL,
                    stored_length   INTEGER NOT NULL,
                    compression     INTEGER NOT NULL,
                    encryption      INTEGER NOT NULL
                );
                CREATE TABLE scan_versions (
                    object_id             BLOB NOT NULL,
                    logical_length        INTEGER NOT NULL,
                    modified_at           INTEGER,
                    has_alternate_streams INTEGER NOT NULL,
                    metadata_digest       BLOB
                );
                CREATE TABLE scan_contents (
                    version_id BLOB NOT NULL,
                    contents   BLOB NOT NULL
                );
                INSERT INTO progress VALUES (1, $binding, $scope, 0, NULL, 0, 0, 0, 0, 0);
                """ + $"PRAGMA user_version = {Layout};";
            create.Parameters.AddWithValue("$binding", fresh);
            create.Parameters.AddWithValue("$scope", scope);
            create.ExecuteNonQuery();
        }

        return new ForensicScan(catalogue, connection, path, footersPerCheckpoint, writesPerCommit, pageCacheBytes, resumed: false);
    }

    private static ForensicScan? TryResume(
        Catalogue catalogue, string path, string binding, string scope, int footersPerCheckpoint, int writesPerCommit, long pageCacheBytes)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        SqliteConnection? connection = null;
        try
        {
            connection = Connect(path);
            using (var layout = connection.CreateCommand())
            {
                layout.CommandText = "PRAGMA user_version;";
                if ((long)layout.ExecuteScalar()! != Layout)
                {
                    connection.Dispose();
                    return null;
                }
            }

            using var read = connection.CreateCommand();
            read.CommandText = """
                SELECT stage, resume_after, target_found, metadata_blobs, data_blobs, records, findings
                FROM progress WHERE only = 1 AND binding = $binding AND scope = $scope;
                """;
            read.Parameters.AddWithValue("$binding", binding);
            read.Parameters.AddWithValue("$scope", scope);
            Stage at;
            string? resumeAfter;
            bool targetFound;
            Counts counted;
            using (var row = read.ExecuteReader())
            {
                if (!row.Read())
                {
                    row.Close();
                    connection.Dispose();
                    return null;
                }

                at = (Stage)row.GetInt32(0);
                resumeAfter = row.IsDBNull(1) ? null : row.GetString(1);
                targetFound = row.GetInt64(2) != 0;
                counted = new Counts(row.GetInt64(3), row.GetInt64(4), row.GetInt64(5), row.GetInt64(6));
            }

            return new ForensicScan(catalogue, connection, path, footersPerCheckpoint, writesPerCommit, pageCacheBytes, resumed: true)
            {
                At = at,
                ResumeAfter = resumeAfter,
                TargetFound = targetFound,
                Counted = counted,
            };
        }
        catch (SqliteException)
        {
            // A scan file that will not read is no scan to resume.
            connection?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Notes that the footer under <paramref name="key"/> is applied, and
    /// checkpoints every so many footers.
    /// </summary>
    public void FooterApplied(string key, Counts counted)
    {
        ResumeAfter = key;
        Counted = counted;
        if (++_footersSinceCheckpoint >= _footersPerCheckpoint)
        {
            Checkpoint();
        }
    }

    /// <summary>
    /// Begins the walk, or resumes one cut short: what that walk noted as
    /// walked the catalogue had committed (ADR-0209 Amendment 1). Beginning
    /// it puts what the metadata footers found in identifier order, each
    /// object once, as the first footer that named it said (ADR-0219).
    /// </summary>
    public void BeginWalk(Counts counted)
    {
        if (At == Stage.Walk)
        {
            return;
        }

        Execute(
            """
            INSERT OR IGNORE INTO scan_found
                (object_id, blob, physical_offset, stored_length, ordinal, logical_length, object_type, compression, encryption)
            SELECT object_id, blob, physical_offset, stored_length, ordinal, logical_length, object_type, compression, encryption
            FROM scan_seen ORDER BY object_id, rowid;
            DELETE FROM scan_seen;
            """);
        At = Stage.Walk;
        ResumeAfter = null;
        Counted = counted;
        Checkpoint();
    }

    /// <summary>
    /// Checkpoints the walk once the catalogue has committed what it noted:
    /// the trees noted as walked, what their versions need, and
    /// <paramref name="findingsMet"/>, the findings met in those trees and
    /// before the walk.
    /// </summary>
    public void WalkCommitted(long findingsMet)
    {
        Counted = Counted with { FindingsMet = findingsMet };
        Checkpoint();
    }

    /// <summary>
    /// Ends the walk: puts what it noted it needs in identifier order, each
    /// once, strikes from it everything the scan found, and answers how many
    /// are still needed (ADR-0217). The placement hints are read next.
    /// </summary>
    public long EndWalk(bool targetFound, Counts counted)
    {
        Execute("INSERT OR IGNORE INTO scan_needed (object_id) SELECT object_id FROM scan_wanted ORDER BY object_id;");
        Execute("DELETE FROM scan_wanted;");
        Execute("DELETE FROM scan_needed WHERE object_id IN (SELECT object_id FROM scan_found);");
        At = Stage.Hints;
        ResumeAfter = null;
        TargetFound = targetFound;
        Counted = counted;
        Checkpoint();
        return Needed();
    }

    /// <summary>Whether the rebuild still needs <paramref name="objectId"/>.</summary>
    public bool IsNeeded(ObjectId objectId)
    {
        var command = Held("SELECT EXISTS (SELECT 1 FROM scan_needed WHERE object_id = $object);", "$object");
        command.Parameters["$object"].Value = objectId.ToArray();
        return (long)command.ExecuteScalar()! != 0;
    }

    /// <summary>
    /// Notes that a placement hint names the data blob under
    /// <paramref name="key"/>, of <paramref name="length"/> bytes, as holding
    /// something the rebuild needs (ADR-0240). A blob is noted once however
    /// many name it.
    /// </summary>
    public void NoteHinted(ObjectKey key, long length)
    {
        var command = Held(
            "INSERT OR IGNORE INTO scan_hinted (store_key, length, read) VALUES ($key, $length, 0);", "$key", "$length");
        command.Parameters["$key"].Value = key.Value;
        command.Parameters["$length"].Value = length;
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>Ends reading the hints: the footers of the blobs they named are read next.</summary>
    public void BeginHintedFooters(Counts counted)
    {
        At = Stage.HintedFooters;
        ResumeAfter = null;
        Counted = counted;
        Checkpoint();
    }

    /// <summary>
    /// The blobs the hints named, in key order, after
    /// <paramref name="resumeAfter"/> where one is given, read a page at a
    /// time so that a caller may apply each as it goes.
    /// </summary>
    public IEnumerable<ObjectEntry> EachHinted(string? resumeAfter)
    {
        const int Page = 1_024;
        var after = resumeAfter ?? string.Empty;
        while (true)
        {
            List<ObjectEntry> page = new(Page);
            using (var command = Command("SELECT store_key, length FROM scan_hinted WHERE store_key > $after ORDER BY store_key LIMIT $page;"))
            {
                command.Parameters.AddWithValue("$after", after);
                command.Parameters.AddWithValue("$page", Page);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var key = reader.GetString(0);
                    page.Add(new ObjectEntry(ObjectKey.Parse(key), reader.GetInt64(1), key));
                }
            }

            foreach (var entry in page)
            {
                yield return entry;
            }

            if (page.Count < Page)
            {
                yield break;
            }

            after = page[^1].ResumeToken;
        }
    }

    /// <summary>Notes that the footer of the hinted blob under <paramref name="key"/> is read and applied.</summary>
    public void HintedRead(ObjectKey key)
    {
        var command = Held("UPDATE scan_hinted SET read = 1 WHERE store_key = $key;", "$key");
        command.Parameters["$key"].Value = key.Value;
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>
    /// Whether the footer of the blob under <paramref name="key"/> was read
    /// because a hint named it, so that the listing need not read it again.
    /// </summary>
    public bool WasHintedRead(ObjectKey key)
    {
        var command = Held("SELECT EXISTS (SELECT 1 FROM scan_hinted WHERE store_key = $key AND read = 1);", "$key");
        command.Parameters["$key"].Value = key.Value;
        return (long)command.ExecuteScalar()! != 0;
    }

    /// <summary>
    /// Ends reading the hinted blobs: the data blobs' footers are read next,
    /// in the order the store lists them.
    /// </summary>
    public void BeginDataFooters(Counts counted)
    {
        At = Stage.DataFooters;
        ResumeAfter = null;
        Counted = counted;
        Checkpoint();
    }

    /// <summary>How many objects the walk needed that the scan has not found.</summary>
    public long Needed()
    {
        using var command = Command("SELECT COUNT(*) FROM scan_needed;");
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Notes that the scan found each of <paramref name="records"/> in the
    /// blob <paramref name="blobId"/>, of <paramref name="length"/> bytes,
    /// whose footer authenticated under <paramref name="envelope"/>. An
    /// object found in more than one blob is read from the first. Each is
    /// noted at the end of what is noted, in the order the footers are read,
    /// so noting it touches no page but the last; the walk's beginning puts
    /// them in identifier order (ADR-0219).
    /// </summary>
    public void NoteFound(BlobId blobId, long length, byte[] envelope, IEnumerable<RecordTableEntry> records)
    {
        var blob = Held("INSERT OR IGNORE INTO scan_blobs (blob_id, length, envelope) VALUES ($blob, $length, $envelope);", "$blob", "$length", "$envelope");
        blob.Parameters["$blob"].Value = blobId.ToArray();
        blob.Parameters["$length"].Value = length;
        blob.Parameters["$envelope"].Value = envelope;
        blob.ExecuteNonQuery();
        var numbered = Held("SELECT number FROM scan_blobs WHERE blob_id = $blob;", "$blob");
        numbered.Parameters["$blob"].Value = blobId.ToArray();
        var number = (long)numbered.ExecuteScalar()!;

        var command = Held(
            """
            INSERT INTO scan_seen
                (object_id, blob, physical_offset, stored_length, ordinal, logical_length, object_type, compression, encryption)
            VALUES ($object, $blob, $offset, $stored, $ordinal, $logical, $type, $compression, $encryption);
            """,
            "$object", "$blob", "$offset", "$stored", "$ordinal", "$logical", "$type", "$compression", "$encryption");
        command.Parameters["$blob"].Value = number;
        foreach (var record in records)
        {
            command.Parameters["$object"].Value = record.ObjectId.ToArray();
            command.Parameters["$offset"].Value = checked((long)record.PhysicalOffset);
            command.Parameters["$stored"].Value = record.StoredLength;
            command.Parameters["$ordinal"].Value = record.Ordinal;
            command.Parameters["$logical"].Value = checked((long)record.LogicalLength);
            command.Parameters["$type"].Value = (int)record.ObjectType;
            command.Parameters["$compression"].Value = record.CompressionProfileValue;
            command.Parameters["$encryption"].Value = record.EncryptionProfileValue;
            command.ExecuteNonQuery();
            _writesSinceCommit++;
        }

        CommitIfLarge();
    }

    /// <summary>
    /// Keeps what one footer locates, as <paramref name="delta"/>, until the
    /// rebuild writes every footer's into the catalogue (ADR-0216). Each is
    /// kept in the order it was read, at the end of what is kept, so keeping
    /// it touches no page but the last; a footer applied again on resuming
    /// keeps nothing twice.
    /// </summary>
    public void StageLocations(DeltaId deltaId, IndexDelta delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        BlobId? blob = delta.Entries.Count > 0 ? delta.Entries[0].BlobId : null;
        if (delta.Entries.Any(entry => !entry.BlobId.Equals(blob)))
        {
            throw new ArgumentException(Strings.ForensicScan_LocationNamesAnotherBlob, nameof(delta));
        }

        var staged = Held(
            """
            INSERT OR IGNORE INTO scan_deltas (delta_id, writer_id, sequence, generation, rank, blob_id)
            VALUES ($id, $writer, $sequence, $generation, $rank, $blob)
            RETURNING number;
            """,
            "$id", "$writer", "$sequence", "$generation", "$rank", "$blob");
        staged.Parameters["$id"].Value = deltaId.ToArray();
        staged.Parameters["$writer"].Value = delta.WriterId.ToArray();
        staged.Parameters["$sequence"].Value = (long)delta.Sequence;
        staged.Parameters["$generation"].Value = (long)delta.Generation;
        staged.Parameters["$rank"].Value = (long)delta.RankGeneration;
        staged.Parameters["$blob"].Value = blob is { } id ? id.ToArray() : DBNull.Value;
        if (staged.ExecuteScalar() is not long number)
        {
            return;
        }

        var location = Held(
            """
            INSERT INTO scan_locations (delta, object_id, physical_offset, stored_length, compression, encryption)
            VALUES ($delta, $object, $offset, $stored, $compression, $encryption);
            """,
            "$delta", "$object", "$offset", "$stored", "$compression", "$encryption");
        location.Parameters["$delta"].Value = number;
        foreach (var entry in delta.Entries)
        {
            location.Parameters["$object"].Value = entry.ObjectId.ToArray();
            location.Parameters["$offset"].Value = checked((long)entry.PhysicalOffset);
            location.Parameters["$stored"].Value = (long)entry.StoredLength;
            location.Parameters["$compression"].Value = (long)entry.CompressionProfileValue;
            location.Parameters["$encryption"].Value = (long)entry.EncryptionProfileValue;
            location.ExecuteNonQuery();
            _writesSinceCommit++;
        }

        CommitIfLarge();
    }

    /// <summary>
    /// Ends the footers: from here the rebuild writes what they located into
    /// the catalogue, and a rebuild cut short resumes here, neither listing
    /// nor walking again.
    /// </summary>
    public void BeginLocations(Counts counted)
    {
        if (At == Stage.Locations)
        {
            return;
        }

        At = Stage.Locations;
        ResumeAfter = null;
        Counted = counted;
        Checkpoint();
    }

    /// <summary>Every footer's ledger row the scan kept, in the order the footers were read.</summary>
    public List<StagedDelta> StagedDeltas()
    {
        using var command = Command("SELECT number, delta_id, writer_id, sequence, generation, blob_id FROM scan_deltas ORDER BY number;");
        using var reader = command.ExecuteReader();
        List<StagedDelta> deltas = [];
        while (reader.Read())
        {
            deltas.Add(new StagedDelta(
                reader.GetInt64(0),
                DeltaId.FromBytes((byte[])reader.GetValue(1)),
                WriterId.FromBytes((byte[])reader.GetValue(2)),
                (ulong)reader.GetInt64(3),
                (ulong)reader.GetInt64(4),
                reader.IsDBNull(5) ? null : BlobId.FromBytes((byte[])reader.GetValue(5))));
        }

        return deltas;
    }

    /// <summary>
    /// Notes the numbers the catalogue gave the blob and writer of each
    /// delta it took, and forgets them for every other: a delta the ledger
    /// already held another way locates nothing.
    /// </summary>
    public void NoteWritten(IReadOnlyList<WrittenDelta> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        Execute("UPDATE scan_deltas SET blob_ref = NULL, writer_ref = NULL;");
        var command = Held("UPDATE scan_deltas SET blob_ref = $blob, writer_ref = $writer WHERE number = $number;", "$blob", "$writer", "$number");
        foreach (var delta in written)
        {
            command.Parameters["$blob"].Value = delta.BlobRef;
            command.Parameters["$writer"].Value = delta.WriterRef;
            command.Parameters["$number"].Value = delta.Number;
            command.ExecuteNonQuery();
        }

        Commit();
    }

    /// <summary>
    /// Puts what the kept footers locate, for each delta the catalogue took,
    /// in the order of the catalogue's locations table, numbered from one in
    /// that order in a table of the scan's own, and commits it, so that the
    /// catalogue may copy it a range at a time (ADR-0220). Answers the scan's
    /// file and how many there are.
    /// </summary>
    internal (string Path, long Count) OrderLocations()
    {
        Execute(
            """
            DROP TABLE IF EXISTS scan_ordered;
            CREATE TABLE scan_ordered (
                number          INTEGER PRIMARY KEY,
                object_id       BLOB NOT NULL,
                blob_ref        INTEGER NOT NULL,
                physical_offset INTEGER NOT NULL,
                stored_length   INTEGER NOT NULL,
                compression     INTEGER NOT NULL,
                encryption      INTEGER NOT NULL,
                generation      INTEGER NOT NULL,
                writer_ref      INTEGER NOT NULL,
                sequence        INTEGER NOT NULL
            );
            INSERT INTO scan_ordered
                (object_id, blob_ref, physical_offset, stored_length, compression, encryption, generation, writer_ref, sequence)
            SELECT l.object_id, d.blob_ref, l.physical_offset, l.stored_length, l.compression, l.encryption,
                   d.rank, d.writer_ref, d.sequence
            FROM scan_locations l CROSS JOIN scan_deltas d ON d.number = l.delta
            WHERE d.blob_ref IS NOT NULL
            ORDER BY l.object_id, d.rank, d.writer_ref, d.sequence, d.blob_ref;
            """);
        Commit();
        using var command = Command("SELECT COALESCE(MAX(number), 0) FROM scan_ordered;");
        return (_path, (long)command.ExecuteScalar()!);
    }

    /// <summary>
    /// Keeps a file version's row, which the walk has read, until the
    /// rebuild writes what the walk kept into the catalogue (ADR-0218). Each
    /// is kept at the end of what is kept, so keeping it touches no page but
    /// the last, and is committed with the walk's notes.
    /// </summary>
    public void StageVersion(
        ObjectId versionId, ulong logicalLength, ulong? modifiedAt, bool hasAlternateStreams, ReadOnlyMemory<byte>? metadataDigest)
    {
        var command = Held(
            """
            INSERT INTO scan_versions (object_id, logical_length, modified_at, has_alternate_streams, metadata_digest)
            VALUES ($object, $length, $modified, $streams, $metadata);
            """,
            "$object", "$length", "$modified", "$streams", "$metadata");
        command.Parameters["$object"].Value = versionId.ToArray();
        command.Parameters["$length"].Value = (long)logicalLength;
        command.Parameters["$modified"].Value = modifiedAt is { } modified ? (long)modified : DBNull.Value;
        command.Parameters["$streams"].Value = hasAlternateStreams ? 1 : 0;
        command.Parameters["$metadata"].Value = metadataDigest is { } digest ? digest.ToArray() : DBNull.Value;
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>
    /// Keeps what a file version needs, as its manifest or one of its runs
    /// names it, until the rebuild writes what the walk kept into the
    /// catalogue (ADR-0218), at the end of what is kept, as
    /// <see cref="StageVersion"/> keeps its row.
    /// </summary>
    public void StageContents(ObjectId versionId, IEnumerable<ObjectId> contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        var packed = new List<byte>();
        foreach (var objectId in contents)
        {
            packed.AddRange(objectId.ToArray());
        }

        if (packed.Count == 0)
        {
            return;
        }

        var command = Held("INSERT INTO scan_contents (version_id, contents) VALUES ($version, $contents);", "$version", "$contents");
        command.Parameters["$version"].Value = versionId.ToArray();
        command.Parameters["$contents"].Value = packed.ToArray();
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>
    /// Puts each file version's row the walk kept in the order of the
    /// catalogue's versions table and, for a version kept twice, in the
    /// order kept, numbered from one in that order in a table of the scan's
    /// own, and commits it, so that the catalogue may copy it a range at a
    /// time (ADR-0221). Answers the scan's file and how many there are.
    /// </summary>
    internal (string Path, long Count) OrderVersions()
    {
        Execute(
            """
            DROP TABLE IF EXISTS scan_versions_ordered;
            CREATE TABLE scan_versions_ordered (
                number                INTEGER PRIMARY KEY,
                object_id             BLOB NOT NULL,
                logical_length        INTEGER NOT NULL,
                modified_at           INTEGER,
                has_alternate_streams INTEGER NOT NULL,
                metadata_digest       BLOB
            );
            INSERT INTO scan_versions_ordered
                (object_id, logical_length, modified_at, has_alternate_streams, metadata_digest)
            SELECT object_id, logical_length, modified_at, has_alternate_streams, metadata_digest
            FROM scan_versions ORDER BY object_id, rowid;
            """);
        Commit();
        using var command = Command("SELECT COALESCE(MAX(number), 0) FROM scan_versions_ordered;");
        return (_path, (long)command.ExecuteScalar()!);
    }

    /// <summary>
    /// What the walk kept each file version as needing, in the order of the
    /// catalogue's contents table and, for each version, in the order kept.
    /// </summary>
    public IEnumerable<StagedContents> StagedContents()
    {
        using var command = Command("SELECT version_id, contents FROM scan_contents ORDER BY version_id, rowid;");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var packed = (byte[])reader.GetValue(1);
            var contents = new List<ObjectId>(packed.Length / ObjectId.Size);
            for (var offset = 0; offset + ObjectId.Size <= packed.Length; offset += ObjectId.Size)
            {
                contents.Add(ObjectId.FromBytes(packed.AsSpan(offset, ObjectId.Size)));
            }

            yield return new StagedContents(ObjectId.FromBytes((byte[])reader.GetValue(0)), contents);
        }
    }

    /// <summary>Where the scan found <paramref name="objectId"/>, if it has.</summary>
    public Found? FoundIn(ObjectId objectId)
    {
        var command = Held(
            """
            SELECT f.blob, f.physical_offset, f.stored_length, f.ordinal, f.logical_length, f.object_type, f.compression, f.encryption,
                EXISTS (SELECT 1 FROM walked_versions w WHERE w.blob = f.blob AND w.physical_offset = f.physical_offset)
            FROM scan_found f WHERE f.object_id = $object;
            """,
            "$object");
        command.Parameters["$object"].Value = objectId.ToArray();
        using var row = command.ExecuteReader();
        if (!row.Read())
        {
            return null;
        }

        return new Found(
            row.GetInt64(0),
            new RecordTableEntry(
                objectId,
                (uint)row.GetInt64(3),
                (ulong)row.GetInt64(1),
                (uint)row.GetInt64(2),
                (ulong)row.GetInt64(4),
                (ushort)row.GetInt64(6),
                (ushort)row.GetInt64(7),
                (ObjectType)row.GetInt64(5)),
            row.GetInt64(8) != 0);
    }

    /// <summary>
    /// Notes that the walk has recorded the file version the scan found at
    /// <paramref name="versionAt"/> whole, and met no finding in it: its row,
    /// its contents and what it needs are in the catalogue, if not yet
    /// committed there. Committed with them, as a tree walked is.
    /// </summary>
    public void MarkVersionWalked(Found versionAt)
    {
        var command = Held("INSERT OR IGNORE INTO walked_versions (blob, physical_offset) VALUES ($blob, $offset);", "$blob", "$offset");
        command.Parameters["$blob"].Value = versionAt.Blob;
        command.Parameters["$offset"].Value = checked((long)versionAt.Entry.PhysicalOffset);
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>What a record of the blob the scan numbered <paramref name="blob"/> is read with.</summary>
    public Framing? FramingOf(long blob)
    {
        var command = Held("SELECT blob_id, length, envelope FROM scan_blobs WHERE number = $number;", "$number");
        command.Parameters["$number"].Value = blob;
        using var row = command.ExecuteReader();
        return row.Read()
            ? new Framing(BlobId.FromBytes((byte[])row[0]), row.GetInt64(1), (byte[])row[2])
            : null;
    }

    /// <summary>
    /// Notes that the rebuild needs each of <paramref name="objectIds"/>
    /// found. Each is noted at the end of what is noted, in the order noted,
    /// so noting one touches no page but the last; the walk's end puts them
    /// in identifier order, each once (ADR-0217).
    /// </summary>
    public void NoteNeeded(IEnumerable<ObjectId> objectIds)
    {
        var command = Held("INSERT INTO scan_wanted (object_id) VALUES ($object);", "$object");
        var objectParameter = command.Parameters["$object"];
        foreach (var objectId in objectIds)
        {
            objectParameter.Value = objectId.ToArray();
            command.ExecuteNonQuery();
            _writesSinceCommit++;
        }

        CommitIfLarge();
    }

    /// <summary>
    /// Strikes each of <paramref name="objectIds"/>, which the scan has just
    /// found, from what the rebuild needs, answering how many it struck.
    /// </summary>
    public long StrikeNeeded(IEnumerable<ObjectId> objectIds)
    {
        var command = Held("DELETE FROM scan_needed WHERE object_id = $object;", "$object");
        var objectParameter = command.Parameters["$object"];
        var struck = 0L;
        foreach (var objectId in objectIds)
        {
            objectParameter.Value = objectId.ToArray();
            struck += command.ExecuteNonQuery();
            _writesSinceCommit++;
        }

        CommitIfLarge();
        return struck;
    }

    /// <summary>
    /// Strikes from what the rebuild needs everything its footers located,
    /// in one pass once the last is read, and answers how many are still
    /// needed (ADR-0217). A whole rebuild reads every footer whatever it
    /// still needs, so it need not strike a footer's records as it reads
    /// them, each a lookup by identifier.
    /// </summary>
    public long StrikeLocated()
    {
        // What the footers located is put in identifier order first: an IN
        // over the kept locations themselves would index them as they come,
        // each insert a leaf of its own, as the needed table once was. The
        // table is the connection's own and goes with it; struck again, it
        // holds nothing the locations do not.
        Execute(
            """
            CREATE TEMP TABLE IF NOT EXISTS struck (object_id BLOB PRIMARY KEY) WITHOUT ROWID;
            INSERT OR IGNORE INTO struck (object_id) SELECT object_id FROM scan_locations ORDER BY object_id;
            DELETE FROM scan_needed WHERE object_id IN struck;
            """);
        return Needed();
    }

    /// <summary>
    /// What the rebuild still needs, in identifier order, read a page at a
    /// time so that a caller may record as it goes.
    /// </summary>
    public IEnumerable<ObjectId> EachNeeded()
    {
        const int Page = 4_096;
        byte[] after = [];
        while (true)
        {
            List<ObjectId> page = new(Page);
            using (var command = Command("SELECT object_id FROM scan_needed WHERE object_id > $after ORDER BY object_id LIMIT $page;"))
            {
                command.Parameters.AddWithValue("$after", after);
                command.Parameters.AddWithValue("$page", Page);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    page.Add(ObjectId.FromBytes((byte[])reader[0]));
                }
            }

            foreach (var objectId in page)
            {
                yield return objectId;
            }

            if (page.Count < Page)
            {
                yield break;
            }

            after = page[^1].ToArray();
        }
    }

    /// <summary>Whether the walk has walked <paramref name="treeId"/> whole.</summary>
    public bool IsWalked(ObjectId treeId)
    {
        var command = Held("SELECT EXISTS (SELECT 1 FROM walked_trees WHERE tree_id = $tree);", "$tree");
        command.Parameters["$tree"].Value = treeId.ToArray();
        return (long)command.ExecuteScalar()! != 0;
    }

    /// <summary>
    /// Notes that the walk has walked <paramref name="treeId"/> whole: its
    /// folder, everything beneath it, and every version they hold are
    /// recorded in the catalogue, if not yet committed there.
    /// </summary>
    public void MarkWalked(ObjectId treeId)
    {
        var command = Held("INSERT OR IGNORE INTO walked_trees (tree_id) VALUES ($tree);", "$tree");
        command.Parameters["$tree"].Value = treeId.ToArray();
        command.ExecuteNonQuery();
        _writesSinceCommit++;
        CommitIfLarge();
    }

    /// <summary>
    /// Ends the scan: the catalogue stops naming it and its file goes, so
    /// nothing is left to resume.
    /// </summary>
    public void Complete()
    {
        _catalogue.BindForensicScan(null);
        _completed = true;
        Close();
        Delete(_path);
    }

    /// <summary>Closes the scan, keeping what it last committed for a rebuild to resume.</summary>
    public void Dispose()
    {
        if (!_completed)
        {
            Close();
        }
    }

    private void Checkpoint()
    {
        _catalogue.Flush();
        using (var command = Command("""
            UPDATE progress SET stage = $stage, resume_after = $after, target_found = $found,
                metadata_blobs = $metadata, data_blobs = $data, records = $records, findings = $findings
            WHERE only = 1;
            """))
        {
            command.Parameters.AddWithValue("$stage", (int)At);
            command.Parameters.AddWithValue("$after", (object?)ResumeAfter ?? DBNull.Value);
            command.Parameters.AddWithValue("$found", TargetFound ? 1 : 0);
            command.Parameters.AddWithValue("$metadata", Counted.MetadataBlobs);
            command.Parameters.AddWithValue("$data", Counted.DataBlobs);
            command.Parameters.AddWithValue("$records", Counted.RecordsIndexed);
            command.Parameters.AddWithValue("$findings", Counted.FindingsMet);
            command.ExecuteNonQuery();
        }

        Commit();
        _footersSinceCheckpoint = 0;
    }

    private void CommitIfLarge()
    {
        // What a walk notes waits for the catalogue's commit, which bounds
        // its transaction as the catalogue's batch bounds its own.
        if (At != Stage.Walk && _writesSinceCommit >= _writesPerCommit)
        {
            Commit();
        }
    }

    private void Commit()
    {
        _open.Commit();
        _open.Dispose();
        _open = _connection.BeginTransaction();
        _writesSinceCommit = 0;
    }

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// How many commands this scan has made: the statements it has
    /// prepared, but for a held one run again (ADR-0211).
    /// </summary>
    internal long CommandsPrepared { get; private set; }

    /// <summary>How much of its file the scan's connection may cache, in bytes.</summary>
    internal long PageCacheBytes => SqlitePageCache.Bytes(_connection);

    /// <summary>
    /// How many pages of its file the scan's connection has read since it
    /// opened, because its cache did not hold them: what keeping its tables
    /// costs, counted rather than timed.
    /// </summary>
    internal long PagesRead()
    {
        _ = SQLitePCL.raw.sqlite3_db_status(_connection.Handle, SQLitePCL.raw.SQLITE_DBSTATUS_CACHE_MISS, out var misses, out _, 0);
        return misses;
    }

    private SqliteCommand Command(string sql)
    {
        CommandsPrepared++;
        var command = _connection.CreateCommand();
        command.Transaction = _open;
        command.CommandText = sql;
        return command;
    }

    /// <summary>
    /// The command held for <paramref name="sql"/>, made with a parameter
    /// for each of <paramref name="parameters"/> the first time and joined
    /// to the scan's open transaction each time. A caller sets its values
    /// and does not dispose it.
    /// </summary>
    private SqliteCommand Held(string sql, params ReadOnlySpan<string> parameters)
    {
        if (!_held.TryGetValue(sql, out var command))
        {
            command = Command(sql);
            foreach (var name in parameters)
            {
                command.Parameters.Add(new SqliteParameter { ParameterName = name });
            }

            _held.Add(sql, command);
        }

        command.Transaction = _open;
        return command;
    }

    private void Close()
    {
        foreach (var command in _held.Values)
        {
            command.Dispose();
        }

        _held.Clear();
        _open.Dispose();
        _connection.Dispose();
    }

    private static SqliteConnection Connect(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            using var pragmas = connection.CreateCommand();
            pragmas.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
            pragmas.ExecuteNonQuery();
            return connection;
        }
        catch (SqliteException)
        {
            // A file that opens and will not read is closed here, or Windows
            // keeps it from the delete that starts the scan over.
            connection.Dispose();
            throw;
        }
    }

    private static void Delete(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            File.Delete(file);
        }
    }
}
