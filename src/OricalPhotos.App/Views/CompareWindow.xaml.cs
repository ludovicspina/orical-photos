using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace OricalPhotos.App.Views;

public sealed partial class CompareWindow : Window
{
    private const double LoupeSize = 168;
    private const double Zoom = 3;
    private readonly List<Pane> _panes = [];

    public CompareWindow(IReadOnlyList<string> paths)
    {
        InitializeComponent();
        AppWindow.Title = "Comparaison";
        var count = Math.Clamp(paths.Count, 0, 3);
        for (var i = 0; i < count; i++)
            Panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < count; i++)
            _panes.Add(BuildPane(paths[i], i));

        Root.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape)
                Close();
        };
        Root.Loaded += (_, _) => Root.Focus(FocusState.Programmatic);
    }

    public void Present()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (App.MainWindow is not null)
            SetWindowLongPtr(hwnd, -8, WindowNative.GetWindowHandle(App.MainWindow));

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea
                   ?? new RectInt32(0, 0, 1400, 900);
        const int width = 1280;
        const int height = 820;
        AppWindow.MoveAndResize(new RectInt32(
            area.X + Math.Max(0, (area.Width - width) / 2),
            area.Y + Math.Max(0, (area.Height - height) / 2),
            width,
            height));
        AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        Activate();
        AppWindow.MoveInZOrderAtTop();
        SetForegroundWindow(hwnd);
    }

    private Pane BuildPane(string path, int column)
    {
        var bitmap = new BitmapImage(new Uri(path));
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        var brush = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.Fill };
        var loupe = new Ellipse
        {
            Width = LoupeSize,
            Height = LoupeSize,
            Fill = brush,
            Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 92, 246)),
            StrokeThickness = 2,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var caption = new TextBlock
        {
            Text = System.IO.Path.GetFileName(path),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 245, 245)),
            Margin = new Thickness(8),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        var host = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 20)) };
        host.Children.Add(image);
        host.Children.Add(loupe);
        host.Children.Add(caption);
        Grid.SetColumn(host, column);
        Panes.Children.Add(host);

        var pane = new Pane(host, image, loupe, brush, bitmap);
        host.PointerMoved += (_, args) => MoveLoupe(pane, args.GetCurrentPoint(image).Position);
        host.PointerExited += (_, _) => HideLoupes();
        return pane;
    }

    private void MoveLoupe(Pane source, Point point)
    {
        if (!TryNormalize(source, point, out var nx, out var ny))
        {
            HideLoupes();
            return;
        }

        foreach (var pane in _panes)
            Place(pane, nx, ny);
    }

    private void HideLoupes()
    {
        foreach (var pane in _panes)
            pane.Loupe.Visibility = Visibility.Collapsed;
    }

    private static bool TryNormalize(Pane pane, Point point, out double nx, out double ny)
    {
        nx = ny = 0;
        var boxW = pane.Image.ActualWidth;
        var boxH = pane.Image.ActualHeight;
        var pixelW = pane.Bitmap.PixelWidth;
        var pixelH = pane.Bitmap.PixelHeight;
        if (boxW < 1 || boxH < 1 || pixelW < 1 || pixelH < 1)
            return false;

        var scale = Math.Min(boxW / pixelW, boxH / pixelH);
        var contentW = pixelW * scale;
        var contentH = pixelH * scale;
        var offsetX = (boxW - contentW) / 2;
        var offsetY = (boxH - contentH) / 2;
        if (point.X < offsetX || point.Y < offsetY || point.X > offsetX + contentW || point.Y > offsetY + contentH)
            return false;

        nx = (point.X - offsetX) / contentW;
        ny = (point.Y - offsetY) / contentH;
        return true;
    }

    private static void Place(Pane pane, double nx, double ny)
    {
        var boxW = pane.Image.ActualWidth;
        var boxH = pane.Image.ActualHeight;
        var pixelW = pane.Bitmap.PixelWidth;
        var pixelH = pane.Bitmap.PixelHeight;
        if (boxW < 1 || boxH < 1 || pixelW < 1 || pixelH < 1)
            return;

        var scale = Math.Min(boxW / pixelW, boxH / pixelH);
        var contentW = pixelW * scale;
        var contentH = pixelH * scale;
        var offsetX = (boxW - contentW) / 2;
        var offsetY = (boxH - contentH) / 2;
        var centerX = offsetX + nx * contentW;
        var centerY = offsetY + ny * contentH;
        pane.Loupe.Margin = new Thickness(centerX - LoupeSize / 2, centerY - LoupeSize / 2, 0, 0);
        pane.Brush.Transform = new TransformGroup
        {
            Children =
            {
                new ScaleTransform { ScaleX = Zoom, ScaleY = Zoom, CenterX = LoupeSize / 2, CenterY = LoupeSize / 2 },
                new TranslateTransform { X = -(nx - 0.5) * LoupeSize * Zoom, Y = -(ny - 0.5) * LoupeSize * Zoom }
            }
        };
        pane.Loupe.Visibility = Visibility.Visible;
    }

    private sealed record Pane(Grid Host, Image Image, Ellipse Loupe, ImageBrush Brush, BitmapImage Bitmap);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
