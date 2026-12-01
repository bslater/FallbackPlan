using Microsoft.Data.Sqlite;

namespace FallbackPlan.Repository.Catalogue;

/// <summary>
/// How much of its file a SQLite connection may cache (<c>PRAGMA
/// cache_size</c>), which SQLite states as kibibytes when negative and as
/// pages when positive.
/// </summary>
internal static class SqlitePageCache
{
    /// <summary>What <paramref name="connection"/> may cache, in bytes.</summary>
    public static long Bytes(SqliteConnection connection)
    {
        var size = Read(connection);
        return size < 0 ? -size * 1024 : size * PageSize(connection);
    }

    /// <summary>Has <paramref name="connection"/> cache up to <paramref name="bytes"/>, in whole kibibytes.</summary>
    public static void Set(SqliteConnection connection, long bytes) => Write(connection, -(bytes / 1024));

    /// <summary>The setting as SQLite states it, to be given back as it was.</summary>
    public static long Read(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA cache_size;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Sets what <see cref="Read"/> answered.</summary>
    public static void Write(SqliteConnection connection, long size)
    {
        using var command = connection.CreateCommand();
        command.CommandText = FormattableString.Invariant($"PRAGMA cache_size = {size};");
        command.ExecuteNonQuery();
    }

    private static long PageSize(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA page_size;";
        return (long)command.ExecuteScalar()!;
    }
}
