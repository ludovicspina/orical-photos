using OricalPhotos.Core.Models;

namespace OricalPhotos.Core.Abstractions;

public interface IPhotoRepository
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task<long> BeginScanAsync(CancellationToken cancellationToken);
    Task<long> GetScanGenerationAsync(CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, PhotoSignature>> LoadSignaturesAsync(string rootPath, CancellationToken cancellationToken);
    Task<long> UpsertFolderAsync(FolderDraft folder, CancellationToken cancellationToken);
    Task UpsertPhotosAsync(IReadOnlyList<PhotoDraft> photos, long scanGeneration, CancellationToken cancellationToken);
    Task TouchUnchangedAsync(IReadOnlyList<string> paths, long scanGeneration, CancellationToken cancellationToken);
    Task<int> SoftDeleteStaleAsync(string rootPath, long scanGeneration, CancellationToken cancellationToken);
    Task<int> MarkPathDeletedAsync(string path, CancellationToken cancellationToken);
    Task UpdateFolderCountsAsync(CancellationToken cancellationToken);
    Task<PhotoPage> QueryAsync(PhotoQuery query, CancellationToken cancellationToken);
    Task<PhotoDetails?> GetDetailsAsync(long photoId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PhotoFileRef>> GetFilesAsync(IReadOnlyList<long> photoIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<FolderNode>> GetFoldersAsync(CancellationToken cancellationToken);
    Task AddManualTagAsync(long photoId, string tag, CancellationToken cancellationToken);
    Task RemoveManualTagAsync(long photoId, string tag, CancellationToken cancellationToken);
    Task<IReadOnlyList<AlbumSummary>> GetAlbumsAsync(CancellationToken cancellationToken);
    Task<long> CreateAlbumAsync(string name, CancellationToken cancellationToken);
    Task AddToAlbumAsync(long albumId, IReadOnlyList<long> photoIds, CancellationToken cancellationToken);
    Task UpdateFileLocationAsync(long photoId, string filePath, string fileName, long folderId, string modifiedUtc, CancellationToken cancellationToken);
    Task MarkRecycledAsync(long photoId, string? recyclePath, CancellationToken cancellationToken);
    Task MarkRestoredAsync(long photoId, CancellationToken cancellationToken);
    Task DeletePermanentlyAsync(long photoId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PhashEntry>> GetPerceptualHashesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ContentHashRef>> GetContentHashesAsync(CancellationToken cancellationToken);
    Task ReplaceDuplicateGroupsAsync(DuplicateKind kind, IReadOnlyList<DuplicateGroupDraft> groups, CancellationToken cancellationToken);
    Task<IReadOnlyList<DuplicateGroup>> GetDuplicateGroupsAsync(DuplicateKind? kind, CancellationToken cancellationToken);
    Task RecordBackupAsync(BackupReport report, CancellationToken cancellationToken);
    Task<IReadOnlyList<BackupReport>> GetBackupHistoryAsync(int take, CancellationToken cancellationToken);
    Task<float[]?> GetEmbeddingAsync(long photoId, string provider, CancellationToken cancellationToken);
    Task<IReadOnlyList<PhotoSummary>> ListActiveAsync(int skip, int take, CancellationToken cancellationToken);
    Task SetCurationAsync(IReadOnlyList<long> photoIds, int? rating, int? flag, string? caption, bool updateCaption, CancellationToken cancellationToken);
    Task SetCurationByPathAsync(string filePath, int? rating, int? flag, CancellationToken cancellationToken);
    Task RebuildSmartAlbumsAsync(CancellationToken cancellationToken);
}

public sealed record PhashEntry(long Id, ulong Hash);

public sealed record ContentHashRef(long Id, string Hash);
