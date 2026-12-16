using System.Collections.ObjectModel;
using System.Globalization;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using OricalPhotos.App.Localization;

namespace OricalPhotos.App.ViewModels;

public sealed record DetailRow(string Label, string Value);

public sealed class PhotoDetailsModel
{
    public long Id { get; init; }
    public string FilePath { get; init; } = "";
    public string Title { get; init; } = "";
    public string? PreviewPath { get; init; }
    public bool HasPreview { get; init; }
    public bool IsDeleted { get; init; }
    public bool IsMultiple { get; init; }
    public string Summary { get; init; } = "";
    public IReadOnlyList<DetailRow> Rows { get; init; } = [];
    public IReadOnlyList<string> ManualTags { get; init; } = [];
    public IReadOnlyList<string> AutoTags { get; init; } = [];
    public int Rating { get; init; }
    public int Flag { get; init; }
    public string Caption { get; init; } = "";
    public string AutoTagText => AutoTags.Count == 0 ? "" : string.Join(", ", AutoTags);

    public static PhotoDetailsModel Multiple(int count) => new()
    {
        IsMultiple = true,
        Title = count.ToString(CultureInfo.CurrentCulture),
        Summary = $"{count} {Strings.Get("MultipleSelection")}"
    };

    public static PhotoDetailsModel From(PhotoDetails photo)
    {
        var rows = new List<DetailRow>();
        Add(rows, "Date", Timestamps.FormatForDisplay(photo.TakenAt, asUtc: false));
        Add(rows, "Fichier", Timestamps.FormatForDisplay(photo.ModifiedUtc, asUtc: true));
        Add(rows, "Taille", ByteSize.Format(photo.FileSize));
        if (photo.Width is int width && photo.Height is int height)
            Add(rows, "Dimensions", $"{width} × {height}");
        Add(rows, "Appareil", Join(photo.CameraMake, photo.CameraModel));
        Add(rows, "Objectif", photo.Lens);
        Add(rows, "Focale", photo.FocalLength is double focal ? $"{focal:0.#} mm" : null);
        Add(rows, "Ouverture", photo.Aperture is double aperture ? $"f/{aperture:0.#}" : null);
        Add(rows, "Vitesse", photo.ExposureTime);
        Add(rows, "ISO", photo.Iso?.ToString(CultureInfo.CurrentCulture));
        Add(rows, "Hash", photo.ContentHash is { Length: > 12 } hash ? hash[..12] : photo.ContentHash);
        Add(rows, "Erreur", photo.IndexError);
        Add(rows, "Chemin", photo.FilePath);

        return new PhotoDetailsModel
        {
            Id = photo.Id,
            FilePath = photo.IsDeleted ? photo.RecyclePath ?? photo.FilePath : photo.FilePath,
            Title = photo.FileName,
            PreviewPath = photo.ThumbnailPath,
            HasPreview = !string.IsNullOrWhiteSpace(photo.ThumbnailPath),
            IsDeleted = photo.IsDeleted,
            Rows = rows,
            ManualTags = photo.Tags.Where(tag => tag.Source == "manual").Select(tag => tag.Name).ToList(),
            AutoTags = photo.Tags.Where(tag => tag.Source == "auto").Select(tag => tag.Name).ToList(),
            Rating = photo.Rating,
            Flag = photo.Flag,
            Caption = photo.Caption ?? ""
        };
    }

    private static void Add(List<DetailRow> rows, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            rows.Add(new DetailRow(label, value));
    }

    private static string? Join(string? left, string? right)
    {
        var parts = new[] { left, right }.Where(static part => !string.IsNullOrWhiteSpace(part));
        var text = string.Join(" ", parts);
        return text.Length == 0 ? null : text;
    }
}

public sealed record SortOption(string Label, PhotoSort Sort);

public sealed record AlbumOption(long? Id, string Label, bool IsSmart = false);

public sealed class FolderItem
{
    public long? Id { get; init; }
    public long? AlbumId { get; init; }
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool Expand { get; init; }
    public bool IsGroup { get; init; }
    public ObservableCollection<FolderItem> Children { get; } = [];
}
