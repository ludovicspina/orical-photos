using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;
using OricalPhotos.App.Views;
using Windows.Graphics;
using Windows.UI;

namespace OricalPhotos.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        PaintCaptionButtons();
        AppWindow.Resize(new SizeInt32(1360, 860));
        AppWindow.Title = "Orical Photos";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "OricalPhotos.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);
        Root.RequestedTheme = ElementTheme.Dark;
        Select("library");
    }

    public void ApplyTheme(string theme)
    {
        Root.RequestedTheme = ElementTheme.Dark;
    }

    private void PaintCaptionButtons()
    {
        var titleBar = AppWindow.TitleBar;
        var transparent = Color.FromArgb(0, 0, 0, 0);
        var text = Color.FromArgb(255, 0xF5, 0xF5, 0xF5);
        titleBar.ButtonBackgroundColor = transparent;
        titleBar.ButtonInactiveBackgroundColor = transparent;
        titleBar.ButtonHoverBackgroundColor = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
        titleBar.ButtonPressedBackgroundColor = Color.FromArgb(255, 0x7C, 0x3A, 0xED);
        titleBar.ButtonForegroundColor = text;
        titleBar.ButtonHoverForegroundColor = Color.FromArgb(255, 255, 255, 255);
        titleBar.ButtonPressedForegroundColor = Color.FromArgb(255, 255, 255, 255);
        titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 0x73, 0x73, 0x73);
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
            Select(tag);
    }

    private void Select(string tag)
    {
        Highlight(NavLibraryText, NavLibraryMark, tag == "library");
        Highlight(NavBackupText, NavBackupMark, tag == "backup");
        Highlight(NavSettingsText, NavSettingsMark, tag == "settings");

        var page = tag switch
        {
            "backup" => typeof(BackupPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(LibraryPage)
        };

        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page);
    }

    private static void Highlight(TextBlock label, Border mark, bool on)
    {
        label.Foreground = new SolidColorBrush(on
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(255, 0xA3, 0xA3, 0xA3));
        label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        mark.Background = new SolidColorBrush(on
            ? Color.FromArgb(255, 0x8B, 0x5C, 0xF6)
            : Color.FromArgb(0, 0, 0, 0));
    }
}
