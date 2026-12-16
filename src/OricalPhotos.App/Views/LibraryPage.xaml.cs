using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OricalPhotos.App.Devices;
using OricalPhotos.App.Printing;
using OricalPhotos.App.ViewModels;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace OricalPhotos.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        ViewModel = App.Get<LibraryViewModel>();
        InitializeComponent();
        DataContext = ViewModel;
    }

    public LibraryViewModel ViewModel { get; }

    public static readonly DependencyProperty TileSizeProperty =
        DependencyProperty.Register(nameof(TileSize), typeof(double), typeof(LibraryPage), new PropertyMetadata(240.0));

    public double TileSize
    {
        get => (double)GetValue(TileSizeProperty);
        set => SetValue(TileSizeProperty, value);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Attach(DispatcherQueue);
        ApplyViewMode();
        ExtensionBox.SelectedIndex = 0;
        await ViewModel.InitializeAsync();
    }

    private void ApplyViewMode()
    {
        if (ViewModel.IsGridView)
        {
            Gallery.ItemTemplate = (DataTemplate)Resources["GridTemplate"];
            Gallery.ItemsPanel = (ItemsPanelTemplate)Resources["GridPanel"];
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitTiles);
        }
        else
        {
            Gallery.ItemTemplate = (DataTemplate)Resources["ListTemplate"];
            Gallery.ItemsPanel = (ItemsPanelTemplate)Resources["ListPanel"];
        }
    }

    private bool _fitting;

    private void Gallery_SizeChanged(object sender, SizeChangedEventArgs e) => FitTiles();

    private void FitTiles()
    {
        if (_fitting || !ViewModel.IsGridView)
            return;

        _fitting = true;
        try
        {
            FitTilesCore();
        }
        finally
        {
            _fitting = false;
        }
    }

    private void FitTilesCore()
    {
        if (!ViewModel.IsGridView)
            return;

        var viewport = FindScrollViewer(Gallery)?.ViewportWidth ?? 0;
        if (viewport < 80)
            viewport = Gallery.ActualWidth;
        if (viewport < 80)
            return;

        var columns = Math.Max(1, (int)Math.Floor(viewport / 260.0));
        var size = Math.Floor(viewport / columns);
        if (size < 80)
            return;

        if (Gallery.ItemsPanelRoot is ItemsWrapGrid wrap)
        {
            wrap.ItemWidth = size;
            wrap.ItemHeight = size;
        }

        if (Math.Abs(TileSize - size) >= 0.5)
            TileSize = size;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
            return viewer;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, index));
            if (found is not null)
                return found;
        }

        return null;
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsGridView = !ViewModel.IsGridView;
        ApplyViewMode();
    }

    private void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            ViewModel.QueueSearch(sender.Text);
    }

    private void Extension_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ExtensionBox.SelectedItem is string extension)
            ViewModel.ExtensionFilter = extension;
    }

    private void Filter_LostFocus(object sender, RoutedEventArgs e) => _ = ViewModel.RefreshCommand.ExecuteAsync(null);

    private DateTimeOffset? _from;
    private DateTimeOffset? _to;

    private void FromDate_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        _from = args.NewDate;
        ViewModel.SetDateRange(_from, _to);
    }

    private void ToDate_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        _to = args.NewDate;
        ViewModel.SetDateRange(_from, _to);
    }

    private void Folder_Invoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderItem { IsGroup: false } folder)
            _ = ViewModel.SelectFolderAsync(folder);
    }

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => ViewModel.SetSelection(Gallery.SelectedItems.OfType<PhotoTile>().Select(tile => tile.Id).ToList());

    private void Gallery_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => OpenViewer(slideshow: false);

    private void Slideshow_Click(object sender, RoutedEventArgs e) => OpenViewer(slideshow: true);

    private async void Print_Click(object sender, RoutedEventArgs e)
    {
        var paths = Gallery.SelectedItems.OfType<PhotoTile>().Select(tile => tile.FilePath).ToList();
        if (paths.Count == 0)
        {
            var dialog = new ContentDialog
            {
                Title = "Impression",
                Content = "Sélectionnez une photo à imprimer.",
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            return;
        }

        try
        {
            var owner = App.MainWindow is null ? IntPtr.Zero : WindowNative.GetWindowHandle(App.MainWindow);
            PhotoPrinter.Print(paths, owner);
        }
        catch (Exception exception)
        {
            var dialog = new ContentDialog
            {
                Title = "Impression",
                Content = exception.Message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
        }
    }

    private async void Phone_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is null)
            return;

        var devices = await PhoneTransfer.ListDevicesAsync();
        var content = BuildPhoneDialog(devices, out var combo);
        var dialog = new ContentDialog
        {
            Title = "Vider le téléphone",
            Content = content,
            PrimaryButtonText = devices.Count > 0 ? "Copier puis effacer" : "Choisir le dossier",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (devices.Count > 0)
            dialog.SecondaryButtonText = "Choisir un dossier";

        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None)
            return;

        StorageFolder? folder = null;
        if (choice == ContentDialogResult.Primary && devices.Count > 0)
        {
            var index = combo?.SelectedIndex is int selected && selected >= 0 ? selected : 0;
            folder = PhoneTransfer.OpenDevice(devices[index]);
        }

        if (folder is null)
            folder = await PickPhoneFolderAsync();
        if (folder is null)
            return;

        await ViewModel.ImportPhoneAsync(folder);
    }

    private static StackPanel BuildPhoneDialog(IReadOnlyList<Windows.Devices.Enumeration.DeviceInformation> devices, out ComboBox? combo)
    {
        combo = null;
        var panel = new StackPanel { Spacing = 12, MaxWidth = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = "Les photos et les vidéos sont copiées dans le dossier Telephone de la bibliothèque, puis supprimées du téléphone. Android, iPhone ou carte mémoire : branchez l'appareil, déverrouillez-le et autorisez l'accès. Les autres fichiers restent en place.",
            TextWrapping = TextWrapping.Wrap
        });
        if (devices.Count > 1)
        {
            combo = new ComboBox
            {
                ItemsSource = devices.Select(device => device.Name).ToList(),
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            panel.Children.Add(combo);
        }
        else if (devices.Count == 1)
        {
            panel.Children.Add(new TextBlock { Text = devices[0].Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        }

        return panel;
    }

    private static async Task<StorageFolder?> PickPhoneFolderAsync()
    {
        if (App.MainWindow is null)
            return null;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        return await picker.PickSingleFolderAsync();
    }

    private async void Move_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is null)
            return;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            await ViewModel.MoveSelectionAsync(folder.Path);
    }

    private void Error_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ErrorMessage = null;

    private void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or AutoSuggestBox)
            return;

        if (e.Key == Windows.System.VirtualKey.Delete)
            _ = ViewModel.DeleteCommand.ExecuteAsync(null);
    }

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        var paths = Gallery.SelectedItems.OfType<PhotoTile>().Select(tile => tile.FilePath).Take(3).ToList();
        if (paths.Count < 2)
        {
            var dialog = new ContentDialog
            {
                Title = "Comparaison",
                Content = "Sélectionnez deux ou trois photos.",
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            };
            await dialog.ShowAsync();
            return;
        }

        new CompareWindow(paths).Present();
    }

    private void Caption_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
            _ = ViewModel.SaveCaptionAsync(box.Text);
    }

    private void OpenViewer(bool slideshow)
    {
        var tiles = ViewModel.CurrentTiles;
        if (tiles.Count == 0)
            return;
        var selected = Gallery.SelectedItem as PhotoTile ?? tiles[0];
        var index = Math.Max(0, tiles.ToList().FindIndex(tile => tile.Id == selected.Id));
        var paths = tiles.Select(tile => tile.FilePath).ToList();
        var viewer = new ViewerWindow(paths, index, slideshow);
        viewer.Present();
    }
}
