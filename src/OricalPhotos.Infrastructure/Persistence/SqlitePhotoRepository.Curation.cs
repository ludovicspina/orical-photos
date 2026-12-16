using Microsoft.Data.Sqlite;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Metadata;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Persistence;

internal sealed partial class SqlitePhotoRepository
{
    public async Task SetCurationAsync(IReadOnlyList<long> photoIds, int? rating, int? flag, string? caption, bool updateCaption, CancellationToken cancellationToken)
    {
        if (photoIds.Count == 0)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE photos SET
                rating = COALESCE($rating, rating),
                flag = COALESCE($flag, flag),
                caption = CASE WHEN $touch = 1 THEN $caption ELSE caption END
            WHERE id = $id
            """;
        var id = command.CreateParameter();
        id.ParameterName = "$id";
        command.Parameters.Add(id);
        Add(command, "$rating", rating is int stars ? Math.Clamp(stars, 0, 5) : null);
        Add(command, "$flag", flag is int mark ? Math.Clamp(mark, -1, 1) : null);
        Add(command, "$caption", string.IsNullOrWhiteSpace(caption) ? null : caption.Trim());
        Add(command, "$touch", updateCaption ? 1 : 0);

        foreach (var photoId in photoIds.Distinct())
        {
            id.Value = photoId;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await RefreshSearchAsync(connection, transaction, photoId, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var photoId in photoIds.Distinct())
            await WriteSidecarAsync(photoId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetCurationByPathAsync(string filePath, int? rating, int? flag, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM photos WHERE file_path = $path";
        Add(command, "$path", SqlPaths.Normalize(filePath));
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is null or DBNull)
            return;
        await SetCurationAsync([Convert.ToInt64(scalar)], rating, flag, null, false, cancellationToken).ConfigureAwait(false);
    }

    public async Task RebuildSmartAlbumsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (var years = connection.CreateCommand())
        {
            years.Transaction = transaction;
            years.CommandText = """
                SELECT DISTINCT substr(taken_utc, 1, 4)
                FROM photos
                WHERE is_deleted = 0 AND taken_utc GLOB '[0-9][0-9][0-9][0-9]*'
                """;
            await using var reader = await years.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var values = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                values.Add(reader.GetString(0));
            await reader.DisposeAsync().ConfigureAwait(false);
            foreach (var year in values)
            {
                var key = "year:" + year;
                keep.Add(key);
                var albumId = await EnsureSmartAlbumAsync(connection, transaction, year, key, cancellationToken).ConfigureAwait(false);
                await ReplaceSmartMembersAsync(connection, transaction, albumId, "is_deleted = 0 AND substr(taken_utc, 1, 4) = $value", year, cancellationToken).ConfigureAwait(false);
            }
        }

        await using (var cameras = connection.CreateCommand())
        {
            cameras.Transaction = transaction;
            cameras.CommandText = """
                SELECT DISTINCT camera_model
                FROM photos
                WHERE is_deleted = 0 AND camera_model IS NOT NULL AND trim(camera_model) <> ''
                """;
            await using var reader = await cameras.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var values = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                values.Add(reader.GetString(0));
            await reader.DisposeAsync().ConfigureAwait(false);
            foreach (var camera in values)
            {
                var key = "camera:" + camera.Trim().ToLowerInvariant();
                keep.Add(key);
                var albumId = await EnsureSmartAlbumAsync(connection, transaction, camera.Trim(), key, cancellationToken).ConfigureAwait(false);
                await ReplaceSmartMembersAsync(connection, transaction, albumId, "is_deleted = 0 AND camera_model = $value", camera, cancellationToken).ConfigureAwait(false);
            }
        }

        await using (var folders = connection.CreateCommand())
        {
            folders.Transaction = transaction;
            folders.CommandText = "SELECT id, name FROM folders WHERE photo_count > 0";
            await using var reader = await folders.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var values = new List<(long Id, string Name)>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                values.Add((reader.GetInt64(0), reader.GetString(1)));
            await reader.DisposeAsync().ConfigureAwait(false);
            foreach (var (folderId, name) in values)
            {
                var key = "folder:" + folderId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                keep.Add(key);
                var albumId = await EnsureSmartAlbumAsync(connection, transaction, "Dossier · " + name, key, cancellationToken).ConfigureAwait(false);
                await ReplaceSmartMembersAsync(connection, transaction, albumId, "is_deleted = 0 AND folder_id = $value", folderId.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            }
        }

        await using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT id, rule_key FROM albums WHERE kind = 'smart'";
            await using var reader = await existing.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var stale = new List<long>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var rule = reader.IsDBNull(1) ? "" : reader.GetString(1);
                if (!keep.Contains(rule))
                    stale.Add(reader.GetInt64(0));
            }

            await reader.DisposeAsync().ConfigureAwait(false);
            foreach (var albumId in stale)
            {
                await using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM albums WHERE id = $id";
                Add(delete, "$id", albumId);
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await RefreshAllSearchAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplySidecarAsync(SqliteConnection connection, SqliteTransaction transaction, long photoId, string filePath, CancellationToken cancellationToken)
    {
        var packet = XmpSidecar.TryRead(filePath);
        if (packet is null)
            return;

        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE photos SET rating = $rating, flag = $flag, caption = $caption WHERE id = $id";
        Add(update, "$rating", packet.Rating);
        Add(update, "$flag", packet.Flag);
        Add(update, "$caption", packet.Caption);
        Add(update, "$id", photoId);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM photo_tags WHERE photo_id = $id AND source = 'manual'";
        Add(delete, "$id", photoId);
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        foreach (var tag in packet.Tags)
        {
            var name = NormalizeTag(tag);
            if (name is not null)
                await InsertTagLinkAsync(connection, transaction, photoId, name, "manual", isAuto: false, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WriteSidecarAsync(long photoId, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT file_path, rating, flag, caption FROM photos WHERE id = $id";
        Add(command, "$id", photoId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return;
        var path = reader.GetString(0);
        var rating = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
        var flag = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
        var caption = reader.IsDBNull(3) ? null : reader.GetString(3);
        await reader.DisposeAsync().ConfigureAwait(false);

        var tags = await LoadTagsAsync(connection, photoId, cancellationToken).ConfigureAwait(false);
        var manual = tags.Where(tag => tag.Source == "manual").Select(tag => tag.Name).ToList();
        try
        {
            XmpSidecar.Write(path, rating, flag, caption, manual);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = exception;
        }
    }

    private static async Task<long> EnsureSmartAlbumAsync(SqliteConnection connection, SqliteTransaction transaction, string name, string key, CancellationToken cancellationToken)
    {
        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT id FROM albums WHERE rule_key = $key";
        Add(select, "$key", key);
        var scalar = await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is not null and not DBNull)
        {
            var id = Convert.ToInt64(scalar);
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE albums SET name = $name, kind = 'smart' WHERE id = $id";
            Add(update, "$name", name);
            Add(update, "$id", id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO albums(name, created_utc, kind, rule_key)
            VALUES ($name, $now, 'smart', $key)
            RETURNING id
            """;
        Add(insert, "$name", name);
        Add(insert, "$now", Timestamps.NowUtc());
        Add(insert, "$key", key);
        return Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task ReplaceSmartMembersAsync(SqliteConnection connection, SqliteTransaction transaction, long albumId, string filter, string value, CancellationToken cancellationToken)
    {
        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM album_photos WHERE album_id = $id";
        Add(delete, "$id", albumId);
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO album_photos(album_id, photo_id, sort_order)
            SELECT $id, id, 0 FROM photos WHERE {filter}
            """;
        Add(insert, "$id", albumId);
        Add(insert, "$value", value);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task RefreshAllSearchAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM photo_search";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = """
            INSERT INTO photo_search(photo_id, search_text)
            SELECT p.id, trim(
                p.file_name || ' ' ||
                ifnull(p.camera_make, '') || ' ' ||
                ifnull(p.camera_model, '') || ' ' ||
                ifnull(p.lens, '') || ' ' ||
                ifnull(p.exposure_time, '') || ' ' ||
                ifnull(CAST(p.iso AS TEXT), '') || ' ' ||
                ifnull(p.caption, '') || ' ' ||
                ifnull((SELECT group_concat(t.name, ' ') FROM photo_tags pt JOIN tags t ON t.id = pt.tag_id WHERE pt.photo_id = p.id), '') || ' ' ||
                ifnull((SELECT group_concat(a.name, ' ') FROM album_photos ap JOIN albums a ON a.id = ap.album_id WHERE ap.photo_id = p.id), '') || ' ' ||
                ifnull((SELECT f.name FROM folders f WHERE f.id = p.folder_id), '')
            )
            FROM photos p
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
