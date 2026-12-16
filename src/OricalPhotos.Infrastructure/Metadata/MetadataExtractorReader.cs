using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.WebP;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;

namespace OricalPhotos.Infrastructure.Metadata;

/// <summary>
/// Lecture EXIF sans décoder les pixels. Un fichier illisible produit un
/// <see cref="ExifInfo"/> avec Error, il n'interrompt pas l'indexation.
/// </summary>
internal sealed partial class MetadataExtractorReader : IMetadataReader
{
    public ExifInfo Read(string filePath)
    {
        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);
            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            var sub = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            var jpeg = directories.OfType<JpegDirectory>().FirstOrDefault();
            var png = directories.OfType<PngDirectory>().FirstOrDefault();
            var webp = directories.OfType<WebPDirectory>().FirstOrDefault();

            var taken = ReadDate(sub, ExifDirectoryBase.TagDateTimeOriginal)
                ?? ReadDate(sub, ExifDirectoryBase.TagDateTimeDigitized)
                ?? ReadDate(ifd0, ExifDirectoryBase.TagDateTime);

            var exposure = sub?.GetDescription(ExifDirectoryBase.TagExposureTime);
            var apertureText = sub?.GetDescription(ExifDirectoryBase.TagFNumber);
            var focalText = sub?.GetDescription(ExifDirectoryBase.TagFocalLength);
            int? iso = null;
            if (sub?.TryGetInt32(ExifDirectoryBase.TagIsoEquivalent, out var isoValue) == true)
                iso = isoValue;
            else
                iso = (int?)FirstNumber(sub?.GetDescription(ExifDirectoryBase.TagIsoEquivalent));

            int? orientation = null;
            if (ifd0?.TryGetInt32(ExifDirectoryBase.TagOrientation, out var orientationValue) == true)
                orientation = orientationValue;

            return new ExifInfo
            {
                TakenAt = taken,
                CameraMake = Clean(ifd0?.GetDescription(ExifDirectoryBase.TagMake)),
                CameraModel = Clean(ifd0?.GetDescription(ExifDirectoryBase.TagModel)),
                Lens = Clean(sub?.GetDescription(ExifDirectoryBase.TagLensModel) ?? ifd0?.GetDescription(ExifDirectoryBase.TagLensModel)),
                FocalLength = FirstNumber(focalText),
                Aperture = FirstNumber(apertureText),
                ExposureTime = Clean(exposure),
                Iso = iso,
                Latitude = null,
                Longitude = null,
                Orientation = orientation,
                Width = ReadInt(jpeg, JpegDirectory.TagImageWidth)
                    ?? ReadInt(png, PngDirectory.TagImageWidth)
                    ?? ReadInt(webp, WebPDirectory.TagImageWidth)
                    ?? ReadInt(sub, ExifDirectoryBase.TagExifImageWidth),
                Height = ReadInt(jpeg, JpegDirectory.TagImageHeight)
                    ?? ReadInt(png, PngDirectory.TagImageHeight)
                    ?? ReadInt(webp, WebPDirectory.TagImageHeight)
                    ?? ReadInt(sub, ExifDirectoryBase.TagExifImageHeight)
            };
        }
        catch (Exception exception)
        {
            return new ExifInfo { Error = exception.Message };
        }
    }

    private static string? ReadDate(MetadataExtractor.Directory? directory, int tag)
    {
        if (directory?.TryGetDateTime(tag, out var value) == true)
            return Timestamps.FromExif(value);
        return null;
    }

    private static int? ReadInt(MetadataExtractor.Directory? directory, int tag)
        => directory?.TryGetInt32(tag, out var value) == true && value > 0 ? value : null;

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var cleaned = value.Trim().Trim('\0');
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static double? FirstNumber(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;
        var match = NumberRegex().Match(description);
        if (!match.Success)
            return null;
        var token = match.Value.Replace(',', '.');
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();
}
