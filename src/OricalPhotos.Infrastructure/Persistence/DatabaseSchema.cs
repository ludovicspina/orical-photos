using System.Text;

namespace OricalPhotos.Infrastructure.Persistence;

/// <summary>
/// Schéma SQLite de l'index. Les dates sont des textes ISO triables (yyyy-MM-ddTHH:mm:ss).
/// La recherche plein texte est une table FTS5 externe synchronisée par triggers.
/// </summary>
internal static class DatabaseSchema
{
    public const string Sql = """
        PRAGMA user_version = 1;

        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS folders (
            id INTEGER PRIMARY KEY,
            path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            name TEXT NOT NULL,
            parent_id INTEGER REFERENCES folders(id) ON DELETE SET NULL,
            photo_count INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS photos (
            id INTEGER PRIMARY KEY,
            folder_id INTEGER NOT NULL REFERENCES folders(id),
            file_path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            file_name TEXT NOT NULL,
            extension TEXT NOT NULL,
            file_size INTEGER NOT NULL,
            modified_utc TEXT NOT NULL,
            indexed_utc TEXT NOT NULL,
            content_hash TEXT,
            perceptual_hash INTEGER,
            width INTEGER,
            height INTEGER,
            taken_utc TEXT,
            camera_make TEXT,
            camera_model TEXT,
            lens TEXT,
            focal_length REAL,
            aperture REAL,
            exposure_time TEXT,
            iso INTEGER,
            latitude REAL,
            longitude REAL,
            orientation INTEGER,
            thumbnail_path TEXT,
            index_error TEXT,
            rating INTEGER NOT NULL DEFAULT 0,
            flag INTEGER NOT NULL DEFAULT 0,
            caption TEXT,
            is_deleted INTEGER NOT NULL DEFAULT 0,
            deleted_utc TEXT,
            recycle_path TEXT,
            scan_generation INTEGER NOT NULL DEFAULT 0
        );

        CREATE INDEX IF NOT EXISTS ix_photos_folder ON photos(folder_id, is_deleted);
        CREATE INDEX IF NOT EXISTS ix_photos_taken ON photos(taken_utc);
        CREATE INDEX IF NOT EXISTS ix_photos_hash ON photos(content_hash);
        CREATE INDEX IF NOT EXISTS ix_photos_phash ON photos(perceptual_hash);
        CREATE INDEX IF NOT EXISTS ix_photos_generation ON photos(scan_generation);
        CREATE INDEX IF NOT EXISTS ix_photos_extension ON photos(extension);

        CREATE TABLE IF NOT EXISTS tags (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            is_auto INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS photo_tags (
            photo_id INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            PRIMARY KEY (photo_id, tag_id, source)
        );

        CREATE TABLE IF NOT EXISTS albums (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            description TEXT,
            kind TEXT NOT NULL DEFAULT 'manual',
            rule_key TEXT
        );

        CREATE TABLE IF NOT EXISTS album_photos (
            album_id INTEGER NOT NULL REFERENCES albums(id) ON DELETE CASCADE,
            photo_id INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            sort_order INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (album_id, photo_id)
        );

        CREATE TABLE IF NOT EXISTS photo_search (
            photo_id INTEGER PRIMARY KEY REFERENCES photos(id) ON DELETE CASCADE,
            search_text TEXT NOT NULL
        );

        CREATE VIRTUAL TABLE IF NOT EXISTS photos_fts USING fts5(
            search_text,
            content='photo_search',
            content_rowid='photo_id',
            tokenize = "unicode61 remove_diacritics 2"
        );

        CREATE TRIGGER IF NOT EXISTS photo_search_ai AFTER INSERT ON photo_search BEGIN
            INSERT INTO photos_fts(rowid, search_text) VALUES (new.photo_id, new.search_text);
        END;

        CREATE TRIGGER IF NOT EXISTS photo_search_ad AFTER DELETE ON photo_search BEGIN
            INSERT INTO photos_fts(photos_fts, rowid, search_text) VALUES ('delete', old.photo_id, old.search_text);
        END;

        CREATE TRIGGER IF NOT EXISTS photo_search_au AFTER UPDATE ON photo_search BEGIN
            INSERT INTO photos_fts(photos_fts, rowid, search_text) VALUES ('delete', old.photo_id, old.search_text);
            INSERT INTO photos_fts(rowid, search_text) VALUES (new.photo_id, new.search_text);
        END;

        CREATE TABLE IF NOT EXISTS phash_bands (
            photo_id INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            band INTEGER NOT NULL,
            value INTEGER NOT NULL,
            PRIMARY KEY (photo_id, band)
        );

        CREATE INDEX IF NOT EXISTS ix_phash_bands ON phash_bands(band, value);

        CREATE TABLE IF NOT EXISTS photo_embeddings (
            photo_id INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            provider TEXT NOT NULL,
            dimensions INTEGER NOT NULL,
            vector BLOB NOT NULL,
            created_utc TEXT NOT NULL,
            PRIMARY KEY (photo_id, provider)
        );

        CREATE TABLE IF NOT EXISTS duplicate_groups (
            id INTEGER PRIMARY KEY,
            kind TEXT NOT NULL,
            group_key TEXT NOT NULL,
            created_utc TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_duplicate_kind ON duplicate_groups(kind);

        CREATE TABLE IF NOT EXISTS duplicate_members (
            group_id INTEGER NOT NULL REFERENCES duplicate_groups(id) ON DELETE CASCADE,
            photo_id INTEGER NOT NULL REFERENCES photos(id) ON DELETE CASCADE,
            distance INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (group_id, photo_id)
        );

        CREATE TABLE IF NOT EXISTS backup_runs (
            id INTEGER PRIMARY KEY,
            started_utc TEXT NOT NULL,
            finished_utc TEXT,
            destination TEXT NOT NULL,
            copied INTEGER NOT NULL,
            skipped INTEGER NOT NULL,
            failed INTEGER NOT NULL,
            bytes_copied INTEGER NOT NULL,
            status TEXT NOT NULL,
            report TEXT
        );
        """;

    public static IEnumerable<string> Split(string script)
    {
        var current = new StringBuilder();
        var blockDepth = 0;
        foreach (var rawLine in script.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (blockDepth == 0 && trimmed.StartsWith("--", StringComparison.Ordinal))
                continue;

            current.AppendLine(rawLine);
            // Les triggers contiennent des ';' entre BEGIN et END : on ne coupe pas le bloc.
            if (trimmed.Contains("BEGIN", StringComparison.OrdinalIgnoreCase))
                blockDepth++;
            if (trimmed.Contains("END", StringComparison.OrdinalIgnoreCase))
                blockDepth = Math.Max(0, blockDepth - 1);

            if (blockDepth == 0 && trimmed.EndsWith(';'))
            {
                var statement = current.ToString().Trim();
                if (statement.Length > 0)
                    yield return statement;
                current.Clear();
            }
        }
    }
}
