using System.Runtime.InteropServices;
using System.Text;
using OricalPhotos.Core.Models;

namespace OricalPhotos.Infrastructure.Backup;

public readonly record struct VolumeInfo(string Root, string Serial, string Label);

public readonly record struct BackupTarget(string Serial, string Label, string RelativePath, string FullPath);

/// <summary>
/// Reconnaît le disque par son numéro de série, pas par sa lettre.
/// Une clé qui prend la lettre de l'ancien disque n'est donc pas utilisée.
/// </summary>
public static class BackupDisk
{
    public static BackupTarget? TryLink(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;

        var full = Path.GetFullPath(folderPath);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
            return null;

        var volume = ReadVolume(root);
        if (volume is null)
            return null;

        var relative = Path.GetRelativePath(root, full);
        if (relative is "." or "")
            relative = "";

        return new BackupTarget(volume.Value.Serial, volume.Value.Label, relative, full);
    }

    public static void Remember(AppSettings settings, BackupTarget target)
    {
        settings.BackupRoot = target.FullPath;
        settings.BackupVolumeSerial = target.Serial;
        settings.BackupVolumeLabel = target.Label;
        settings.BackupRelativePath = target.RelativePath;
    }

    public static string? Locate(AppSettings settings) =>
        Locate(settings.BackupVolumeSerial, settings.BackupRelativePath, settings.BackupRoot, ReadVolumes());

    public static string? Locate(string? serial, string? relative, string? lastPath, IReadOnlyList<VolumeInfo> volumes)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return string.IsNullOrWhiteSpace(lastPath) ? null : lastPath;

        foreach (var volume in volumes)
        {
            if (!string.Equals(volume.Serial, serial, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrWhiteSpace(relative))
                return volume.Root;

            return Path.Combine(volume.Root, relative);
        }

        return null;
    }

    public static bool OverlapsLibrary(string folder, string library)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(library))
            return false;

        var target = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var source = Path.GetFullPath(library).TrimEnd(Path.DirectorySeparatorChar);
        return target.Equals(source, StringComparison.OrdinalIgnoreCase)
            || target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || source.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<VolumeInfo> ReadVolumes()
    {
        var volumes = new List<VolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is DriveType.CDRom or DriveType.Unknown)
                    continue;
                var volume = ReadVolume(drive.Name);
                if (volume is not null)
                    volumes.Add(volume.Value);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return volumes;
    }

    private static VolumeInfo? ReadVolume(string root)
    {
        var name = new StringBuilder(261);
        var system = new StringBuilder(261);
        if (!GetVolumeInformation(root, name, name.Capacity, out var serial, out _, out _, system, system.Capacity))
            return null;

        return new VolumeInfo(root, $"{serial >> 16:X4}-{serial & 0xFFFF:X4}", name.ToString().Trim());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(
        string root,
        StringBuilder volumeName,
        int volumeNameSize,
        out uint serialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder fileSystemName,
        int fileSystemNameSize);
}
