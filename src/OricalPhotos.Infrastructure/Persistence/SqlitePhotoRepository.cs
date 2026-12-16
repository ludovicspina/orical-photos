using Microsoft.Data.Sqlite;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Persistence;

internal sealed partial class SqlitePhotoRepository : IPhotoRepository
{
    private const string SummaryColumns = """
        p.id, p.file_path, p.file_name, p.extension, p.file_size, p.modified_utc, p.taken_utc,
        p.thumbnail_path, p.camera_model, p.width, p.height, p.is_deleted, p.rating, p.flag
        """;

    private readonly SqliteDatabase _database;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqlitePhotoRepository(SqliteDatabase database) => _database = database;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
            return;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            foreach (var statement in DatabaseSchema.Split(DatabaseSchema.Sql))
            {
                command.CommandText = statement;
                command.Parameters.Clear();
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            command.CommandText = """
                INSERT INTO meta(key, value) VALUES ('scan_generation', '0')
                ON CONFLICT(key) DO NOTHING;
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await SchemaMigration.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> BeginScanAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE meta SET value = CAST(CAST(value AS INTEGER) + 1 AS TEXT) WHERE key = 'scan_generation';
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return await ReadGenerationAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> GetScanGenerationAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadGenerationAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, PhotoSignature>> LoadSignaturesAsync(string rootPath, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, PhotoSignature>(StringComparer.OrdinalIgnoreCase);
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT file_path, file_size, modified_utc, thumbnail_path
            FROM photos
            WHERE is_deleted = 0 AND file_path LIKE $prefix ESCAPE '\'
            """;
        Add(command, "$prefix", SqlPaths.PrefixPattern(rootPath));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var thumb = reader.IsDBNull(3) ? null : reader.GetString(3);
            map[reader.GetString(0)] = new PhotoSignature(reader.GetInt64(1), reader.GetString(2), thumb);
        }
        return map;
    }

    public async Task<long> UpsertFolderAsync(FolderDraft folder, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO folders(path, name, parent_id)
            VALUES ($path, $name, $parent)
            ON CONFLICT(path) DO UPDATE SET
                name = excluded.name,
                parent_id = excluded.parent_id
            RETURNING id;
            """;
        Add(command, "$path", SqlPaths.Normalize(folder.Path));
        Add(command, "$name", folder.Name);
        Add(command, "$parent", folder.ParentId);
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(scalar);
    }

    public async Task UpsertPhotosAsync(IReadOnlyList<PhotoDraft> photos, long scanGeneration, CancellationToken cancellationToken)
    {
        if (photos.Count == 0)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using var upsert = connection.CreateCommand();
        upsert.Transaction = transaction as SqliteTransaction;
        upsert.CommandText = """
            INSERT INTO photos (
                folder_id, file_path, file_name, extension, file_size, modified_utc, indexed_utc,
                content_hash, perceptual_hash, width, height, taken_utc, camera_make, camera_model,
                lens, focal_length, aperture, exposure_time, iso, latitude, longitude, orientation,
                thumbnail_path, index_error, is_deleted, deleted_utc, recycle_path, scan_generation)
            VALUES (
                $folder_id, $file_path, $file_name, $extension, $file_size, $modified_utc, $indexed_utc,
                $content_hash, $perceptual_hash, $width, $height, $taken_utc, $camera_make, $camera_model,
                $lens, $focal_length, $aperture, $exposure_time, $iso, $latitude, $longitude, $orientation,
                $thumbnail_path, $index_error, 0, NULL, NULL, $scan_generation)
            ON CONFLICT(file_path) DO UPDATE SET
                folder_id = excluded.folder_id,
                file_name = excluded.file_name,
                extension = excluded.extension,
                file_size = excluded.file_size,
                modified_utc = excluded.modified_utc,
                indexed_utc = excluded.indexed_utc,
                content_hash = excluded.content_hash,
                perceptual_hash = excluded.perceptual_hash,
                width = excluded.width,
                height = excluded.height,
                taken_utc = excluded.taken_utc,
                camera_make = excluded.camera_make,
                camera_model = excluded.camera_model,
                lens = excluded.lens,
                focal_length = excluded.focal_length,
                aperture = excluded.aperture,
                exposure_time = excluded.exposure_time,
                iso = excluded.iso,
                latitude = excluded.latitude,
                longitude = excluded.longitude,
                orientation = excluded.orientation,
                thumbnail_path = COALESCE(excluded.thumbnail_path, photos.thumbnail_path),
                index_error = excluded.index_error,
                is_deleted = 0,
                deleted_utc = NULL,
                recycle_path = NULL,
                scan_generation = excluded.scan_generation
            RETURNING id;
            """;

        foreach (var photo in photos)
        {
            upsert.Parameters.Clear();
            var indexed = Timestamps.NowUtc();
            Add(upsert, "$folder_id", photo.FolderId);
            Add(upsert, "$file_path", SqlPaths.Normalize(photo.FilePath));
            Add(upsert, "$file_name", photo.FileName);
            Add(upsert, "$extension", photo.Extension);
            Add(upsert, "$file_size", photo.FileSize);
            Add(upsert, "$modified_utc", photo.ModifiedUtc);
            Add(upsert, "$indexed_utc", indexed);
            Add(upsert, "$content_hash", photo.ContentHash);
            Add(upsert, "$perceptual_hash", photo.PerceptualHash);
            Add(upsert, "$width", photo.Width);
            Add(upsert, "$height", photo.Height);
            Add(upsert, "$taken_utc", photo.TakenAt);
            Add(upsert, "$camera_make", photo.CameraMake);
            Add(upsert, "$camera_model", photo.CameraModel);
            Add(upsert, "$lens", photo.Lens);
            Add(upsert, "$focal_length", photo.FocalLength);
            Add(upsert, "$aperture", photo.Aperture);
            Add(upsert, "$exposure_time", photo.ExposureTime);
            Add(upsert, "$iso", photo.Iso);
            Add(upsert, "$latitude", photo.Latitude);
            Add(upsert, "$longitude", photo.Longitude);
            Add(upsert, "$orientation", photo.Orientation);
            Add(upsert, "$thumbnail_path", photo.ThumbnailPath);
            Add(upsert, "$index_error", photo.IndexError);
            Add(upsert, "$scan_generation", scanGeneration);

            var id = Convert.ToInt64(await upsert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            await ReplaceAutoTagsAsync(connection, (SqliteTransaction)transaction, id, photo.AutoTags, cancellationToken).ConfigureAwait(false);
            await ReplaceBandsAsync(connection, (SqliteTransaction)transaction, id, photo.PerceptualHash, cancellationToken).ConfigureAwait(false);
            if (photo.Embedding is { Length: > 0 } && !string.IsNullOrWhiteSpace(photo.EmbeddingProvider))
                await UpsertEmbeddingAsync(connection, (SqliteTransaction)transaction, id, photo.EmbeddingProvider, photo.Embedding, cancellationToken).ConfigureAwait(false);
            await ApplySidecarAsync(connection, (SqliteTransaction)transaction, id, photo.FilePath, cancellationToken).ConfigureAwait(false);
            await RefreshSearchAsync(connection, (SqliteTransaction)transaction, id, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task TouchUnchangedAsync(IReadOnlyList<string> paths, long scanGeneration, CancellationToken cancellationToken)
    {
        if (paths.Count == 0)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE photos SET scan_generation = $gen
            WHERE file_path = $path AND is_deleted = 0
            """;
        var generation = command.CreateParameter();
        generation.ParameterName = "$gen";
        generation.Value = scanGeneration;
        command.Parameters.Add(generation);
        var path = command.CreateParameter();
        path.ParameterName = "$path";
        command.Parameters.Add(path);

        foreach (var item in paths)
        {
            path.Value = SqlPaths.Normalize(item);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> SoftDeleteStaleAsync(string rootPath, long scanGeneration, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE photos
            SET is_deleted = 1, deleted_utc = $now
            WHERE is_deleted = 0
              AND scan_generation < $gen
              AND file_path LIKE $prefix ESCAPE '\'
            """;
        Add(command, "$now", Timestamps.NowUtc());
        Add(command, "$gen", scanGeneration);
        Add(command, "$prefix", SqlPaths.PrefixPattern(rootPath));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> MarkPathDeletedAsync(string path, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE photos
            SET is_deleted = 1, deleted_utc = COALESCE(deleted_utc, $now)
            WHERE file_path = $path AND is_deleted = 0
            """;
        Add(command, "$now", Timestamps.NowUtc());
        Add(command, "$path", SqlPaths.Normalize(path));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateFolderCountsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE folders
            SET photo_count = (
                SELECT COUNT(*) FROM photos p WHERE p.folder_id = folders.id AND p.is_deleted = 0
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<long> ReadGenerationAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = 'scan_generation'";
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is null or DBNull ? 0 : Convert.ToInt64(scalar);
    }

    private static async Task ReplaceAutoTagsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long photoId,
        IReadOnlyList<string> tags,
        CancellationToken cancellationToken)
    {
        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM photo_tags WHERE photo_id = $id AND source = 'auto'";
        Add(delete, "$id", photoId);
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        foreach (var tag in tags.Select(NormalizeTag).Where(static tag => tag is not null).Distinct(StringComparer.OrdinalIgnoreCase))
            await InsertTagLinkAsync(connection, transaction, photoId, tag!, "auto", isAuto: true, cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertTagLinkAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long photoId,
        string name,
        string source,
        bool isAuto,
        CancellationToken cancellationToken)
    {
        await using var insertTag = connection.CreateCommand();
        insertTag.Transaction = transaction;
        insertTag.CommandText = """
            INSERT INTO tags(name, is_auto) VALUES ($name, $auto)
            ON CONFLICT(name) DO NOTHING;
            """;
        Add(insertTag, "$name", name);
        Add(insertTag, "$auto", isAuto ? 1 : 0);
        await insertTag.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT id FROM tags WHERE name = $name";
        Add(select, "$name", name);
        var tagId = Convert.ToInt64(await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));

        await using var link = connection.CreateCommand();
        link.Transaction = transaction;
        link.CommandText = """
            INSERT INTO photo_tags(photo_id, tag_id, source) VALUES ($photo, $tag, $source)
            ON CONFLICT DO NOTHING
            """;
        Add(link, "$photo", photoId);
        Add(link, "$tag", tagId);
        Add(link, "$source", source);
        await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReplaceBandsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long photoId,
        long? perceptualHash,
        CancellationToken cancellationToken)
    {
        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM phash_bands WHERE photo_id = $id";
        Add(delete, "$id", photoId);
        await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (perceptualHash is null)
            return;

        var hash = PerceptualHashMath.ToUnsigned(perceptualHash.Value);
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO phash_bands(photo_id, band, value) VALUES ($id, $band, $value)";
        var id = insert.CreateParameter();
        id.ParameterName = "$id";
        id.Value = photoId;
        insert.Parameters.Add(id);
        var band = insert.CreateParameter();
        band.ParameterName = "$band";
        insert.Parameters.Add(band);
        var value = insert.CreateParameter();
        value.ParameterName = "$value";
        insert.Parameters.Add(value);

        foreach (var (bandIndex, bandValue) in PerceptualHashMath.Bands(hash))
        {
            band.Value = bandIndex;
            value.Value = bandValue;
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task UpsertEmbeddingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long photoId,
        string provider,
        float[] vector,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO photo_embeddings(photo_id, provider, dimensions, vector, created_utc)
            VALUES ($id, $provider, $dims, $vector, $now)
            ON CONFLICT(photo_id, provider) DO UPDATE SET
                dimensions = excluded.dimensions,
                vector = excluded.vector,
                created_utc = excluded.created_utc
            """;
        Add(command, "$id", photoId);
        Add(command, "$provider", provider);
        Add(command, "$dims", vector.Length);
        Add(command, "$vector", FloatsToBytes(vector));
        Add(command, "$now", Timestamps.NowUtc());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task RefreshSearchAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long photoId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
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
            WHERE p.id = $id
            ON CONFLICT(photo_id) DO UPDATE SET search_text = excluded.search_text
            """;
        Add(command, "$id", photoId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string? NormalizeTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        var value = tag.Trim();
        return value.Length <= 48 ? value : value[..48];
    }

    private static void Add(SqliteCommand command, string name, object? value)
        => command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static byte[] FloatsToBytes(float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] BytesToFloats(byte[] bytes)
    {
        var values = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, values, 0, values.Length * sizeof(float));
        return values;
    }

    private static PhotoSummary ReadSummary(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt64(4),
        reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetInt32(9),
        reader.IsDBNull(10) ? null : reader.GetInt32(10),
        reader.GetInt64(11) != 0,
        reader.IsDBNull(12) ? 0 : reader.GetInt32(12),
        reader.IsDBNull(13) ? 0 : reader.GetInt32(13));
}
