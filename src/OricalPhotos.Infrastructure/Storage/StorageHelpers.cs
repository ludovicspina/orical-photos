using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;

namespace OricalPhotos.Infrastructure.Storage;

internal static class SqlPaths
{
    public static string Normalize(string path) => Path.GetFullPath(path);

    /// <summary>Motif LIKE préfixé, avec '\' comme caractère d'échappement.</summary>
    public static string PrefixPattern(string root)
    {
        var full = Normalize(root).TrimEnd(Path.DirectorySeparatorChar);
        return Escape(full) + "\\\\%";
    }

    public static string ContainsPattern(string text) => "%" + Escape(text) + "%";

    private static string Escape(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}

internal static class FileNames
{
    public static string Unique(string path)
    {
        if (!File.Exists(path))
            return path;

        var directory = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var index = 1; index < 10_000; index++)
        {
            var candidate = Path.Combine(directory, $"{name}_{index}{extension}");
            if (!File.Exists(candidate))
                return candidate;
        }

        throw new IOException($"Aucun nom libre pour « {path} ».");
    }

    public static void MoveAcrossVolumes(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        try
        {
            File.Move(source, destination);
        }
        catch (IOException)
        {
            File.Copy(source, destination, overwrite: false);
            File.Delete(source);
        }
    }
}

/// <summary>Crée la chaîne de dossiers et retourne l'identifiant du dossier feuille.</summary>
internal static class FolderHierarchy
{
    public static async Task<long> EnsureAsync(
        IPhotoRepository repository,
        string directory,
        string? libraryRoot,
        Dictionary<string, long> cache,
        CancellationToken cancellationToken)
    {
        directory = SqlPaths.Normalize(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (cache.TryGetValue(directory, out var cached))
            return cached;

        long? parentId = null;
        var parent = Path.GetDirectoryName(directory);
        var root = string.IsNullOrWhiteSpace(libraryRoot)
            ? null
            : SqlPaths.Normalize(libraryRoot).TrimEnd(Path.DirectorySeparatorChar);

        if (!string.IsNullOrEmpty(parent)
            && !string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)
            && root is not null
            && (parent.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)))
        {
            parentId = await EnsureAsync(repository, parent, root, cache, cancellationToken).ConfigureAwait(false);
        }

        var name = Path.GetFileName(directory);
        if (string.IsNullOrEmpty(name))
            name = directory;

        var id = await repository.UpsertFolderAsync(new FolderDraft(directory, name, parentId), cancellationToken)
            .ConfigureAwait(false);
        cache[directory] = id;
        return id;
    }
}
