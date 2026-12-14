using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace FallbackPlan.Repository.Catalogue;

/// <summary>
/// A statement prepared once on a catalogue's connection and bound by
/// position (ADR-0211 Amendments 2 and 3). A command binds each of its
/// parameters by name at every run, looking the name up in the statement,
/// copying it, and making a binder for it and a box for its number, and reads
/// each value it returns into an object or an array of its own; a statement
/// run for every location a delta carries, or every record a restore reads,
/// paid that at every run.
/// </summary>
/// <remarks>
/// It runs in whatever transaction its connection has open, as SQLite keeps
/// one a connection, so it joins one the connection's commands began. It is
/// disposed before its connection: a connection closed under a statement not
/// yet finalised stays open, and keeps its file, until the statement is.
/// </remarks>
internal sealed class PositionalStatement : IDisposable
{
    private readonly sqlite3 _connection;
    private readonly sqlite3_stmt _statement;

    /// <summary>Prepares <paramref name="sql"/>, whose parameters are numbered from one, on <paramref name="connection"/>.</summary>
    /// <exception cref="SqliteException">SQLite could not prepare it.</exception>
    public PositionalStatement(SqliteConnection connection, string sql)
    {
        _connection = connection.Handle!;
        SqliteException.ThrowExceptionForRC(raw.sqlite3_prepare_v2(_connection, sql, out _statement), _connection);
    }

    /// <summary>Binds <paramref name="value"/> to the parameter numbered <paramref name="position"/>.</summary>
    public void Bind(int position, long value) =>
        SqliteException.ThrowExceptionForRC(raw.sqlite3_bind_int64(_statement, position, value), _connection);

    /// <summary>Binds a copy of <paramref name="value"/> to the parameter numbered <paramref name="position"/>.</summary>
    public void Bind(int position, ReadOnlySpan<byte> value) =>
        SqliteException.ThrowExceptionForRC(raw.sqlite3_bind_blob(_statement, position, value), _connection);

    /// <summary>
    /// Runs the statement, which returns no rows, and leaves it ready to be
    /// bound and run again whether or not it succeeded.
    /// </summary>
    /// <exception cref="SqliteException">SQLite failed it.</exception>
    public void Execute()
    {
        try
        {
            var result = raw.sqlite3_step(_statement);
            if (result != raw.SQLITE_DONE)
            {
                SqliteException.ThrowExceptionForRC(result, _connection);
            }
        }
        finally
        {
            // Reset whatever the step returned, so that a run that failed part
            // way holds nothing of the file while the statement waits.
            _ = raw.sqlite3_reset(_statement);
        }
    }

    /// <summary>
    /// Steps to the statement's next row. The rows are read through the
    /// column readers, numbered from zero as SQLite numbers them, and the
    /// statement is <see cref="Reset"/> once they are read or abandoned.
    /// </summary>
    /// <returns>Whether there is a row.</returns>
    /// <exception cref="SqliteException">SQLite failed the step.</exception>
    public bool Next()
    {
        var result = raw.sqlite3_step(_statement);
        if (result == raw.SQLITE_ROW)
        {
            return true;
        }

        if (result != raw.SQLITE_DONE)
        {
            SqliteException.ThrowExceptionForRC(result, _connection);
        }

        return false;
    }

    /// <summary>Readies the statement to be bound and run again, whatever its last step returned.</summary>
    public void Reset() => _ = raw.sqlite3_reset(_statement);

    /// <summary>The current row's <paramref name="column"/> as a number.</summary>
    public long Int64(int column) => raw.sqlite3_column_int64(_statement, column);

    /// <summary>The current row's <paramref name="column"/> as bytes SQLite holds until the next step or reset.</summary>
    public ReadOnlySpan<byte> Bytes(int column) => raw.sqlite3_column_blob(_statement, column);

    /// <summary>Whether the current row's <paramref name="column"/> is null.</summary>
    public bool IsNull(int column) => raw.sqlite3_column_type(_statement, column) == raw.SQLITE_NULL;

    /// <inheritdoc />
    public void Dispose() => _statement.Dispose();
}
