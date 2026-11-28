using FallbackPlan.Domain.Identifiers;
using Microsoft.Data.Sqlite;

namespace FallbackPlan.Repository.Catalogue;

/// <summary>
/// The source-identity hints a tree snapshot owes, one for each file version it
/// creates, kept on disk rather than in memory until the snapshot publishes
/// them as its hint packs (06 §11.5; ADR-0201 Amendment 5). A source key two
/// versions claim, which is a hardlink group's two names, answers nothing.
/// </summary>
/// <remarks>
/// <para>
/// One SQLite table keyed by the source key, in a file in the session's spool
/// beside its spill, created by the session and deleted when it disposes
/// this. Like <see cref="SpooledObjectSet"/>, it keeps no journal, never waits
/// on a flush, holds its lock while it is open, and reads through a page cache
/// of fixed size, so what it costs in memory does not grow with what it holds.
/// </para>
/// <para>
/// Claims wait in a batch of fixed size and are written a batch to a
/// transaction. The keys are read back in ascending byte order, which is the
/// order a hint pack holds them in. One writer, the walk.
/// </para>
/// </remarks>
public sealed class SpooledHintSet : IDisposable
{
    /// <summary>The most of the set's pages kept in memory, in kibibytes.</summary>
    private const int PageCacheKiB = 1024;

    /// <summary>How many claims wait in memory before they are written.</summary>
    private const int Batch = 1024;

    private readonly string _path;
    private readonly SqliteConnection _connection;
    private readonly SqliteCommand _claim;
    private readonly List<(byte[] SourceKey, byte[] ObjectId)> _pending = new(Batch);

    private SpooledHintSet(string path, SqliteConnection connection)
    {
        _path = path;
        _connection = connection;

        // A key claimed again keeps its version only if the claim names the
        // same one; otherwise, or once it has none, it has none.
        _claim = connection.CreateCommand();
        _claim.CommandText = """
            INSERT INTO hints (source_key, object_id) VALUES ($key, $id)
            ON CONFLICT (source_key) DO UPDATE SET object_id =
                CASE WHEN hints.object_id = excluded.object_id THEN hints.object_id ELSE NULL END;
            """;
        _claim.Parameters.Add("$key", SqliteType.Blob);
        _claim.Parameters.Add("$id", SqliteType.Blob);
    }

    /// <summary>Creates an empty set at <paramref name="path"/>, which must not exist.</summary>
    public static SpooledHintSet Create(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Unpooled, so that disposing it lets go of the file and the file can
        // be deleted; a pooled connection stays open behind its owner.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        try
        {
            connection.Open();
            using var setup = connection.CreateCommand();
            setup.CommandText =
                "PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF; PRAGMA locking_mode = EXCLUSIVE; " +
                $"PRAGMA cache_size = -{PageCacheKiB}; PRAGMA temp_store = FILE; " +
                "CREATE TABLE hints (source_key BLOB PRIMARY KEY, object_id BLOB) WITHOUT ROWID;";
            setup.ExecuteNonQuery();
            return new SpooledHintSet(path, connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Claims <paramref name="sourceKey"/> for the version
    /// <paramref name="objectId"/>. A key already claimed for another version,
    /// or claimed twice already, names no version.
    /// </summary>
    public void Claim(ReadOnlySpan<byte> sourceKey, ObjectId objectId)
    {
        _pending.Add((sourceKey.ToArray(), objectId.ToArray()));
        if (_pending.Count == Batch)
        {
            Flush();
        }
    }

    /// <summary>How many keys name a version.</summary>
    public int Count
    {
        get
        {
            Flush();
            using var count = _connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM hints WHERE object_id IS NOT NULL;";
            return checked((int)(long)count.ExecuteScalar()!);
        }
    }

    /// <summary>Every key that names a version, and the version, in ascending order of key.</summary>
    public IEnumerable<(byte[] SourceKey, ObjectId ObjectId)> Ordered()
    {
        Flush();
        using var read = _connection.CreateCommand();
        read.CommandText = "SELECT source_key, object_id FROM hints WHERE object_id IS NOT NULL ORDER BY source_key;";
        using var reader = read.ExecuteReader();
        while (reader.Read())
        {
            yield return ((byte[])reader.GetValue(0), ObjectId.FromBytes((byte[])reader.GetValue(1)));
        }
    }

    /// <summary>Closes the set and deletes its file.</summary>
    public void Dispose()
    {
        _claim.Dispose();
        _connection.Dispose();
        File.Delete(_path);
    }

    private void Flush()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        using var transaction = _connection.BeginTransaction();
        _claim.Transaction = transaction;
        foreach (var (sourceKey, objectId) in _pending)
        {
            _claim.Parameters[0].Value = sourceKey;
            _claim.Parameters[1].Value = objectId;
            _claim.ExecuteNonQuery();
        }

        transaction.Commit();
        _claim.Transaction = null;
        _pending.Clear();
    }
}
