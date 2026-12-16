using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using OricalPhotos.App.Printing;
using Windows.Graphics;
using WinRT.Interop;

namespace OricalPhotos.App.Views;

public sealed partial class ViewerWindow : Window
{
    private readonly IReadOnlyList<string> _paths;
    private readonly DispatcherTimer _timer;
    private int _index;
    private bool _playing;
    private bool _fullScreen;

    public ViewerWindow(IReadOnlyList<string> paths, int index, bool slideshow)
    {
        InitializeComponent();
        _paths = paths;
        _index = Math.Clamp(index, 0, Math.Max(0, paths.Count - 1));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _timer.Tick += (_, _) => ShowNext();
        AppWindow.Title = "Orical Photos";
        Root.Loaded += (_, _) =>
        {
            Root.Focus(FocusState.Programmatic);
            ShowCurrent();
            if (slideshow)
                TogglePlay();
        };
    }

    /// <summary>
    /// Fenêtre normale, possédée par la fenêtre principale, donc toujours devant elle.
    /// </summary>
    public void Present()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (App.MainWindow is not null)
            SetWindowLongPtr(hwnd, GwlpHwndParent, WindowNative.GetWindowHandle(App.MainWindow));

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea
                   ?? new RectInt32(0, 0, 1400, 900);
        const int width = 1180;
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

    private void ShowCurrent()
    {
        if (_paths.Count == 0)
            return;
        var path = _paths[_index];
        Photo.Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = 3840 };
        Caption.Text = $"{_index + 1} / {_paths.Count}   {Path.GetFileName(path)}";
        AppWindow.Title = Path.GetFileName(path);
        Scroller.ChangeView(0, 0, 1);
    }

    private void ShowNext()
    {
        if (_paths.Count == 0)
            return;
        _index = (_index + 1) % _paths.Count;
        ShowCurrent();
    }

    private void ShowPrevious()
    {
        if (_paths.Count == 0)
            return;
        _index = (_index - 1 + _paths.Count) % _paths.Count;
        ShowCurrent();
    }

    private void TogglePlay()
    {
        _playing = !_playing;
        PlayButton.Content = _playing ? "Pause" : "Lecture";
        if (_playing)
            _timer.Start();
        else
            _timer.Stop();
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => ShowPrevious();
    private void Next_Click(object sender, RoutedEventArgs e) => ShowNext();
    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_paths.Count == 0)
            return;
        try
        {
            PhotoPrinter.Print([_paths[_index]], WindowNative.GetWindowHandle(this));
        }
        catch (Exception exception)
        {
            Caption.Text = exception.Message;
        }
    }

    private void FullScreen_Click(object sender, RoutedEventArgs e)
    {
        _fullScreen = !_fullScreen;
        AppWindow.SetPresenter(_fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                if (_fullScreen)
                    FullScreen_Click(this, new RoutedEventArgs());
                else
                    Close();
                break;
            case Windows.System.VirtualKey.Right:
                ShowNext();
                break;
            case Windows.System.VirtualKey.Left:
                ShowPrevious();
                break;
            case Windows.System.VirtualKey.Space:
                TogglePlay();
                break;
            case Windows.System.VirtualKey.F11:
                FullScreen_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private const int GwlpHwndParent = -8;

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
