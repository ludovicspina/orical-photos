using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Data;
using Windows.Foundation;

namespace OricalPhotos.App.ViewModels;

public sealed partial class PhotoTile : ObservableObject
{
    public required long Id { get; init; }
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required string Subtitle { get; init; }
    public string? ThumbnailPath { get; init; }
    public bool HasThumbnail { get; init; }
    public int Rating { get; set; }
    public int Flag { get; set; }

    [ObservableProperty] private string _mark = "";

    public void RefreshMark() => Mark = FormatMark(Rating, Flag);

    public static string FormatMark(int rating, int flag)
    {
        var stars = rating <= 0 ? "" : new string('★', Math.Clamp(rating, 0, 5));
        var mark = flag switch { 1 => "✓", -1 => "✕", _ => "" };
        return string.Join(" ", new[] { stars, mark }.Where(static part => part.Length > 0));
    }
}

/// <summary>
/// Liste paginée. La grille WinUI ne réalise que les conteneurs visibles,
/// et cette collection ne charge le lot suivant qu'en approchant du bord.
/// </summary>
public sealed class PhotoCollection : ObservableCollection<PhotoTile>, ISupportIncrementalLoading
{
    private readonly DispatcherQueue _dispatcher;
    private readonly int _pageSize;
    private readonly Func<int, int, CancellationToken, Task<IReadOnlyList<PhotoTile>>> _fetch;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _loaded;
    private bool _hasMore = true;

    public PhotoCollection(
        DispatcherQueue dispatcher,
        int pageSize,
        Func<int, int, CancellationToken, Task<IReadOnlyList<PhotoTile>>> fetch)
    {
        _dispatcher = dispatcher;
        _pageSize = pageSize;
        _fetch = fetch;
    }

    public bool HasMoreItems => _hasMore;

    public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        => LoadMoreAsync(count).AsAsyncOperation();

    public Task LoadFirstPageAsync() => LoadMoreAsync((uint)_pageSize);

    private async Task<LoadMoreItemsResult> LoadMoreAsync(uint count)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_hasMore)
                return new LoadMoreItemsResult { Count = 0 };

            var take = (int)Math.Max(count, (uint)_pageSize);
            var items = await _fetch(_loaded, take, CancellationToken.None).ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                foreach (var item in items)
                    Add(item);
            }).ConfigureAwait(false);

            _loaded += items.Count;
            _hasMore = items.Count >= take;
            return new LoadMoreItemsResult { Count = (uint)items.Count };
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_dispatcher.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var source = new TaskCompletionSource();
        if (!_dispatcher.TryEnqueue(() =>
            {
                try
                {
                    action();
                    source.SetResult();
                }
                catch (Exception exception)
                {
                    source.SetException(exception);
                }
            }))
        {
            source.SetException(new InvalidOperationException("Le thread d'interface n'est plus disponible."));
        }

        return source.Task;
    }
}
