using Microsoft.Data.Sqlite;

namespace OricalPhotos.Infrastructure.Persistence;

/// <summary>
/// Colonnes ajoutées après la première version. Idempotent pour une bibliothèque déjà ouverte.
/// </summary>
internal static class SchemaMigration
{
    public static async Task ApplyAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await AddColumnAsync(connection, "photos", "rating", "INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
        await AddColumnAsync(connection, "photos", "flag", "INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
        await AddColumnAsync(connection, "photos", "caption", "TEXT", cancellationToken).ConfigureAwait(false);
        await AddColumnAsync(connection, "albums", "kind", "TEXT NOT NULL DEFAULT 'manual'", cancellationToken).ConfigureAwait(false);
        await AddColumnAsync(connection, "albums", "rule_key", "TEXT", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "CREATE UNIQUE INDEX IF NOT EXISTS ux_albums_rule ON albums(rule_key) WHERE rule_key IS NOT NULL", cancellationToken).ConfigureAwait(false);
    }

    private static async Task AddColumnAsync(SqliteConnection connection, string table, string column, string definition, CancellationToken cancellationToken)
    {
        if (await HasColumnAsync(connection, table, column, cancellationToken).ConfigureAwait(false))
            return;
        await ExecuteAsync(connection, $"ALTER TABLE {table} ADD COLUMN {column} {definition}", cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> HasColumnAsync(SqliteConnection connection, string table, string column, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
