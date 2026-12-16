using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OricalPhotos.Core.Text;

public static class PhotoFormats
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif",
        ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".orf", ".rw2", ".dng", ".raf", ".pef", ".srw", ".raw", ".rwl", ".3fr", ".fff", ".iiq"
    };

    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".orf", ".rw2", ".dng", ".raf", ".pef", ".srw", ".raw", ".rwl", ".3fr", ".fff", ".iiq"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".3gp", ".avi", ".mkv"
    };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static bool IsPhoneMedia(string path) => IsSupported(path) || IsVideo(path);

    public static bool IsRaw(string path) => RawExtensions.Contains(Path.GetExtension(path));

    public static bool IsRawExtension(string extension) => RawExtensions.Contains(NormalizeExtension(extension));

    public static string NormalizeExtension(string extension)
    {
        var value = extension.StartsWith('.') ? extension : "." + extension;
        return value.ToLowerInvariant();
    }
}

public static class Timestamps
{
    public const string Format = "yyyy-MM-ddTHH:mm:ss";

    public static string FromFileTimeUtc(DateTime lastWriteTimeUtc)
    {
        var utc = lastWriteTimeUtc.Kind == DateTimeKind.Utc
            ? lastWriteTimeUtc
            : lastWriteTimeUtc.ToUniversalTime();
        utc = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc);
        return utc.ToString(Format, CultureInfo.InvariantCulture);
    }

    public static string NowUtc() => DateTime.UtcNow.ToString(Format, CultureInfo.InvariantCulture);

    public static string? FromExif(DateTime value)
    {
        if (value.Year < 1970 || value.Year > 2100)
            return null;
        return value.ToString(Format, CultureInfo.InvariantCulture);
    }

    public static string? FormatForDisplay(string? stored, bool asUtc)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;
        if (!DateTime.TryParseExact(stored, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return stored;
        var shown = asUtc ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc).ToLocalTime() : parsed;
        return shown.ToString("g", CultureInfo.CurrentCulture);
    }
}

public static class ByteSize
{
    public static string Format(long bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes} {units[0]}")
            : string.Create(CultureInfo.CurrentCulture, $"{value:0.#} {units[unit]}");
    }
}

public static class PerceptualHashMath
{
    public static int Hamming(ulong left, ulong right)
    {
        var value = left ^ right;
        var count = 0;
        while (value != 0)
        {
            value &= value - 1;
            count++;
        }

        return count;
    }

    public static long ToSigned(ulong hash) => unchecked((long)hash);

    public static ulong ToUnsigned(long hash) => unchecked((ulong)hash);

    public static IReadOnlyList<(int Band, int Value)> Bands(ulong hash)
    {
        var bands = new (int Band, int Value)[4];
        for (var band = 0; band < 4; band++)
            bands[band] = (band, (int)((hash >> (band * 16)) & 0xFFFF));
        return bands;
    }
}

/// <summary>Construit une requête FTS5 préfixée et sûre à partir du texte saisi.</summary>
public static partial class FtsQuery
{
    public static string? Build(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var parts = new List<string>();
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = TokenRegex().Replace(token, string.Empty);
            if (cleaned.Length == 0)
                continue;
            parts.Add($"\"{cleaned}\"*");
        }

        return parts.Count == 0 ? null : string.Join(" AND ", parts);
    }

    [GeneratedRegex(@"[^\p{L}\p{N}_-]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}

public static partial class RenamePattern
{
    public static string Apply(string pattern, string originalFileName, string? takenAt, string? cameraModel, int index)
    {
        var extension = Path.GetExtension(originalFileName);
        var baseName = Path.GetFileNameWithoutExtension(originalFileName);
        var date = Parse(takenAt) ?? DateTime.Now;
        var camera = SanitizeToken(cameraModel) ?? "photo";
        var template = string.IsNullOrWhiteSpace(pattern) ? "{name}" : pattern;

        var result = TokenRegex().Replace(template, match =>
        {
            var token = match.Groups[1].Value.ToLowerInvariant();
            var format = match.Groups[2].Success ? match.Groups[2].Value : null;
            return token switch
            {
                "name" => baseName,
                "ext" => extension.TrimStart('.'),
                "camera" => camera,
                "date" => date.ToString(string.IsNullOrWhiteSpace(format) ? "yyyyMMdd_HHmmss" : format, CultureInfo.InvariantCulture),
                "index" => index.ToString(string.IsNullOrWhiteSpace(format) ? "0" : format, CultureInfo.InvariantCulture),
                _ => match.Value
            };
        });

        result = SanitizeFileName(result);
        if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(result)))
            result = index.ToString("000", CultureInfo.InvariantCulture);
        if (!result.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            result += extension;
        return result;
    }

    private static DateTime? Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;
        return DateTime.TryParseExact(stored, Timestamps.Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : null;
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
            builder.Append(invalid.Contains(character) ? '_' : character);
        return builder.ToString().Trim().TrimEnd('.');
    }

    private static string? SanitizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var cleaned = SanitizeFileName(value.Trim());
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned.Replace(' ', '-');
    }

    [GeneratedRegex(@"\{(\w+)(?::([^}]+))?\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
