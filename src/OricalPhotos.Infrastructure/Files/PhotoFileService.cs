using Microsoft.Extensions.Logging;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Metadata;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Files;

internal sealed class PhotoFileService : IPhotoFileService
{
    private readonly IPhotoRepository _repository;
    private readonly ISettingsService _settings;
    private readonly IAppPaths _paths;
    private readonly ILogger<PhotoFileService> _logger;

    public PhotoFileService(
        IPhotoRepository repository,
        ISettingsService settings,
        IAppPaths paths,
        ILogger<PhotoFileService> logger)
    {
        _repository = repository;
        _settings = settings;
        _paths = paths;
        _logger = logger;
    }

    public async Task<FileOperationResult> RenameManyAsync(IReadOnlyList<long> photoIds, string pattern, CancellationToken cancellationToken)
    {
        var files = await _repository.GetFilesAsync(photoIds, cancellationToken).ConfigureAwait(false);
        var succeeded = 0;
        var errors = new List<string>();
        var index = 1;
        foreach (var file in files.Where(static file => !file.IsDeleted))
        {
            try
            {
                var newName = RenamePattern.Apply(pattern, file.FileName, file.TakenAt, file.CameraModel, index++);
                var directory = Path.GetDirectoryName(file.FilePath)!;
                var target = FileNames.Unique(Path.Combine(directory, newName));
                if (string.Equals(target, file.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    succeeded++;
                    continue;
                }

                FileNames.MoveAcrossVolumes(file.FilePath, target);
                XmpSidecar.MoveWithPhoto(file.FilePath, target);
                var modified = Timestamps.FromFileTimeUtc(File.GetLastWriteTimeUtc(target));
                var folderId = await EnsureFolderAsync(directory, cancellationToken).ConfigureAwait(false);
                await _repository.UpdateFileLocationAsync(file.Id, target, Path.GetFileName(target), folderId, modified, cancellationToken)
                    .ConfigureAwait(false);
                succeeded++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.LogWarning(exception, "Renommage impossible pour {Path}", file.FilePath);
                errors.Add($"{file.FileName}: {exception.Message}");
            }
        }

        return new FileOperationResult(succeeded, errors.Count, errors);
    }

    public async Task<FileOperationResult> MoveManyAsync(IReadOnlyList<long> photoIds, string destinationDirectory, CancellationToken cancellationToken)
    {
        var destination = SqlPaths.Normalize(destinationDirectory);
        Directory.CreateDirectory(destination);
        var files = await _repository.GetFilesAsync(photoIds, cancellationToken).ConfigureAwait(false);
        var succeeded = 0;
        var errors = new List<string>();
        var folderId = await EnsureFolderAsync(destination, cancellationToken).ConfigureAwait(false);

        foreach (var file in files.Where(static file => !file.IsDeleted))
        {
            try
            {
                var target = FileNames.Unique(Path.Combine(destination, file.FileName));
                FileNames.MoveAcrossVolumes(file.FilePath, target);
                XmpSidecar.MoveWithPhoto(file.FilePath, target);
                var modified = Timestamps.FromFileTimeUtc(File.GetLastWriteTimeUtc(target));
                await _repository.UpdateFileLocationAsync(file.Id, target, Path.GetFileName(target), folderId, modified, cancellationToken)
                    .ConfigureAwait(false);
                succeeded++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Déplacement impossible pour {Path}", file.FilePath);
                errors.Add($"{file.FileName}: {exception.Message}");
            }
        }

        await _repository.UpdateFolderCountsAsync(cancellationToken).ConfigureAwait(false);
        return new FileOperationResult(succeeded, errors.Count, errors);
    }

    public async Task<FileOperationResult> SoftDeleteManyAsync(IReadOnlyList<long> photoIds, CancellationToken cancellationToken)
    {
        var settings = await _settings.GetAsync(cancellationToken).ConfigureAwait(false);
        var files = await _repository.GetFilesAsync(photoIds, cancellationToken).ConfigureAwait(false);
        var succeeded = 0;
        var errors = new List<string>();

        foreach (var file in files.Where(static file => !file.IsDeleted))
        {
            try
            {
                if (!settings.ProtectDeletions)
                {
                    if (File.Exists(file.FilePath))
                        File.Delete(file.FilePath);
                    XmpSidecar.DeleteWithPhoto(file.FilePath);
                    await _repository.DeletePermanentlyAsync(file.Id, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    string? recyclePath = null;
                    if (File.Exists(file.FilePath))
                    {
                        Directory.CreateDirectory(_paths.RecycleDirectory);
                        recyclePath = FileNames.Unique(Path.Combine(_paths.RecycleDirectory, $"{file.Id}_{file.FileName}"));
                        FileNames.MoveAcrossVolumes(file.FilePath, recyclePath);
                        XmpSidecar.MoveWithPhoto(file.FilePath, recyclePath);
                    }

                    await _repository.MarkRecycledAsync(file.Id, recyclePath, cancellationToken).ConfigureAwait(false);
                }

                succeeded++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Suppression impossible pour {Path}", file.FilePath);
                errors.Add($"{file.FileName}: {exception.Message}");
            }
        }

        await _repository.UpdateFolderCountsAsync(cancellationToken).ConfigureAwait(false);
        return new FileOperationResult(succeeded, errors.Count, errors);
    }

    public async Task<FileOperationResult> RestoreAsync(long photoId, CancellationToken cancellationToken)
    {
        var files = await _repository.GetFilesAsync([photoId], cancellationToken).ConfigureAwait(false);
        var file = files.FirstOrDefault();
        if (file is null)
            return new FileOperationResult(0, 1, ["Photo introuvable."]);
        if (string.IsNullOrWhiteSpace(file.RecyclePath) || !File.Exists(file.RecyclePath))
            return new FileOperationResult(0, 1, ["La copie de protection est introuvable."]);

        try
        {
            var target = FileNames.Unique(file.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            FileNames.MoveAcrossVolumes(file.RecyclePath, target);
            XmpSidecar.MoveWithPhoto(file.RecyclePath, target);
            var modified = Timestamps.FromFileTimeUtc(File.GetLastWriteTimeUtc(target));
            var folderId = await EnsureFolderAsync(Path.GetDirectoryName(target)!, cancellationToken).ConfigureAwait(false);
            await _repository.UpdateFileLocationAsync(file.Id, target, Path.GetFileName(target), folderId, modified, cancellationToken)
                .ConfigureAwait(false);
            await _repository.MarkRestoredAsync(file.Id, cancellationToken).ConfigureAwait(false);
            await _repository.UpdateFolderCountsAsync(cancellationToken).ConfigureAwait(false);
            return new FileOperationResult(1, 0, []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Restauration impossible pour {Id}", photoId);
            return new FileOperationResult(0, 1, [exception.Message]);
        }
    }

    public void Open(string path)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    public void Reveal(string path)
    {
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    private async Task<long> EnsureFolderAsync(string directory, CancellationToken cancellationToken)
    {
        var settings = await _settings.GetAsync(cancellationToken).ConfigureAwait(false);
        var cache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        return await FolderHierarchy.EnsureAsync(_repository, directory, settings.LibraryRoot, cache, cancellationToken)
            .ConfigureAwait(false);
    }
}
