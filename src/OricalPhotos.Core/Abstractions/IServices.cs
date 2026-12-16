using OricalPhotos.Core.Models;

namespace OricalPhotos.Core.Abstractions;

public interface IAppPaths
{
    string DataDirectory { get; }
    string DatabasePath { get; }
    string ThumbnailDirectory { get; }
    string RecycleDirectory { get; }
    string LogDirectory { get; }
    string SettingsPath { get; }
    string ThumbnailPathFor(string contentHash);
}

public interface IMetadataReader
{
    ExifInfo Read(string filePath);
}

public interface IThumbnailService
{
    Task<ThumbnailResult> CreateAsync(string filePath, string contentHash, int size, int? orientation, CancellationToken cancellationToken);
}

public interface IContentHasher
{
    Task<string> HashAsync(string filePath, CancellationToken cancellationToken);
}

public interface IIndexingService
{
    bool IsRunning { get; }
    Task IndexLibraryAsync(string rootPath, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);
    Task IndexFilesAsync(IReadOnlyList<string> paths, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);
}

public interface ISearchService
{
    Task<PhotoPage> SearchAsync(PhotoQuery query, CancellationToken cancellationToken);
}

public interface IDuplicateService
{
    Task<IReadOnlyList<DuplicateGroup>> GetGroupsAsync(DuplicateKind? kind, CancellationToken cancellationToken);
    Task<int> RebuildExactAsync(CancellationToken cancellationToken);
    Task<int> RebuildPerceptualAsync(int threshold, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);
}

public interface IBackupService
{
    Task<BackupReport> RunAsync(string libraryRoot, string destinationRoot, IProgress<IndexProgress>? progress, CancellationToken cancellationToken);
}

public interface ISettingsService
{
    Task<AppSettings> GetAsync(CancellationToken cancellationToken);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken);
}

public interface IPhotoFileService
{
    Task<FileOperationResult> RenameManyAsync(IReadOnlyList<long> photoIds, string pattern, CancellationToken cancellationToken);
    Task<FileOperationResult> MoveManyAsync(IReadOnlyList<long> photoIds, string destinationDirectory, CancellationToken cancellationToken);
    Task<FileOperationResult> SoftDeleteManyAsync(IReadOnlyList<long> photoIds, CancellationToken cancellationToken);
    Task<FileOperationResult> RestoreAsync(long photoId, CancellationToken cancellationToken);
    void Open(string path);
    void Reveal(string path);
}

public interface ILibraryWatcher : IDisposable
{
    void Start(string rootPath);
    void Stop();
    void Pause();
    void Resume();
    event EventHandler<LibraryChange>? Changed;
}
