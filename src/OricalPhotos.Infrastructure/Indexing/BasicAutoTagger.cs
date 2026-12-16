using System.Globalization;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Plugins;

namespace OricalPhotos.Infrastructure.Indexing;

/// <summary>Tags automatiques de base, en français et en anglais, pour la recherche.</summary>
internal sealed class BasicAutoTagger : IAnalysisPlugin
{
    public string Id => "orical.autotags.basic";
    public string DisplayName => "Tags automatiques";
    public string Description => "Orientation, année, saison, appareil et type de fichier.";
    public PluginCapability Capabilities => PluginCapability.Analysis;

    public IReadOnlyList<string> Analyze(AnalysisRequest request)
    {
        var tags = new List<string>();
        if (request.Width is int width && request.Height is int height && width > 0 && height > 0)
        {
            if (Math.Abs(width - height) <= Math.Max(width, height) * 0.02)
            {
                tags.Add("square");
                tags.Add("carré");
            }
            else if (width > height)
            {
                tags.Add("landscape");
                tags.Add("paysage");
            }
            else
            {
                tags.Add("portrait");
            }
        }

        if (DateTime.TryParseExact(request.TakenAt, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken))
        {
            tags.Add(taken.Year.ToString(CultureInfo.InvariantCulture));
            tags.Add(taken.Month switch
            {
                12 or 1 or 2 => "winter",
                3 or 4 or 5 => "spring",
                6 or 7 or 8 => "summer",
                _ => "autumn"
            });
            tags.Add(taken.Month switch
            {
                12 or 1 or 2 => "hiver",
                3 or 4 or 5 => "printemps",
                6 or 7 or 8 => "été",
                _ => "automne"
            });
        }

        if (!string.IsNullOrWhiteSpace(request.CameraModel))
            tags.Add(request.CameraModel.Trim());

        var extension = request.Extension.TrimStart('.').ToLowerInvariant();
        if (extension.Length > 0)
            tags.Add(extension);

        if (request.FileName.Contains("screenshot", StringComparison.OrdinalIgnoreCase)
            || request.FileName.Contains("capture", StringComparison.OrdinalIgnoreCase))
        {
            tags.Add("screenshot");
            tags.Add("capture");
        }

        return tags
            .Where(static tag => !string.IsNullOrWhiteSpace(tag))
            .Select(static tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();
    }
}
