using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using OricalPhotos.App.Devices;
using OricalPhotos.App.Localization;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;
using Windows.Storage;

namespace OricalPhotos.App.ViewModels;

public partial class LibraryViewModel : ObservableObject
{
    private readonly IIndexingService _indexing;
    private readonly ISearchService _search;
    private readonly IPhotoRepository _repository;
    private readonly IPhotoFileService _files;
    private readonly ISettingsService _settings;
    private readonly ILibraryWatcher _watcher;
    private readonly ILogger<LibraryViewModel> _logger;
    private DispatcherQueue? _dispatcher;
    private CancellationTokenSource? _indexCts;
    private CancellationTokenSource? _searchCts;
    private long? _folderId;
    private string? _fromDate;
    private string? _toDate;
    private bool _ready;
    private int _reloadVersion;
    private IReadOnlyList<FolderNode> _folderNodes = [];
    private IReadOnlyList<AlbumSummary> _albumSummaries = [];

    public LibraryViewModel(
        IIndexingService indexing,
        ISearchService search,
        IPhotoRepository repository,
        IPhotoFileService files,
        ISettingsService settings,
        ILibraryWatcher watcher,
        ILogger<LibraryViewModel> logger)
    {
        _indexing = indexing;
        _search = search;
        _repository = repository;
        _files = files;
        _settings = settings;
        _watcher = watcher;
        _logger = logger;
        Sorts =
        [
            new(Strings.Get("SortTakenDesc"), PhotoSort.TakenDesc),
            new(Strings.Get("SortTakenAsc"), PhotoSort.TakenAsc),
            new(Strings.Get("SortNameAsc"), PhotoSort.NameAsc),
            new(Strings.Get("SortNameDesc"), PhotoSort.NameDesc),
            new(Strings.Get("SortSizeDesc"), PhotoSort.SizeDesc),
            new(Strings.Get("SortSizeAsc"), PhotoSort.SizeAsc)
        ];
        SelectedSort = Sorts[0];
        Details = new PhotoDetailsModel();
    }

    public ObservableCollection<FolderItem> FolderRoots { get; } = [];
    public ObservableCollection<AlbumOption> Albums { get; } = [];
    public IReadOnlyList<SortOption> Sorts { get; }

    [ObservableProperty] private PhotoCollection? _photos;
    [ObservableProperty] private PhotoDetailsModel _details = new();
    [ObservableProperty] private bool _hasDetails;
    [ObservableProperty] private SortOption? _selectedSort;
    [ObservableProperty] private AlbumOption? _selectedAlbum;
    [ObservableProperty] private AlbumOption? _destinationAlbum;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _isIndexing;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private bool _filterEmpty;
    [ObservableProperty] private bool _isGridView = true;
    [ObservableProperty] private bool _needsFix;
    [ObservableProperty] private string _captionText = "";
    [ObservableProperty] private string _ratingLabel = "";
    [ObservableProperty] private bool _trashOnly;
    [ObservableProperty] private string _extensionFilter = "Tous";
    [ObservableProperty] private string _cameraFilter = "";
    [ObservableProperty] private string _newTag = "";
    [ObservableProperty] private string _newAlbumName = "";
    [ObservableProperty] private string _renamePattern = "{date:yyyyMMdd_HHmmss}_{index:000}";
    [ObservableProperty] private string _folderLabel = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressIndeterminate;
    [ObservableProperty] private int _selectedCount;

    public void Attach(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    public async Task InitializeAsync()
    {
        if (_ready)
            return;

        try
        {
            await _repository.InitializeAsync(CancellationToken.None);
            var settings = await _settings.GetAsync(CancellationToken.None);
            if (string.IsNullOrWhiteSpace(settings.LibraryRoot))
            {
                settings.LibraryRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                await _settings.SaveAsync(settings, CancellationToken.None);
            }

            RenamePattern = settings.RenamePattern;
            FolderLabel = Strings.Get("AllPhotos");
            await ReloadFoldersAsync();
            await ReloadAlbumsAsync();
            _ready = true;
            await ReloadPhotosAsync();
            _watcher.Changed += OnLibraryChanged;
            if (Directory.Exists(settings.LibraryRoot))
                _watcher.Start(settings.LibraryRoot);
            StatusText = Strings.Get("Ready");
            if (settings.IndexOnStartup)
                _ = IndexAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Initialisation de la bibliothèque");
            ErrorMessage = exception.Message;
        }
    }

    public void QueueSearch(string text)
    {
        SearchText = text;
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = DebouncedSearchAsync(cts.Token);
    }

    public void SetDateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        _fromDate = from?.ToString("yyyy-MM-dd");
        _toDate = to?.ToString("yyyy-MM-dd");
        _ = ReloadPhotosAsync();
    }

    public Task SelectFolderAsync(FolderItem? folder)
    {
        if (folder is null || folder.IsGroup)
            return Task.CompletedTask;

        if (folder.AlbumId is long albumId)
        {
            _folderId = null;
            var option = Albums.FirstOrDefault(item => item.Id == albumId);
            if (option is not null && SelectedAlbum?.Id != option.Id)
            {
                SelectedAlbum = option;
                return Task.CompletedTask;
            }

            FolderLabel = folder.Name;
            return ReloadPhotosAsync();
        }

        _folderId = folder.Id;
        FolderLabel = folder.Name;
        var all = Albums.FirstOrDefault(item => item.Id is null);
        if (SelectedAlbum?.Id is not null && all is not null)
        {
            SelectedAlbum = all;
            return Task.CompletedTask;
        }

        return ReloadPhotosAsync();
    }

    public void SetSelection(IReadOnlyList<long> ids)
    {
        _selectedIds = ids.ToList();
        SelectedCount = ids.Count;
        _ = LoadDetailsAsync();
    }

    public IReadOnlyList<PhotoTile> CurrentTiles => Photos?.ToList() ?? [];

    [RelayCommand]
    private Task IndexAsync() => RunIndexAsync();

    [RelayCommand]
    private void CancelIndex() => _indexCts?.Cancel();

    [RelayCommand]
    private Task RefreshAsync() => ReloadPhotosAsync();

    [RelayCommand]
    private async Task CreateAlbumAsync()
    {
        if (string.IsNullOrWhiteSpace(NewAlbumName))
            return;
        var name = NewAlbumName.Trim();
        var id = await _repository.CreateAlbumAsync(name, CancellationToken.None);
        var added = _selectedIds.Count;
        if (added > 0)
            await _repository.AddToAlbumAsync(id, _selectedIds, CancellationToken.None);
        NewAlbumName = "";
        await ReloadAlbumsAsync();
        DestinationAlbum = Albums.FirstOrDefault(album => album.Id == id) ?? DestinationAlbum;
        StatusText = added == 0
            ? $"Album « {name} » créé. Il est vide : sélectionnez des photos puis « Ajouter la sélection à l'album »."
            : $"Album « {name} » créé, {added} photo(s) ajoutée(s). La bibliothèque reste affichée.";
    }

    [RelayCommand]
    private async Task AddToAlbumAsync()
    {
        if (DestinationAlbum?.IsSmart == true)
        {
            ErrorMessage = "Cet album se met à jour tout seul.";
            return;
        }

        if (DestinationAlbum?.Id is not long albumId)
        {
            StatusText = "Choisissez un album dans la liste, ou créez-en un.";
            return;
        }

        if (_selectedIds.Count == 0)
        {
            StatusText = "Sélectionnez au moins une photo.";
            return;
        }

        await _repository.AddToAlbumAsync(albumId, _selectedIds, CancellationToken.None);
        await ReloadAlbumsAsync();
        await LoadDetailsAsync();
        StatusText = $"{_selectedIds.Count} photo(s) ajoutée(s) à l'album.";
    }

    [RelayCommand]
    private Task RenameAsync() => RunFileOp(token => _files.RenameManyAsync(_selectedIds, RenamePattern, token));

    [RelayCommand]
    private Task DeleteAsync() => RunFileOp(token => _files.SoftDeleteManyAsync(_selectedIds, token));

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (Details is null || Details.IsMultiple)
            return;
        await RunFileOp(_ => _files.RestoreAsync(Details.Id, CancellationToken.None));
    }

    [RelayCommand]
    private void Open()
    {
        if (Details is { IsMultiple: false, FilePath: { Length: > 0 } path })
            _files.Open(path);
    }

    [RelayCommand]
    private void Reveal()
    {
        if (Details is { IsMultiple: false, FilePath: { Length: > 0 } path })
            _files.Reveal(path);
    }

    public Task MoveSelectionAsync(string directory) => RunFileOp(token => _files.MoveManyAsync(_selectedIds, directory, token));

    public async Task ApplyCurationAsync(int? rating, int? flag)
    {
        if (_selectedIds.Count == 0)
            return;
        await _repository.SetCurationAsync(_selectedIds, rating, flag, null, false, CancellationToken.None);
        PaintMarks(rating, flag);
        await LoadDetailsAsync();
    }

    public async Task SaveCaptionAsync(string? caption)
    {
        if (Details.IsMultiple || Details.Id == 0)
            return;
        await _repository.SetCurationAsync([Details.Id], null, null, caption, true, CancellationToken.None);
        CaptionText = caption?.Trim() ?? "";
    }

    public void NotifyCuration(string path, int? rating, int? flag)
    {
        if (Photos is null)
            return;
        foreach (var tile in Photos)
        {
            if (!string.Equals(tile.FilePath, path, StringComparison.OrdinalIgnoreCase))
                continue;
            if (rating is int stars)
                tile.Rating = stars;
            if (flag is int mark)
                tile.Flag = mark;
            tile.RefreshMark();
        }

        if (string.Equals(Details.FilePath, path, StringComparison.OrdinalIgnoreCase))
            _ = LoadDetailsAsync();
    }

    private void PaintMarks(int? rating, int? flag)
    {
        if (Photos is null)
            return;
        var ids = _selectedIds.ToHashSet();
        foreach (var tile in Photos)
        {
            if (!ids.Contains(tile.Id))
                continue;
            if (rating is int stars)
                tile.Rating = stars;
            if (flag is int mark)
                tile.Flag = mark;
            tile.RefreshMark();
        }
    }

    partial void OnErrorMessageChanged(string? value) => HasError = !string.IsNullOrWhiteSpace(value);

    partial void OnSelectedSortChanged(SortOption? value)
    {
        if (_ready)
            _ = ReloadPhotosAsync();
    }

    partial void OnSelectedAlbumChanged(AlbumOption? value)
    {
        if (value?.Id is not null)
        {
            _folderId = null;
            FolderLabel = value.Label;
        }

        if (_ready)
            _ = ReloadPhotosAsync();
    }

    partial void OnNeedsFixChanged(bool value)
    {
        if (_ready)
            _ = ReloadPhotosAsync();
    }

    partial void OnTrashOnlyChanged(bool value)
    {
        if (_ready)
            _ = ReloadPhotosAsync();
    }

    partial void OnExtensionFilterChanged(string value)
    {
        if (_ready)
            _ = ReloadPhotosAsync();
    }

    private List<long> _selectedIds = [];

    public async Task ImportPhoneAsync(StorageFolder source)
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        if (string.IsNullOrWhiteSpace(settings.LibraryRoot))
        {
            ErrorMessage = "Choisissez d'abord un dossier de bibliothèque.";
            return;
        }

        Directory.CreateDirectory(settings.LibraryRoot);
        _indexCts?.Cancel();
        _indexCts = new CancellationTokenSource();
        OnUi(() =>
        {
            IsIndexing = true;
            ProgressIndeterminate = true;
            ErrorMessage = null;
            StatusText = "Lecture du téléphone…";
        });
        _watcher.Pause();
        try
        {
            var progress = new Progress<string>(text => OnUi(() => StatusText = text));
            var report = await PhoneTransfer.RunAsync(source, settings.LibraryRoot, progress, _indexCts.Token);
            if (report.PhotoPaths.Count > 0)
                await _indexing.IndexFilesAsync(report.PhotoPaths, null, _indexCts.Token);
            _watcher.Stop();
            if (Directory.Exists(settings.LibraryRoot))
                _watcher.Start(settings.LibraryRoot);
            await ReloadFoldersAsync();
            await ReloadAlbumsAsync();
            await ReloadPhotosAsync();
            OnUi(() =>
            {
                StatusText = $"{report.Copied} copiées, {report.Deleted} effacées du téléphone.";
                ErrorMessage = report.Failed > 0 ? string.Join(" ", report.Errors.Take(2)) : null;
            });
        }
        catch (OperationCanceledException)
        {
            OnUi(() => StatusText = "Transfert annulé. Les fichiers déjà copiés sont dans Telephone.");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Transfert du téléphone");
            OnUi(() => ErrorMessage = exception.Message);
        }
        finally
        {
            _watcher.Resume();
            OnUi(() =>
            {
                IsIndexing = false;
                ProgressIndeterminate = false;
            });
        }
    }

    private async Task RunIndexAsync()
    {
        var settings = await _settings.GetAsync(CancellationToken.None);
        if (!Directory.Exists(settings.LibraryRoot))
        {
            ErrorMessage = "Le dossier de la bibliothèque est introuvable.";
            return;
        }

        _indexCts = new CancellationTokenSource();
        OnUi(() =>
        {
            IsIndexing = true;
            ProgressIndeterminate = true;
            ErrorMessage = null;
        });
        _watcher.Pause();
        try
        {
            var progress = new Progress<IndexProgress>(report => OnUi(() => ApplyProgress(report)));
            await _indexing.IndexLibraryAsync(settings.LibraryRoot, progress, _indexCts.Token);
            _watcher.Stop();
            _watcher.Start(settings.LibraryRoot);
            await ReloadFoldersAsync();
            await ReloadAlbumsAsync();
            await ReloadPhotosAsync();
        }
        catch (OperationCanceledException)
        {
            OnUi(() => StatusText = Strings.Get("IndexCancelled"));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Indexation");
            OnUi(() => ErrorMessage = exception.Message);
        }
        finally
        {
            OnUi(() =>
            {
                IsIndexing = false;
                ProgressIndeterminate = false;
            });
            _watcher.Resume();
            _indexCts.Dispose();
            _indexCts = null;
        }
    }

    private async Task DebouncedSearchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(280, cancellationToken);
            await ReloadPhotosAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReloadPhotosAsync()
    {
        if (!_ready || _dispatcher is null)
            return;

        var version = Interlocked.Increment(ref _reloadVersion);
        OnUi(() => IsBusy = true);
        try
        {
            var collection = new PhotoCollection(_dispatcher, 80, FetchPageAsync);
            await collection.LoadFirstPageAsync();
            if (version != Volatile.Read(ref _reloadVersion))
                return;

            OnUi(() =>
            {
                Photos = collection;
                var empty = collection.Count == 0;
                var filtered = HasActiveFilter();
                IsEmpty = empty && !filtered;
                FilterEmpty = empty && filtered;
                IsBusy = false;
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Chargement des photos");
            OnUi(() =>
            {
                ErrorMessage = exception.Message;
                IsBusy = false;
            });
        }
    }

    private async Task<IReadOnlyList<PhotoTile>> FetchPageAsync(int skip, int take, CancellationToken cancellationToken)
    {
        var page = await _search.SearchAsync(BuildQuery(skip, take), cancellationToken);
        if (skip == 0)
            OnUi(() => CountText = page.TotalCount is int total ? total.ToString("N0") : "");
        return page.Items.Select(ToTile).ToList();
    }

    private bool HasActiveFilter() =>
        SelectedAlbum?.Id is not null
        || _folderId is not null
        || !string.IsNullOrWhiteSpace(SearchText)
        || _fromDate is not null
        || _toDate is not null
        || !string.IsNullOrWhiteSpace(CameraFilter)
        || ExtensionFilter is not ("Tous" or "")
        || NeedsFix
        || TrashOnly;

    private PhotoQuery BuildQuery(int skip, int take) => new()
    {
        FolderId = _folderId,
        AlbumId = SelectedAlbum?.Id,
        SearchText = SearchText,
        TakenFrom = _fromDate,
        TakenTo = _toDate,
        CameraContains = string.IsNullOrWhiteSpace(CameraFilter) ? null : CameraFilter,
        Extension = ExtensionFilter is "Tous" or "" ? null : ExtensionFilter,
        OnlyNeedsFix = NeedsFix,
        OnlyDeleted = TrashOnly,
        Sort = SelectedSort?.Sort ?? PhotoSort.TakenDesc,
        Skip = skip,
        Take = take,
        IncludeTotal = skip == 0
    };

    private async Task ReloadFoldersAsync()
    {
        _folderNodes = await _repository.GetFoldersAsync(CancellationToken.None);
        PublishTree();
    }

    private async Task ReloadAlbumsAsync()
    {
        var albums = await _repository.GetAlbumsAsync(CancellationToken.None);
        _albumSummaries = albums;
        PublishTree();
        var selected = SelectedAlbum?.Id;
        var destination = DestinationAlbum?.Id;
        OnUi(() =>
        {
            Albums.Clear();
            Albums.Add(new AlbumOption(null, Strings.Get("AllAlbums")));
            foreach (var album in albums)
                Albums.Add(new AlbumOption(album.Id, $"{album.Name} ({album.PhotoCount})", album.Kind == "smart"));
            SelectedAlbum = Albums.FirstOrDefault(album => album.Id == selected) ?? Albums[0];
            DestinationAlbum = Albums.FirstOrDefault(album => album.Id == destination && album.Id is not null)
                ?? Albums.FirstOrDefault(album => album.Id is not null)
                ?? Albums[0];
        });
    }

    private async Task LoadDetailsAsync()
    {
        if (_selectedIds.Count != 1)
        {
            OnUi(() =>
            {
                Details = _selectedIds.Count == 0 ? new PhotoDetailsModel() : PhotoDetailsModel.Multiple(_selectedIds.Count);
                CaptionText = "";
                RatingLabel = "";
                HasDetails = _selectedIds.Count > 0;
            });
            return;
        }

        var details = await _repository.GetDetailsAsync(_selectedIds[0], CancellationToken.None);
        OnUi(() =>
        {
            Details = details is null ? new PhotoDetailsModel() : PhotoDetailsModel.From(details);
            CaptionText = Details.Caption;
            RatingLabel = PhotoTile.FormatMark(Details.Rating, Details.Flag);
            HasDetails = details is not null;
        });
    }

    private async Task RunFileOp(Func<CancellationToken, Task<FileOperationResult>> operation)
    {
        _watcher.Pause();
        try
        {
            var result = await operation(CancellationToken.None);
            OnUi(() => ErrorMessage = result.Failed > 0 ? string.Join(" ", result.Errors.Take(3)) : null);
            await ReloadFoldersAsync();
            await ReloadPhotosAsync();
            await LoadDetailsAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Opération sur les fichiers");
            OnUi(() => ErrorMessage = exception.Message);
        }
        finally
        {
            _watcher.Resume();
        }
    }

    private void OnLibraryChanged(object? sender, LibraryChange change) => _ = ApplyWatcherAsync(change);

    private async Task ApplyWatcherAsync(LibraryChange change)
    {
        if (IsIndexing)
            return;
        try
        {
            foreach (var path in change.Deletes)
                await _repository.MarkPathDeletedAsync(path, CancellationToken.None);
            if (change.Upserts.Count > 0)
                await _indexing.IndexFilesAsync(change.Upserts, null, CancellationToken.None);
            await ReloadFoldersAsync();
            await ReloadPhotosAsync();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Mise à jour après changement de fichier");
        }
    }

    private static PhotoTile ToTile(PhotoSummary photo)
    {
        var date = Timestamps.FormatForDisplay(photo.TakenAt, asUtc: false)
            ?? Timestamps.FormatForDisplay(photo.ModifiedUtc, asUtc: true)
            ?? "";
        var hasThumb = !string.IsNullOrWhiteSpace(photo.ThumbnailPath) && File.Exists(photo.ThumbnailPath);
        return new PhotoTile
        {
            Id = photo.Id,
            FilePath = photo.FilePath,
            FileName = photo.FileName,
            Subtitle = $"{date} · {ByteSize.Format(photo.FileSize)}",
            ThumbnailPath = hasThumb ? photo.ThumbnailPath : null,
            HasThumbnail = hasThumb,
            Rating = photo.Rating,
            Flag = photo.Flag,
            Mark = PhotoTile.FormatMark(photo.Rating, photo.Flag)
        };
    }

    private void PublishTree()
    {
        var roots = BuildTree(_folderNodes, _albumSummaries);
        OnUi(() =>
        {
            FolderRoots.Clear();
            foreach (var root in roots)
                FolderRoots.Add(root);
        });
    }

    private static ObservableCollection<FolderItem> BuildTree(IReadOnlyList<FolderNode> nodes, IReadOnlyList<AlbumSummary> albums)
    {
        var roots = new ObservableCollection<FolderItem>
        {
            new() { Name = Strings.Get("AllPhotos") }
        };

        AddAlbumGroup(roots, "Par date", albums.Where(album => AlbumGroup(album) == "date").OrderByDescending(album => album.Name, StringComparer.OrdinalIgnoreCase));
        AddAlbumGroup(roots, "Albums", albums.Where(album => AlbumGroup(album) == "manual").OrderBy(album => album.Name, StringComparer.OrdinalIgnoreCase), keepEmpty: true);
        AddAlbumGroup(roots, "Par appareil", albums.Where(album => AlbumGroup(album) == "camera").OrderBy(album => album.Name, StringComparer.OrdinalIgnoreCase));

        var folders = new FolderItem { Name = "Dossiers", Expand = true, IsGroup = true };
        var map = nodes.ToDictionary(
            node => node.Id,
            node => new FolderItem
            {
                Id = node.Id,
                Name = node.PhotoCount > 0 ? $"{node.Name} ({node.PhotoCount})" : node.Name,
                Path = node.Path
            });

        foreach (var node in nodes.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
        {
            var item = map[node.Id];
            if (node.ParentId is long parentId && map.TryGetValue(parentId, out var parent))
                parent.Children.Add(item);
            else
                folders.Children.Add(item);
        }

        if (folders.Children.Count > 0)
            roots.Add(folders);
        return roots;
    }

    private static void AddAlbumGroup(ObservableCollection<FolderItem> roots, string title, IEnumerable<AlbumSummary> albums, bool keepEmpty = false)
    {
        var items = albums.ToList();
        if (items.Count == 0 && !keepEmpty)
            return;

        var group = new FolderItem { Name = title, Expand = true, IsGroup = true };
        foreach (var album in items)
        {
            group.Children.Add(new FolderItem
            {
                AlbumId = album.Id,
                Name = $"{album.Name} ({album.PhotoCount})"
            });
        }

        roots.Add(group);
    }

    private static string AlbumGroup(AlbumSummary album)
    {
        var rule = album.RuleKey ?? "";
        if (rule.StartsWith("year:", StringComparison.OrdinalIgnoreCase))
            return "date";
        if (rule.StartsWith("camera:", StringComparison.OrdinalIgnoreCase))
            return "camera";
        if (rule.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
            return "folder";
        if (album.Kind == "smart" && album.Name.Length == 4 && album.Name.All(char.IsDigit))
            return "date";
        if (album.Kind == "smart" && album.Name.StartsWith("Dossier · ", StringComparison.Ordinal))
            return "folder";
        if (album.Kind == "smart")
            return "camera";
        return "manual";
    }

    private void ApplyProgress(IndexProgress progress)
    {
        var done = progress.Processed + progress.Skipped + progress.Failed;
        ProgressIndeterminate = !progress.IsCompleted && progress.Discovered == 0;
        ProgressValue = progress.Discovered == 0 ? 0 : Math.Min(100, done * 100d / progress.Discovered);
        var name = string.IsNullOrWhiteSpace(progress.CurrentPath) ? "" : Path.GetFileName(progress.CurrentPath);
        StatusText = $"{Stage(progress.Stage)}  {done:N0}/{progress.Discovered:N0}  {name}";
    }

    private static string Stage(string stage) => stage switch
    {
        "discover" => Strings.Get("StageDiscover"),
        "analyze" => Strings.Get("StageAnalyze"),
        "finalize" => Strings.Get("StageFinalize"),
        "done" => Strings.Get("StageDone"),
        _ => stage
    };

    private void OnUi(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasThreadAccess)
            action();
        else
            dispatcher.TryEnqueue(() => action());
    }
}
