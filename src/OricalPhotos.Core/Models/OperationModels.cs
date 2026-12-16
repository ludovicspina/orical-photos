namespace OricalPhotos.Core.Models;

public sealed record IndexProgress(
    string Stage,
    int Discovered,
    int Processed,
    int Skipped,
    int Failed,
    string? CurrentPath,
    bool IsCompleted);

public sealed class AppSettings
{
    public string LibraryRoot { get; set; } = "";
    public string BackupRoot { get; set; } = "";
    public string BackupVolumeSerial { get; set; } = "";
    public string BackupVolumeLabel { get; set; } = "";
    public string BackupRelativePath { get; set; } = "";
    public string Theme { get; set; } = "Dark";
    public string Language { get; set; } = "fr-FR";
    public int ThumbnailSize { get; set; } = 256;
    public int IndexParallelism { get; set; } = 4;
    public bool IndexOnStartup { get; set; } = true;
    public int BackupIntervalHours { get; set; } = 0;
    public int PerceptualThreshold { get; set; } = 8;
    public bool ProtectDeletions { get; set; } = true;
    public string? LastBackupUtc { get; set; }
    public string RenamePattern { get; set; } = "{date:yyyyMMdd_HHmmss}_{index:000}";

    public AppSettings Clone() => new()
    {
        LibraryRoot = LibraryRoot,
        BackupRoot = BackupRoot,
        BackupVolumeSerial = BackupVolumeSerial,
        BackupVolumeLabel = BackupVolumeLabel,
        BackupRelativePath = BackupRelativePath,
        Theme = Theme,
        Language = Language,
        ThumbnailSize = ThumbnailSize,
        IndexParallelism = IndexParallelism,
        IndexOnStartup = IndexOnStartup,
        BackupIntervalHours = BackupIntervalHours,
        PerceptualThreshold = Math.Clamp(PerceptualThreshold, 0, 32),
        ProtectDeletions = ProtectDeletions,
        LastBackupUtc = LastBackupUtc,
        RenamePattern = string.IsNullOrWhiteSpace(RenamePattern)
            ? "{date:yyyyMMdd_HHmmss}_{index:000}"
            : RenamePattern
    };
}

public sealed record DuplicateMember(
    long PhotoId,
    string FilePath,
    string FileName,
    long FileSize,
    string? ThumbnailPath,
    int Distance);

public sealed record DuplicateGroup(
    long Id,
    DuplicateKind Kind,
    string Key,
    IReadOnlyList<DuplicateMember> Members);

public sealed record DuplicateGroupDraft(string Key, IReadOnlyList<DuplicateMemberRef> Members);

public sealed record DuplicateMemberRef(long PhotoId, int Distance);

public sealed record BackupReport(
    string StartedUtc,
    string? FinishedUtc,
    string Destination,
    int Copied,
    int Skipped,
    int Failed,
    long BytesCopied,
    string Status,
    IReadOnlyList<string> Errors);

public sealed record FileOperationResult(int Succeeded, int Failed, IReadOnlyList<string> Errors)
{
    public static FileOperationResult Empty { get; } = new(0, 0, []);
}

public sealed record LibraryChange(IReadOnlyList<string> Upserts, IReadOnlyList<string> Deletes);
