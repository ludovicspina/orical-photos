using OricalPhotos.Core.Text;
using Windows.Devices.Enumeration;
using Windows.Devices.Portable;
using Windows.Storage;
using Windows.Storage.Search;

namespace OricalPhotos.App.Devices;

public sealed record PhoneTransferReport(
    int Copied,
    int Deleted,
    int Failed,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> PhotoPaths);

/// <summary>
/// Copie les photos et vidéos d'un téléphone (Android, iPhone ou clé) vers la bibliothèque,
/// puis les efface de l'appareil une fois la copie vérifiée. Passe par le dossier Windows,
/// pas par une API propre à un système.
/// </summary>
public static class PhoneTransfer
{
    public static async Task<IReadOnlyList<DeviceInformation>> ListDevicesAsync()
    {
        try
        {
            return await DeviceInformation.FindAllAsync(StorageDevice.GetDeviceSelector());
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static StorageFolder? OpenDevice(DeviceInformation device)
    {
        try
        {
            return StorageDevice.FromId(device.Id);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<PhoneTransferReport> RunAsync(
        StorageFolder source,
        string libraryRoot,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(source.Path)
            && source.Path.StartsWith(libraryRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Ce dossier est déjà dans la bibliothèque.");

        var destinationPath = Path.Combine(libraryRoot, "Telephone", DateTime.Now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(destinationPath);
        var destination = await StorageFolder.GetFolderFromPathAsync(destinationPath);
        var files = await ListMediaAsync(source).ConfigureAwait(true);
        var errors = new List<string>();
        var photos = new List<string>();
        var copied = 0;
        var deleted = 0;
        var failed = 0;

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[index];
            progress?.Report($"{index + 1} / {files.Count}  {file.Name}");
            try
            {
                var sourceSize = (await file.GetBasicPropertiesAsync()).Size;
                if (sourceSize == 0)
                {
                    failed++;
                    errors.Add($"{file.Name} : fichier vide, laissé sur le téléphone.");
                    continue;
                }

                var copiedFile = await CopyOrReuseAsync(destination, file, sourceSize).ConfigureAwait(true);
                if (copiedFile is null)
                {
                    failed++;
                    errors.Add($"{file.Name} : copie incomplète, laissé sur le téléphone.");
                    continue;
                }

                copied++;
                if (PhotoFormats.IsSupported(copiedFile.Path) || PhotoFormats.IsSupported(copiedFile.Name))
                    photos.Add(copiedFile.Path);

                if (await TryDeleteAsync(file).ConfigureAwait(true))
                    deleted++;
                else
                {
                    failed++;
                    errors.Add($"{file.Name} : copié, mais toujours sur le téléphone.");
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
                if (errors.Count < 30)
                    errors.Add($"{file.Name} : {exception.Message}");
            }
        }

        return new PhoneTransferReport(copied, deleted, failed, errors, photos);
    }

    private static async Task<IReadOnlyList<StorageFile>> ListMediaAsync(StorageFolder source)
    {
        try
        {
            var filters = new List<string>();
            filters.AddRange([".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif"]);
            filters.AddRange([".cr2", ".cr3", ".nef", ".nrw", ".arw", ".orf", ".rw2", ".dng", ".raf", ".pef", ".srw", ".raw"]);
            filters.AddRange([".mp4", ".mov", ".m4v", ".3gp", ".avi", ".mkv"]);
            var options = new QueryOptions(CommonFileQuery.OrderByName, filters) { FolderDepth = FolderDepth.Deep };
            var found = await source.CreateFileQueryWithOptions(options).GetFilesAsync();
            if (found.Count > 0)
                return found;
        }
        catch (Exception)
        {
            // Certains téléphones refusent la recherche profonde.
        }

        var files = new List<StorageFile>();
        await WalkAsync(source, files, depth: 0).ConfigureAwait(true);
        return files;
    }

    private static async Task WalkAsync(StorageFolder folder, List<StorageFile> files, int depth)
    {
        if (depth > 6)
            return;

        IReadOnlyList<StorageFile> current;
        try
        {
            current = await folder.GetFilesAsync();
        }
        catch (Exception)
        {
            return;
        }

        foreach (var file in current)
        {
            if (PhotoFormats.IsPhoneMedia(file.Name))
                files.Add(file);
        }

        IReadOnlyList<StorageFolder> children;
        try
        {
            children = await folder.GetFoldersAsync();
        }
        catch (Exception)
        {
            return;
        }

        foreach (var child in children)
            await WalkAsync(child, files, depth + 1).ConfigureAwait(true);
    }

    private static async Task<StorageFile?> CopyOrReuseAsync(StorageFolder destination, StorageFile source, ulong sourceSize)
    {
        var existing = await FindAsync(destination, source.Name).ConfigureAwait(true);
        if (existing is not null && (await existing.GetBasicPropertiesAsync()).Size == sourceSize)
            return existing;

        var copied = await source.CopyAsync(destination, source.Name, NameCollisionOption.GenerateUniqueName);
        var copiedSize = (await copied.GetBasicPropertiesAsync()).Size;
        if (copiedSize == sourceSize)
            return copied;

        try
        {
            await copied.DeleteAsync(StorageDeleteOption.PermanentDelete);
        }
        catch (Exception)
        {
            // La copie incomplète reste signalée par le retour null.
        }

        return null;
    }

    private static async Task<StorageFile?> FindAsync(StorageFolder folder, string name)
    {
        try
        {
            return await folder.GetFileAsync(name);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<bool> TryDeleteAsync(StorageFile file)
    {
        try
        {
            await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
            return true;
        }
        catch (Exception)
        {
            try
            {
                await file.DeleteAsync(StorageDeleteOption.Default);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
