using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using OricalPhotos.App.Localization;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Infrastructure.Backup;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Plugins;
using OricalPhotos.Core.Text;

namespace OricalPhotos.App.ViewModels;

public sealed class DuplicateMemberViewModel
{
    public required long PhotoId { get; init; }
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required string Meta { get; init; }
    public string? ThumbnailPath { get; init; }
}

public sealed class DuplicateGroupViewModel
{
    public required string Title { get; init; }
    public required ObservableCollection<DuplicateMemberViewModel> Members { get; init; }
}

public partial class DuplicatesViewModel : ObservableObject
{
    private readonly IDuplicateService _duplicates;
    private readonly IPhotoFileService _files;
    private readonly ISettingsService _settings;
    private readonly ILogger<DuplicatesViewModel> _logger;
    private DispatcherQueue? _dispatcher;

    public DuplicatesViewModel(
        IDuplicateService duplicates,
        IPhotoFileService files,
        ISettingsService settings,
        ILogger<DuplicatesViewModel> logger)
    {
        _duplicates = duplicates;
        _files = files;
        _settings = settings;
        _logger = logger;
    }

    public ObservableCollection<DuplicateGroupViewModel> Groups { get; } = [];

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _showPerceptual;

    public void Attach(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    [RelayCommand]
    public async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            await _duplicates.RebuildExactAsync(CancellationToken.None);
            await ShowAsync(DuplicateKind.Exact);
            StatusText = Strings.Get("DuplicatesReady");
        });
    }

    [RelayCommand]
    private async Task ScanSimilarAsync()
    {
        await RunAsync(async () =>
        {
            var settings = await _settings.GetAsync(CancellationToken.None);
            var progress = new Progress<IndexProgress>(report => OnUi(() =>
                StatusText = $"{Strings.Get("StageAnalyze")} {report.Processed:N0}/{report.Discovered:N0}"));
            var count = await _duplicates.RebuildPerceptualAsync(settings.PerceptualThreshold, progress, CancellationToken.None);
            ShowPerceptual = true;
            await ShowAsync(DuplicateKind.Perceptual);
            StatusText = $"{count} groupe(s) de photos similaires.";
        });
    }

    [RelayCommand]
    private async Task ShowExactAsync()
    {
        ShowPerceptual = false;
        await ShowAsync(DuplicateKind.Exact);
    }

    [RelayCommand]
    private Task KeepAsync(DuplicateMemberViewModel? member)
    {
        if (member is null)
            return Task.CompletedTask;

        var group = Groups.FirstOrDefault(item => item.Members.Any(candidate => candidate.PhotoId == member.PhotoId));
        if (group is null)
            return Task.CompletedTask;

        var remove = group.Members.Where(item => item.PhotoId != member.PhotoId).Select(item => item.PhotoId).ToList();
        return RunAsync(async () =>
        {
            var result = await _files.SoftDeleteManyAsync(remove, CancellationToken.None);
            if (result.Failed > 0)
                StatusText = string.Join(" ", result.Errors.Take(2));
            await ShowAsync(ShowPerceptual ? DuplicateKind.Perceptual : DuplicateKind.Exact);
        });
    }

    private async Task ShowAsync(DuplicateKind kind)
    {
        var groups = await _duplicates.GetGroupsAsync(kind, CancellationToken.None);
        OnUi(() =>
        {
            Groups.Clear();
            foreach (var group in groups)
            {
                var title = kind == DuplicateKind.Exact
                    ? $"{group.Members.Count} fichiers identiques"
                    : $"{group.Members.Count} fichiers similaires";
                Groups.Add(new DuplicateGroupViewModel
                {
                    Title = title,
                    Members = new ObservableCollection<DuplicateMemberViewModel>(group.Members.Select(member => new DuplicateMemberViewModel
                    {
                        PhotoId = member.PhotoId,
                        FileName = member.FileName,
                        FilePath = member.FilePath,
                        ThumbnailPath = member.ThumbnailPath,
                        Meta = $"{ByteSize.Format(member.FileSize)} · distance {member.Distance}"
                    }))
                });
            }
        });
    }

    private async Task RunAsync(Func<Task> action)
    {
        OnUi(() => IsBusy = true);
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Doublons");
            OnUi(() => StatusText = exception.Message);
        }
        finally
        {
            OnUi(() => IsBusy = false);
        }
    }

    private void OnUi(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
            action();
        else
            _dispatcher.TryEnqueue(() => action());
    }
}

public sealed class BackupPhotoItem
{
    public required string Path { get; init; }
    public required string Name { get; init; }
}

public partial class BackupViewModel : ObservableObject
{
    private readonly IBackupService _backup;
    private readonly ISettingsService _settings;
    private readonly IPhotoRepository _repository;
    private readonly IIndexingService _indexing;
    private readonly ILibraryWatcher _watcher;
    private readonly ILogger<BackupViewModel> _logger;
    private DispatcherQueue? _dispatcher;
    private string? _openedRoot;

    public BackupViewModel(
        IBackupService backup,
        ISettingsService settings,
        IPhotoRepository repository,
        IIndexingService indexing,
        ILibraryWatcher watcher,
        ILogger<BackupViewModel> logger)
    {
        _backup = backup;
        _settings = settings;
        _repository = repository;
        _indexing = indexing;
        _watcher = watcher;
        _logger = logger;
    }

    [ObservableProperty] private bool _hasBackup;
    [ObservableProperty] private bool _diskReady;
    [ObservableProperty] private string _diskTitle = "";
    [ObservableProperty] private string _serialText = "";
    [ObservableProperty] private string _folderText = "";
    [ObservableProperty] private string _presenceText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _openedTitle = "";

    public ObservableCollection<BackupPhotoItem> OpenedPhotos { get; } = [];

    public bool CanRun => HasBackup && DiskReady && !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    partial void OnHasBackupChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    partial void OnDiskReadyChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    public void Attach(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    [RelayCommand]
    public async Task LoadAsync()
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        if (string.IsNullOrWhiteSpace(settings.BackupVolumeSerial) && Directory.Exists(settings.BackupRoot))
        {
            var linked = BackupDisk.TryLink(settings.BackupRoot);
            if (linked is not null)
            {
                BackupDisk.Remember(settings, linked.Value);
                await _settings.SaveAsync(settings, CancellationToken.None);
            }
        }

        var history = await _repository.GetBackupHistoryAsync(1, CancellationToken.None);
        Show(settings, history.FirstOrDefault());
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        var destination = BackupDisk.Locate(settings);
        if (destination is null)
        {
            Show(settings, null);
            StatusText = string.IsNullOrWhiteSpace(settings.BackupVolumeLabel)
                ? "Branchez le disque de sauvegarde."
                : $"Branchez le disque « {settings.BackupVolumeLabel} ».";
            return;
        }

        if (!string.Equals(settings.BackupRoot, destination, StringComparison.OrdinalIgnoreCase))
        {
            settings.BackupRoot = destination;
            await _settings.SaveAsync(settings, CancellationToken.None);
        }

        OnUi(() => IsBusy = true);
        try
        {
            var progress = new Progress<IndexProgress>(report => OnUi(() =>
            {
                ProgressValue = report.Discovered == 0 ? 0 : Math.Min(100, (report.Processed + report.Skipped + report.Failed) * 100d / report.Discovered);
                StatusText = $"{report.Processed} copiés · {report.Skipped} ignorés · {report.Failed} échecs";
            }));
            var report = await _backup.RunAsync(settings.LibraryRoot, destination, progress, CancellationToken.None);
            StatusText = $"{Strings.Get("BackupDone")} {report.Copied} copiés, {report.Skipped} ignorés, {report.Failed} échecs.";
            await LoadAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Sauvegarde");
            StatusText = exception.Message;
        }
        finally
        {
            OnUi(() => IsBusy = false);
        }
    }

    public async Task LinkAsync(string path)
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        if (BackupDisk.OverlapsLibrary(path, settings.LibraryRoot))
        {
            StatusText = "Choisissez un dossier en dehors de la bibliothèque.";
            return;
        }

        var linked = BackupDisk.TryLink(path);
        if (linked is null)
        {
            StatusText = "Ce dossier n'est pas sur un disque accessible.";
            return;
        }

        BackupDisk.Remember(settings, linked.Value);
        await _settings.SaveAsync(settings, CancellationToken.None);
        var history = await _repository.GetBackupHistoryAsync(1, CancellationToken.None);
        Show(settings, history.FirstOrDefault());
        StatusText = "Sauvegarde liée à ce disque.";
    }

    public async Task OpenLinkedAsync()
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        var folder = BackupDisk.Locate(settings);
        if (folder is null)
        {
            StatusText = "Branchez le disque pour ouvrir la sauvegarde.";
            return;
        }

        await OpenFolderAsync(folder, settings.BackupVolumeLabel);
    }

    public async Task OpenFolderAsync(string folder, string? title = null)
    {
        OnUi(() =>
        {
            IsBusy = true;
            StatusText = "Lecture de la sauvegarde…";
        });
        try
        {
            var photos = await Task.Run(() => BackupRestore.ListPhotos(folder));
            OnUi(() =>
            {
                _openedRoot = folder;
                OpenedPhotos.Clear();
                foreach (var path in photos)
                    OpenedPhotos.Add(new BackupPhotoItem { Path = path, Name = System.IO.Path.GetFileName(path) });
                OpenedTitle = string.IsNullOrWhiteSpace(title) ? folder : $"{title} · {folder}";
                IsOpen = true;
                StatusText = photos.Count == 0
                    ? "Aucune photo dans cette sauvegarde."
                    : $"{photos.Count} photos. Double-cliquez pour les voir.";
            });
        }
        finally
        {
            OnUi(() => IsBusy = false);
        }
    }

    public Task ImportLinkedAsync() => ImportCore(null);

    public Task ImportOpenedAsync() => ImportCore(_openedRoot);

    private async Task ImportCore(string? folder)
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        var source = string.IsNullOrWhiteSpace(folder) ? BackupDisk.Locate(settings) : folder;
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
        {
            StatusText = "Branchez le disque, ou ouvrez un dossier de sauvegarde.";
            return;
        }

        if (BackupDisk.OverlapsLibrary(source, settings.LibraryRoot))
        {
            StatusText = "Cette sauvegarde est dans la bibliothèque. Choisissez un autre dossier.";
            return;
        }

        OnUi(() => IsBusy = true);
        _watcher.Pause();
        try
        {
            var report = await Task.Run(() => BackupRestore.ImportMissing(source, settings.LibraryRoot));
            if (report.ImportedPaths.Count > 0)
                await _indexing.IndexFilesAsync(report.ImportedPaths, null, CancellationToken.None);
            OnUi(() =>
            {
                StatusText = report.Failed == 0
                    ? $"{report.Copied} réimportées, {report.AlreadyThere} déjà dans la bibliothèque."
                    : $"{report.Copied} réimportées, {report.Failed} échecs. {report.Errors.FirstOrDefault()}";
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Réimport de la sauvegarde");
            OnUi(() => StatusText = exception.Message);
        }
        finally
        {
            _watcher.Resume();
            OnUi(() => IsBusy = false);
        }
    }

    private void Show(AppSettings settings, BackupReport? last)
    {
        var located = BackupDisk.Locate(settings);
        var label = string.IsNullOrWhiteSpace(settings.BackupVolumeLabel) ? "Disque" : settings.BackupVolumeLabel;
        OnUi(() =>
        {
            HasBackup = !string.IsNullOrWhiteSpace(settings.BackupRoot) || !string.IsNullOrWhiteSpace(settings.BackupVolumeSerial);
            DiskReady = located is not null;
            DiskTitle = label;
            SerialText = settings.BackupVolumeSerial;
            FolderText = located ?? settings.BackupRoot;
            PresenceText = !HasBackup
                ? ""
                : located is null
                    ? $"Branchez le disque « {label} »."
                    : "Disque reconnu.";
            if (last is not null && string.IsNullOrWhiteSpace(StatusText))
                StatusText = $"Dernière sauvegarde : {last.Copied} copiés, {last.Skipped} déjà à jour.";
        });
    }

    private void OnUi(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
            action();
        else
            _dispatcher.TryEnqueue(() => action());
    }
}

public sealed class PluginRow
{
    public required string Name { get; init; }
    public required string Description { get; init; }
}

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly ILogger<SettingsViewModel> _logger;

    public SettingsViewModel(ISettingsService settings, IEnumerable<IPhotoPlugin> plugins, ILogger<SettingsViewModel> logger)
    {
        _settings = settings;
        _logger = logger;
        Plugins = plugins
            .GroupBy(plugin => plugin.Id)
            .Select(group => group.First())
            .Select(plugin => new PluginRow { Name = plugin.DisplayName, Description = plugin.Description })
            .ToList();
    }

    public IReadOnlyList<PluginRow> Plugins { get; }
    public IReadOnlyList<string> Themes { get; } = ["Dark"];
    public IReadOnlyList<string> Languages { get; } = ["fr-FR", "en-US"];

    [ObservableProperty] private string _libraryRoot = "";
    [ObservableProperty] private string _theme = "Default";
    [ObservableProperty] private string _language = "fr-FR";
    [ObservableProperty] private int _thumbnailSize = 256;
    [ObservableProperty] private int _indexParallelism = 4;
    [ObservableProperty] private int _perceptualThreshold = 8;
    [ObservableProperty] private bool _indexOnStartup = true;
    [ObservableProperty] private bool _protectDeletions = true;
    [ObservableProperty] private string _renamePattern = "{date:yyyyMMdd_HHmmss}_{index:000}";
    [ObservableProperty] private string _statusText = "";

    [RelayCommand]
    public async Task LoadAsync()
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        LibraryRoot = settings.LibraryRoot;
        Theme = "Dark";
        Language = settings.Language;
        ThumbnailSize = settings.ThumbnailSize;
        IndexParallelism = settings.IndexParallelism;
        PerceptualThreshold = settings.PerceptualThreshold;
        IndexOnStartup = settings.IndexOnStartup;
        ProtectDeletions = settings.ProtectDeletions;
        RenamePattern = settings.RenamePattern;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            var settings = await _settings.GetAsync(CancellationToken.None);
            settings.LibraryRoot = LibraryRoot.Trim();
            settings.Theme = "Dark";
            settings.Language = Language;
            settings.ThumbnailSize = ThumbnailSize;
            settings.IndexParallelism = IndexParallelism;
            settings.PerceptualThreshold = PerceptualThreshold;
            settings.IndexOnStartup = IndexOnStartup;
            settings.ProtectDeletions = ProtectDeletions;
            settings.RenamePattern = RenamePattern;
            await _settings.SaveAsync(settings, CancellationToken.None);
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Language;
            if (App.MainWindow is MainWindow window)
                window.ApplyTheme(Theme);
            StatusText = Strings.Get("SettingsSaved") + " " + Strings.Get("RestartLanguage");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Enregistrement des paramètres");
            StatusText = exception.Message;
        }
    }
}
