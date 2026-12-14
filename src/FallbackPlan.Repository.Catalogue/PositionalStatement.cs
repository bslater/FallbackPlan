using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace FallbackPlan.Repository.Catalogue;

/// <summary>
/// A statement prepared once on a catalogue's connection and bound by
/// position (ADR-0211 Amendment 2). A command binds each of its parameters by
/// name at every run, looking the name up in the statement, copying it, and
/// making a binder for it and a box for its number; a statement run for every
/// location a delta carries paid that ten times a location.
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

    /// <inheritdoc />
    public void Dispose() => _statement.Dispose();
}
