using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OricalPhotos.App.ViewModels;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace OricalPhotos.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = App.Get<SettingsViewModel>();
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadCommand.ExecuteAsync(null);
        ThumbBox.Value = ViewModel.ThumbnailSize;
        ParallelBox.Value = ViewModel.IndexParallelism;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ThumbnailSize = (int)ThumbBox.Value;
        ViewModel.IndexParallelism = (int)ParallelBox.Value;
        await ViewModel.SaveCommand.ExecuteAsync(null);
    }

    private void BrowseLibrary_Click(object sender, RoutedEventArgs e) => _ = PickAsync(path => ViewModel.LibraryRoot = path);

    private async Task PickAsync(Action<string> assign)
    {
        if (App.MainWindow is null)
            return;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            assign(folder.Path);
    }

    }
