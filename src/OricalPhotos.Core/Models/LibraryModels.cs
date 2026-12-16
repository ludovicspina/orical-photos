namespace OricalPhotos.Core.Models;

public enum PhotoSort
{
    TakenDesc,
    TakenAsc,
    NameAsc,
    NameDesc,
    SizeDesc,
    SizeAsc
}

public enum DuplicateKind
{
    Exact,
    Perceptual
}

/// <summary>Empreinte légère utilisée pour sauter les fichiers inchangés.</summary>
public sealed record PhotoSignature(long Size, string ModifiedUtc, string? ThumbnailPath = null);

/// <summary>Photo analysée, prête à être écrite dans l'index.</summary>
public sealed class PhotoDraft
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required string Extension { get; init; }
    public required long FileSize { get; init; }
    public required string ModifiedUtc { get; init; }
    public required long FolderId { get; init; }
    public string? ContentHash { get; init; }
    public long? PerceptualHash { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? TakenAt { get; init; }
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public string? Lens { get; init; }
    public double? FocalLength { get; init; }
    public double? Aperture { get; init; }
    public string? ExposureTime { get; init; }
    public int? Iso { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public int? Orientation { get; init; }
    public string? ThumbnailPath { get; init; }
    public string? IndexError { get; init; }
    public IReadOnlyList<string> AutoTags { get; init; } = [];
    public string? EmbeddingProvider { get; init; }
    public float[]? Embedding { get; init; }
}

public sealed record PhotoSummary(
    long Id,
    string FilePath,
    string FileName,
    string Extension,
    long FileSize,
    string ModifiedUtc,
    string? TakenAt,
    string? ThumbnailPath,
    string? CameraModel,
    int? Width,
    int? Height,
    bool IsDeleted,
    int Rating = 0,
    int Flag = 0);

public sealed record TagRef(string Name, string Source);

public sealed record PhotoDetails(
    long Id,
    long FolderId,
    string FilePath,
    string FileName,
    string Extension,
    long FileSize,
    string ModifiedUtc,
    string? TakenAt,
    string? ContentHash,
    long? PerceptualHash,
    int? Width,
    int? Height,
    string? CameraMake,
    string? CameraModel,
    string? Lens,
    double? FocalLength,
    double? Aperture,
    string? ExposureTime,
    int? Iso,
    double? Latitude,
    double? Longitude,
    int? Orientation,
    string? ThumbnailPath,
    string? IndexError,
    bool IsDeleted,
    string? DeletedUtc,
    string? RecyclePath,
    IReadOnlyList<TagRef> Tags,
    IReadOnlyList<string> Albums,
    int Rating = 0,
    int Flag = 0,
    string? Caption = null);

public sealed record PhotoPage(IReadOnlyList<PhotoSummary> Items, int? TotalCount);

public sealed record PhotoQuery
{
    public long? FolderId { get; init; }
    public bool IncludeSubfolders { get; init; } = true;
    public long? AlbumId { get; init; }
    public string? SearchText { get; init; }
    public string? TakenFrom { get; init; }
    public string? TakenTo { get; init; }
    public string? CameraContains { get; init; }
    public string? Extension { get; init; }
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public bool OnlyNeedsFix { get; init; }
    public bool OnlyDeleted { get; init; }
    public PhotoSort Sort { get; init; } = PhotoSort.TakenDesc;
    public int Skip { get; init; }
    public int Take { get; init; } = 80;
    public bool IncludeTotal { get; init; }
}

public sealed record FolderDraft(string Path, string Name, long? ParentId);

public sealed record FolderNode(long Id, long? ParentId, string Name, string Path, int PhotoCount);

public sealed record AlbumSummary(long Id, string Name, int PhotoCount, string Kind = "manual", string? RuleKey = null);

public sealed record PhotoFileRef(
    long Id,
    string FilePath,
    string FileName,
    string Extension,
    bool IsDeleted,
    string? RecyclePath,
    string? TakenAt,
    string? CameraModel);

public sealed record ExifInfo
{
    public string? TakenAt { get; init; }
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public string? Lens { get; init; }
    public double? FocalLength { get; init; }
    public double? Aperture { get; init; }
    public string? ExposureTime { get; init; }
    public int? Iso { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public int? Orientation { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Error { get; init; }
}

/// <summary>Contexte passé aux plugins d'analyse et d'embedding.</summary>
public sealed record AnalysisRequest(
    string FilePath,
    string FileName,
    string Extension,
    long FileSize,
    int? Width,
    int? Height,
    string? TakenAt,
    string? CameraMake,
    string? CameraModel,
    string? Lens,
    double? Latitude,
    double? Longitude,
    string? ThumbnailPath);

public readonly record struct ThumbnailResult(string? Path, ulong? PerceptualHash, int? Width, int? Height);
