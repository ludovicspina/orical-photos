using OricalPhotos.Core.Text;

namespace OricalPhotos.Infrastructure.Backup;

public sealed record BackupImportReport(
    int Copied,
    int AlreadyThere,
    int Failed,
    IReadOnlyList<string> ImportedPaths,
    IReadOnlyList<string> Errors);

/// <summary>
/// Lit une sauvegarde et recopie dans la bibliothèque les photos qui n'y sont plus.
/// </summary>
public static class BackupRestore
{
    public static IReadOnlyList<string> ListPhotos(string backupRoot)
    {
        if (string.IsNullOrWhiteSpace(backupRoot) || !Directory.Exists(backupRoot))
            return [];

        var photos = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(backupRoot, "*", options))
        {
            if (IsServiceFile(file) || !PhotoFormats.IsSupported(file))
                continue;
            photos.Add(file);
        }

        photos.Sort(StringComparer.OrdinalIgnoreCase);
        return photos;
    }

    public static BackupImportReport ImportMissing(string backupRoot, string libraryRoot)
    {
        Directory.CreateDirectory(libraryRoot);
        var copied = 0;
        var already = 0;
        var failed = 0;
        var imported = new List<string>();
        var errors = new List<string>();
        var root = Path.GetFullPath(backupRoot);

        foreach (var source in ListPhotos(root))
        {
            try
            {
                var relative = Path.GetRelativePath(root, source);
                if (relative.StartsWith("..", StringComparison.Ordinal))
                    continue;

                var target = Path.GetFullPath(Path.Combine(libraryRoot, relative));
                if (string.Equals(target, Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length)
                {
                    already++;
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
                CopySidecar(source, target);
                copied++;
                imported.Add(target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed++;
                if (errors.Count < 30)
                    errors.Add($"{Path.GetFileName(source)} : {exception.Message}");
            }
        }

        return new BackupImportReport(copied, already, failed, imported, errors);
    }

    private static bool IsServiceFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith('.'))
            return true;

        var marker = $"{Path.DirectorySeparatorChar}.orical{Path.DirectorySeparatorChar}";
        return path.Contains(marker, StringComparison.OrdinalIgnoreCase);
    }

    private static void CopySidecar(string source, string target)
    {
        var sidecar = source + ".xmp";
        if (!File.Exists(sidecar))
        {
            var legacy = Path.ChangeExtension(source, ".xmp");
            if (legacy is null || !File.Exists(legacy))
                return;
            sidecar = legacy;
        }

        File.Copy(sidecar, target + ".xmp", overwrite: true);
    }
}
