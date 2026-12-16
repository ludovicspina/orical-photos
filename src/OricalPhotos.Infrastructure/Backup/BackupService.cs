using System.Text.Json;
using Microsoft.Extensions.Logging;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Metadata;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Backup;

internal sealed class BackupService : IBackupService
{
    private readonly IPhotoRepository _repository;
    private readonly ISettingsService _settings;
    private readonly ILogger<BackupService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BackupService(IPhotoRepository repository, ISettingsService settings, ILogger<BackupService> logger)
    {
        _repository = repository;
        _settings = settings;
        _logger = logger;
    }

    public async Task<BackupReport> RunAsync(
        string libraryRoot,
        string destinationRoot,
        IProgress<IndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(destinationRoot))
            throw new InvalidOperationException("Aucun dossier de sauvegarde n'est configuré.");
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Une sauvegarde est déjà en cours.");

        var started = Timestamps.NowUtc();
        var destination = SqlPaths.Normalize(destinationRoot);
        Directory.CreateDirectory(destination);
        var root = SqlPaths.Normalize(libraryRoot);
        var copied = 0;
        var skipped = 0;
        var failed = 0;
        long bytes = 0;
        var errors = new List<string>();
        var seen = 0;

        try
        {
            const int pageSize = 200;
            var skip = 0;
            while (true)
            {
                var page = await _repository.ListActiveAsync(skip, pageSize, cancellationToken).ConfigureAwait(false);
                if (page.Count == 0)
                    break;

                foreach (var photo in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    seen++;
                    try
                    {
                        var source = photo.FilePath;
                        if (!File.Exists(source))
                        {
                            skipped++;
                            continue;
                        }

                        var relative = RelativePath(root, source, photo.FileName);
                        var target = Path.Combine(destination, relative);
                        var sourceInfo = new FileInfo(source);
                        if (File.Exists(target))
                        {
                            var targetInfo = new FileInfo(target);
                            if (targetInfo.Length == sourceInfo.Length
                                && targetInfo.LastWriteTimeUtc >= sourceInfo.LastWriteTimeUtc.AddSeconds(-2))
                            {
                                XmpSidecar.CopyWithPhoto(source, target);
                                skipped++;
                                continue;
                            }
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        var temporary = target + ".partial";
                        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        await using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
                        {
                            await input.CopyToAsync(output, 128 * 1024, cancellationToken).ConfigureAwait(false);
                        }

                        File.SetLastWriteTimeUtc(temporary, sourceInfo.LastWriteTimeUtc);
                        if (File.Exists(target))
                            File.Delete(target);
                        File.Move(temporary, target);
                        XmpSidecar.CopyWithPhoto(source, target);
                        copied++;
                        bytes += sourceInfo.Length;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        failed++;
                        if (errors.Count < 50)
                            errors.Add($"{photo.FileName}: {exception.Message}");
                        _logger.LogWarning(exception, "Sauvegarde impossible pour {Path}", photo.FilePath);
                    }

                    if (seen % 20 == 0)
                        progress?.Report(new IndexProgress("analyze", seen, copied, skipped, failed, photo.FilePath, false));
                }

                if (page.Count < pageSize)
                    break;
                skip += pageSize;
            }

            var status = failed == 0 ? "completed" : "completed_with_errors";
            var report = new BackupReport(started, Timestamps.NowUtc(), destination, copied, skipped, failed, bytes, status, errors);
            await PersistAsync(report, cancellationToken).ConfigureAwait(false);
            progress?.Report(new IndexProgress("done", seen, copied, skipped, failed, null, true));
            _logger.LogInformation("Sauvegarde terminée. copiés={Copied} ignorés={Skipped} échecs={Failed}", copied, skipped, failed);
            return report;
        }
        catch (OperationCanceledException)
        {
            var report = new BackupReport(started, Timestamps.NowUtc(), destination, copied, skipped, failed, bytes, "cancelled", errors);
            await PersistAsync(report, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PersistAsync(BackupReport report, CancellationToken cancellationToken)
    {
        await _repository.RecordBackupAsync(report, cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = await _settings.GetAsync(cancellationToken).ConfigureAwait(false);
            settings.LastBackupUtc = report.FinishedUtc;
            await _settings.SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            var folder = Path.Combine(report.Destination, ".orical");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"rapport-{report.StartedUtc.Replace(':', '-')}.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Le rapport de sauvegarde n'a pas pu être écrit.");
        }
    }

    private static string RelativePath(string root, string source, string fileName)
    {
        var full = SqlPaths.Normalize(source);
        if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetRelativePath(root, full);
        }

        return Path.Combine("_hors_bibliotheque", fileName);
    }
}
