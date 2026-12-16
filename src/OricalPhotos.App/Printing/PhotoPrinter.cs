using System.Drawing;
using System.Drawing.Printing;
using WinForms = System.Windows.Forms;

namespace OricalPhotos.App.Printing;

/// <summary>
/// Impression d'une ou plusieurs photos via la boîte de dialogue Windows.
/// </summary>
public static class PhotoPrinter
{
    public static void Print(IReadOnlyList<string> paths, IntPtr owner)
    {
        if (paths.Count == 0)
            return;

        using var document = new PrintDocument();
        document.DocumentName = paths.Count == 1
            ? Path.GetFileName(paths[0])
            : "Orical Photos";

        var page = 0;
        document.PrintPage += (_, args) =>
        {
            if (args.Graphics is null || page >= paths.Count)
            {
                args.Cancel = true;
                return;
            }

            using var image = Image.FromFile(paths[page]);
            ApplyExifOrientation(image);
            var bounds = args.MarginBounds;
            var scale = Math.Min(bounds.Width / (float)image.Width, bounds.Height / (float)image.Height);
            var width = Math.Max(1, (int)(image.Width * scale));
            var height = Math.Max(1, (int)(image.Height * scale));
            var x = bounds.Left + (bounds.Width - width) / 2;
            var y = bounds.Top + (bounds.Height - height) / 2;
            args.Graphics.DrawImage(image, x, y, width, height);
            page++;
            args.HasMorePages = page < paths.Count;
        };

        using var dialog = new WinForms.PrintDialog
        {
            Document = document,
            UseEXDialog = true,
            AllowSomePages = false
        };

        if (dialog.ShowDialog(new OwnerWindow(owner)) == WinForms.DialogResult.OK)
            document.Print();
    }

    private static void ApplyExifOrientation(Image image)
    {
        const int orientationId = 0x0112;
        if (!image.PropertyIdList.Contains(orientationId))
            return;

        var raw = image.GetPropertyItem(orientationId)?.Value;
        var value = raw is { Length: > 0 } ? raw[0] : (byte)1;
        var flip = value switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone
        };
        if (flip != RotateFlipType.RotateNoneFlipNone)
            image.RotateFlip(flip);
    }

    private sealed class OwnerWindow(IntPtr handle) : WinForms.IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }
}
