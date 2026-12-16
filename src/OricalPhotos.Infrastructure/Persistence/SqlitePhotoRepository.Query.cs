using Microsoft.Data.Sqlite;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Persistence;

internal sealed partial class SqlitePhotoRepository
{
    public async Task<PhotoPage> QueryAsync(PhotoQuery query, CancellationToken cancellationToken)
    {
        try
        {
            return await QueryCoreAsync(query, useFts: true, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException) when (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            return await QueryCoreAsync(query, useFts: false, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<PhotoSummary>> ListActiveAsync(int skip, int take, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {SummaryColumns}
            FROM photos p
            WHERE p.is_deleted = 0
            ORDER BY p.id
            LIMIT $take OFFSET $skip
            """;
        Add(command, "$take", take);
        Add(command, "$skip", skip);
        return await ReadSummariesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PhotoDetails?> GetDetailsAsync(long photoId, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, folder_id, file_path, file_name, extension, file_size, modified_utc, taken_utc,
                   content_hash, perceptual_hash, width, height, camera_make, camera_model, lens,
                   focal_length, aperture, exposure_time, iso, latitude, longitude, orientation,
                   thumbnail_path, index_error, is_deleted, deleted_utc, recycle_path, rating, flag, caption
            FROM photos WHERE id = $id
            """;
        Add(command, "$id", photoId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        var details = new PhotoDetails(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt64(5),
            reader.GetString(6),
            OptionalString(reader, 7),
            OptionalString(reader, 8),
            reader.IsDBNull(9) ? null : reader.GetInt64(9),
            reader.IsDBNull(10) ? null : reader.GetInt32(10),
            reader.IsDBNull(11) ? null : reader.GetInt32(11),
            OptionalString(reader, 12),
            OptionalString(reader, 13),
            OptionalString(reader, 14),
            reader.IsDBNull(15) ? null : reader.GetDouble(15),
            reader.IsDBNull(16) ? null : reader.GetDouble(16),
            OptionalString(reader, 17),
            reader.IsDBNull(18) ? null : reader.GetInt32(18),
            reader.IsDBNull(19) ? null : reader.GetDouble(19),
            reader.IsDBNull(20) ? null : reader.GetDouble(20),
            reader.IsDBNull(21) ? null : reader.GetInt32(21),
            OptionalString(reader, 22),
            OptionalString(reader, 23),
            reader.GetInt64(24) != 0,
            OptionalString(reader, 25),
            OptionalString(reader, 26),
            [],
            [],
            reader.IsDBNull(27) ? 0 : reader.GetInt32(27),
            reader.IsDBNull(28) ? 0 : reader.GetInt32(28),
            OptionalString(reader, 29));
        await reader.DisposeAsync().ConfigureAwait(false);

        var tags = await LoadTagsAsync(connection, photoId, cancellationToken).ConfigureAwait(false);
        var albums = await LoadAlbumNamesAsync(connection, photoId, cancellationToken).ConfigureAwait(false);
        return details with { Tags = tags, Albums = albums };
    }

    public async Task<IReadOnlyList<PhotoFileRef>> GetFilesAsync(IReadOnlyList<long> photoIds, CancellationToken cancellationToken)
    {
        if (photoIds.Count == 0)
            return [];

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<PhotoFileRef>(photoIds.Count);
        foreach (var chunk in photoIds.Chunk(200))
        {
            await using var command = connection.CreateCommand();
            var names = new string[chunk.Length];
            for (var i = 0; i < chunk.Length; i++)
            {
                names[i] = "$p" + i;
                Add(command, names[i], chunk[i]);
            }

            command.CommandText = $"""
                SELECT id, file_path, file_name, extension, is_deleted, recycle_path, taken_utc, camera_model
                FROM photos WHERE id IN ({string.Join(", ", names)})
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(new PhotoFileRef(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt64(4) != 0,
                    OptionalString(reader, 5),
                    OptionalString(reader, 6),
                    OptionalString(reader, 7)));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<FolderNode>> GetFoldersAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, parent_id, name, path, photo_count FROM folders ORDER BY path";
        var folders = new List<FolderNode>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            folders.Add(new FolderNode(
                reader.GetInt64(0),
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4)));
        }

        return folders;
    }

    public async Task AddManualTagAsync(long photoId, string tag, CancellationToken cancellationToken)
    {
        var name = NormalizeTag(tag);
        if (name is null)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await InsertTagLinkAsync(connection, transaction, photoId, name, "manual", isAuto: false, cancellationToken).ConfigureAwait(false);
        await RefreshSearchAsync(connection, transaction, photoId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await WriteSidecarAsync(photoId, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveManualTagAsync(long photoId, string tag, CancellationToken cancellationToken)
    {
        var name = NormalizeTag(tag);
        if (name is null)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM photo_tags
            WHERE photo_id = $photo AND source = 'manual'
              AND tag_id = (SELECT id FROM tags WHERE name = $name)
            """;
        Add(command, "$photo", photoId);
        Add(command, "$name", name);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await RefreshSearchAsync(connection, transaction, photoId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await WriteSidecarAsync(photoId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AlbumSummary>> GetAlbumsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.id, a.name,
                   (SELECT COUNT(*) FROM album_photos ap JOIN photos p ON p.id = ap.photo_id
                    WHERE ap.album_id = a.id AND p.is_deleted = 0),
                   ifnull(a.kind, 'manual'),
                   a.rule_key
            FROM albums a
            ORDER BY CASE ifnull(a.kind, 'manual') WHEN 'smart' THEN 0 ELSE 1 END, a.name COLLATE NOCASE
            """;
        var albums = new List<AlbumSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var rule = reader.IsDBNull(4) ? null : reader.GetString(4);
            albums.Add(new AlbumSummary(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), rule));
        }
        return albums;
    }

    public async Task<long> CreateAlbumAsync(string name, CancellationToken cancellationToken)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("Le nom de l'album est vide.", nameof(name));

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO albums(name, created_utc) VALUES ($name, $now) RETURNING id;
            """;
        Add(command, "$name", trimmed);
        Add(command, "$now", Timestamps.NowUtc());
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task AddToAlbumAsync(long albumId, IReadOnlyList<long> photoIds, CancellationToken cancellationToken)
    {
        if (photoIds.Count == 0)
            return;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO album_photos(album_id, photo_id, sort_order) VALUES ($album, $photo, 0)
            ON CONFLICT DO NOTHING
            """;
        var album = command.CreateParameter();
        album.ParameterName = "$album";
        album.Value = albumId;
        command.Parameters.Add(album);
        var photo = command.CreateParameter();
        photo.ParameterName = "$photo";
        command.Parameters.Add(photo);

        foreach (var id in photoIds.Distinct())
        {
            photo.Value = id;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await RefreshSearchAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateFileLocationAsync(long photoId, string filePath, string fileName, long folderId, string modifiedUtc, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE photos
            SET file_path = $path, file_name = $name, extension = $ext, folder_id = $folder, modified_utc = $modified
            WHERE id = $id
            """;
        Add(command, "$path", SqlPaths.Normalize(filePath));
        Add(command, "$name", fileName);
        Add(command, "$ext", PhotoFormats.NormalizeExtension(Path.GetExtension(fileName)));
        Add(command, "$folder", folderId);
        Add(command, "$modified", modifiedUtc);
        Add(command, "$id", photoId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await RefreshSearchAsync(connection, transaction, photoId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkRecycledAsync(long photoId, string? recyclePath, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE photos
            SET is_deleted = 1, deleted_utc = $now, recycle_path = $recycle
            WHERE id = $id
            """;
        Add(command, "$now", Timestamps.NowUtc());
        Add(command, "$recycle", recyclePath);
        Add(command, "$id", photoId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkRestoredAsync(long photoId, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE photos
            SET is_deleted = 0, deleted_utc = NULL, recycle_path = NULL
            WHERE id = $id
            """;
        Add(command, "$id", photoId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeletePermanentlyAsync(long photoId, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM photos WHERE id = $id";
        Add(command, "$id", photoId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.Parameters.Clear();
        command.CommandText = """
            DELETE FROM duplicate_groups
            WHERE id NOT IN (SELECT group_id FROM duplicate_members)
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ContentHashRef>> GetContentHashesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, content_hash
            FROM photos
            WHERE is_deleted = 0 AND content_hash IS NOT NULL AND content_hash <> ''
            ORDER BY content_hash, id
            """;
        var hashes = new List<ContentHashRef>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            hashes.Add(new ContentHashRef(reader.GetInt64(0), reader.GetString(1)));
        return hashes;
    }

    public async Task<IReadOnlyList<PhashEntry>> GetPerceptualHashesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, perceptual_hash
            FROM photos
            WHERE is_deleted = 0 AND perceptual_hash IS NOT NULL
            """;
        var entries = new List<PhashEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            entries.Add(new PhashEntry(reader.GetInt64(0), PerceptualHashMath.ToUnsigned(reader.GetInt64(1))));
        return entries;
    }

    public async Task ReplaceDuplicateGroupsAsync(DuplicateKind kind, IReadOnlyList<DuplicateGroupDraft> groups, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)(await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false));
        await using var deleteMembers = connection.CreateCommand();
        deleteMembers.Transaction = transaction;
        deleteMembers.CommandText = """
            DELETE FROM duplicate_members
            WHERE group_id IN (SELECT id FROM duplicate_groups WHERE kind = $kind)
            """;
        Add(deleteMembers, "$kind", kind.ToString());
        await deleteMembers.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var deleteGroups = connection.CreateCommand();
        deleteGroups.Transaction = transaction;
        deleteGroups.CommandText = "DELETE FROM duplicate_groups WHERE kind = $kind";
        Add(deleteGroups, "$kind", kind.ToString());
        await deleteGroups.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var insertGroup = connection.CreateCommand();
        insertGroup.Transaction = transaction;
        insertGroup.CommandText = """
            INSERT INTO duplicate_groups(kind, group_key, created_utc) VALUES ($kind, $key, $now) RETURNING id
            """;
        await using var insertMember = connection.CreateCommand();
        insertMember.Transaction = transaction;
        insertMember.CommandText = """
            INSERT INTO duplicate_members(group_id, photo_id, distance) VALUES ($group, $photo, $distance)
            """;

        foreach (var group in groups)
        {
            insertGroup.Parameters.Clear();
            Add(insertGroup, "$kind", kind.ToString());
            Add(insertGroup, "$key", group.Key);
            Add(insertGroup, "$now", Timestamps.NowUtc());
            var groupId = Convert.ToInt64(await insertGroup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            foreach (var member in group.Members)
            {
                insertMember.Parameters.Clear();
                Add(insertMember, "$group", groupId);
                Add(insertMember, "$photo", member.PhotoId);
                Add(insertMember, "$distance", member.Distance);
                await insertMember.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DuplicateGroup>> GetDuplicateGroupsAsync(DuplicateKind? kind, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT g.id, g.kind, g.group_key, m.photo_id, m.distance, p.file_path, p.file_name, p.file_size, p.thumbnail_path
            FROM duplicate_groups g
            JOIN duplicate_members m ON m.group_id = g.id
            JOIN photos p ON p.id = m.photo_id AND p.is_deleted = 0
            WHERE ($kind IS NULL OR g.kind = $kind)
            ORDER BY g.id, m.distance, p.file_name
            """;
        Add(command, "$kind", kind?.ToString());
        var map = new Dictionary<long, (DuplicateKind Kind, string Key, List<DuplicateMember> Members)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            if (!map.TryGetValue(id, out var bucket))
            {
                bucket = (Enum.Parse<DuplicateKind>(reader.GetString(1)), reader.GetString(2), []);
                map[id] = bucket;
            }

            bucket.Members.Add(new DuplicateMember(
                reader.GetInt64(3),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt64(7),
                OptionalString(reader, 8),
                reader.GetInt32(4)));
        }

        return map
            .Where(static pair => pair.Value.Members.Count > 1)
            .Select(pair => new DuplicateGroup(pair.Key, pair.Value.Kind, pair.Value.Key, pair.Value.Members))
            .ToList();
    }

    public async Task RecordBackupAsync(BackupReport report, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO backup_runs(started_utc, finished_utc, destination, copied, skipped, failed, bytes_copied, status, report)
            VALUES ($started, $finished, $destination, $copied, $skipped, $failed, $bytes, $status, $report)
            """;
        Add(command, "$started", report.StartedUtc);
        Add(command, "$finished", report.FinishedUtc);
        Add(command, "$destination", report.Destination);
        Add(command, "$copied", report.Copied);
        Add(command, "$skipped", report.Skipped);
        Add(command, "$failed", report.Failed);
        Add(command, "$bytes", report.BytesCopied);
        Add(command, "$status", report.Status);
        Add(command, "$report", string.Join('\n', report.Errors.Take(50)));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BackupReport>> GetBackupHistoryAsync(int take, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT started_utc, finished_utc, destination, copied, skipped, failed, bytes_copied, status, report
            FROM backup_runs
            ORDER BY id DESC
            LIMIT $take
            """;
        Add(command, "$take", take);
        var history = new List<BackupReport>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var report = OptionalString(reader, 8);
            history.Add(new BackupReport(
                reader.GetString(0),
                OptionalString(reader, 1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetInt64(6),
                reader.GetString(7),
                string.IsNullOrWhiteSpace(report) ? [] : report.Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        }

        return history;
    }

    public async Task<float[]?> GetEmbeddingAsync(long photoId, string provider, CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT vector FROM photo_embeddings WHERE photo_id = $id AND provider = $provider";
        Add(command, "$id", photoId);
        Add(command, "$provider", provider);
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is byte[] bytes ? BytesToFloats(bytes) : null;
    }

    private async Task<PhotoPage> QueryCoreAsync(PhotoQuery query, bool useFts, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(query.Take, 1, 500);
        var skip = Math.Max(0, query.Skip);
        var where = new List<string>();
        var fts = useFts ? FtsQuery.Build(query.SearchText) : null;

        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        where.Add("p.is_deleted = $deleted");
        Add(command, "$deleted", query.OnlyDeleted ? 1 : 0);

        if (query.FolderId is long folderId)
        {
            Add(command, "$folder", folderId);
            where.Add(query.IncludeSubfolders
                ? """
                  p.folder_id IN (
                      WITH RECURSIVE tree(id) AS (
                          SELECT id FROM folders WHERE id = $folder
                          UNION ALL
                          SELECT f.id FROM folders f JOIN tree t ON f.parent_id = t.id
                      )
                      SELECT id FROM tree)
                  """
                : "p.folder_id = $folder");
        }

        if (query.AlbumId is long albumId)
        {
            Add(command, "$album", albumId);
            where.Add("p.id IN (SELECT photo_id FROM album_photos WHERE album_id = $album)");
        }

        if (fts is not null)
        {
            Add(command, "$fts", fts);
            where.Add("p.id IN (SELECT rowid FROM photos_fts WHERE photos_fts MATCH $fts)");
        }
        else if (!useFts && !string.IsNullOrWhiteSpace(query.SearchText))
        {
            Add(command, "$like", SqlPaths.ContainsPattern(query.SearchText.Trim()));
            where.Add("p.file_name LIKE $like ESCAPE '\\'");
        }

        if (!string.IsNullOrWhiteSpace(query.TakenFrom))
        {
            Add(command, "$from", query.TakenFrom + "T00:00:00");
            where.Add("COALESCE(p.taken_utc, p.modified_utc) >= $from");
        }

        if (!string.IsNullOrWhiteSpace(query.TakenTo))
        {
            Add(command, "$to", query.TakenTo + "T23:59:59");
            where.Add("COALESCE(p.taken_utc, p.modified_utc) <= $to");
        }

        if (!string.IsNullOrWhiteSpace(query.CameraContains))
        {
            Add(command, "$camera", SqlPaths.ContainsPattern(query.CameraContains.Trim()));
            where.Add("(ifnull(p.camera_model, '') LIKE $camera ESCAPE '\\' OR ifnull(p.camera_make, '') LIKE $camera ESCAPE '\\')");
        }

        if (!string.IsNullOrWhiteSpace(query.Extension))
        {
            var extension = PhotoFormats.NormalizeExtension(query.Extension);
            if (extension is ".jpg" or ".jpeg" or ".jpe" or ".jfif")
                where.Add("p.extension IN ('.jpg', '.jpeg', '.jpe', '.jfif')");
            else if (extension is ".tif" or ".tiff")
                where.Add("p.extension IN ('.tif', '.tiff')");
            else if (extension.Equals("raw", StringComparison.OrdinalIgnoreCase) || PhotoFormats.IsRawExtension(extension))
                where.Add("p.extension IN ('.cr2', '.cr3', '.nef', '.nrw', '.arw', '.srf', '.sr2', '.orf', '.rw2', '.dng', '.raf', '.pef', '.srw', '.raw', '.rwl', '.3fr', '.fff', '.iiq')");
            else
            {
                Add(command, "$ext", extension);
                where.Add("p.extension = $ext");
            }
        }

        if (query.MinSize is long minSize)
        {
            Add(command, "$min", minSize);
            where.Add("p.file_size >= $min");
        }

        if (query.MaxSize is long maxSize)
        {
            Add(command, "$max", maxSize);
            where.Add("p.file_size <= $max");
        }

        if (query.OnlyNeedsFix)
            where.Add("(p.taken_utc IS NULL OR p.index_error IS NOT NULL OR p.thumbnail_path IS NULL OR p.thumbnail_path = '')");

        var order = query.Sort switch
        {
            PhotoSort.TakenAsc => "COALESCE(p.taken_utc, p.modified_utc) ASC, p.id ASC",
            PhotoSort.NameAsc => "p.file_name COLLATE NOCASE ASC, p.id ASC",
            PhotoSort.NameDesc => "p.file_name COLLATE NOCASE DESC, p.id ASC",
            PhotoSort.SizeAsc => "p.file_size ASC, p.id ASC",
            PhotoSort.SizeDesc => "p.file_size DESC, p.id ASC",
            _ => "COALESCE(p.taken_utc, p.modified_utc) DESC, p.id ASC"
        };

        var filter = string.Join(" AND ", where);
        int? total = null;
        if (query.IncludeTotal)
        {
            command.CommandText = $"SELECT COUNT(*) FROM photos p WHERE {filter}";
            total = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        }

        command.CommandText = $"""
            SELECT {SummaryColumns}
            FROM photos p
            WHERE {filter}
            ORDER BY {order}
            LIMIT $take OFFSET $skip
            """;
        Add(command, "$take", take);
        Add(command, "$skip", skip);
        var items = await ReadSummariesAsync(command, cancellationToken).ConfigureAwait(false);
        return new PhotoPage(items, total);
    }

    private static async Task<List<PhotoSummary>> ReadSummariesAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        var items = new List<PhotoSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            items.Add(ReadSummary(reader));
        return items;
    }

    private static async Task<IReadOnlyList<TagRef>> LoadTagsAsync(SqliteConnection connection, long photoId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, pt.source
            FROM photo_tags pt
            JOIN tags t ON t.id = pt.tag_id
            WHERE pt.photo_id = $id
            ORDER BY pt.source, t.name COLLATE NOCASE
            """;
        Add(command, "$id", photoId);
        var tags = new List<TagRef>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            tags.Add(new TagRef(reader.GetString(0), reader.GetString(1)));
        return tags;
    }

    private static async Task<IReadOnlyList<string>> LoadAlbumNamesAsync(SqliteConnection connection, long photoId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.name
            FROM album_photos ap
            JOIN albums a ON a.id = ap.album_id
            WHERE ap.photo_id = $id
            ORDER BY a.name COLLATE NOCASE
            """;
        Add(command, "$id", photoId);
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            names.Add(reader.GetString(0));
        return names;
    }

    private static string? OptionalString(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
