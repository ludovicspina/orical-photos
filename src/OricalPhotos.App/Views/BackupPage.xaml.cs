using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OricalPhotos.App.ViewModels;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace OricalPhotos.App.Views;

public sealed partial class BackupPage : Page
{
    public BackupPage()
    {
        ViewModel = App.Get<BackupViewModel>();
        InitializeComponent();
    }

    public BackupViewModel ViewModel { get; }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Attach(DispatcherQueue);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is null)
            return;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            await ViewModel.LinkAsync(folder.Path);
    }

    private async void Open_Click(object sender, RoutedEventArgs e) => await ViewModel.OpenLinkedAsync();

    private async void OpenOther_Click(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync();
        if (folder is not null)
            await ViewModel.OpenFolderAsync(folder.Path);
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Réimporter",
            Content = "Les photos de la sauvegarde qui ne sont plus dans la bibliothèque y sont recopiées. Celles déjà présentes restent telles quelles.",
            PrimaryButtonText = "Réimporter",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        await ViewModel.ImportLinkedAsync();
    }

    private async void ImportOpened_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Réimporter",
            Content = "Les photos de ce dossier qui ne sont plus dans la bibliothèque y sont recopiées. Celles déjà présentes restent telles quelles.",
            PrimaryButtonText = "Réimporter",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        await ViewModel.ImportOpenedAsync();
    }

    private void Opened_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        var photos = ViewModel.OpenedPhotos;
        if (photos.Count == 0)
            return;
        var selected = OpenedGallery.SelectedItem as BackupPhotoItem;
        var index = selected is null ? 0 : photos.ToList().FindIndex(item => item.Path == selected.Path);
        var viewer = new ViewerWindow(photos.Select(item => item.Path).ToList(), Math.Max(0, index), slideshow: false);
        viewer.Present();
    }

    private async Task<Windows.Storage.StorageFolder?> PickFolderAsync()
    {
        if (App.MainWindow is null)
            return null;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        picker.FileTypeFilter.Add("*");
        return await picker.PickSingleFolderAsync();
    }
}
