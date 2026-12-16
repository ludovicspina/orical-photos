using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;

namespace OricalPhotos.Infrastructure.Watching;

internal sealed class LibraryWatcher : ILibraryWatcher
{
    private readonly object _gate = new();
    private readonly HashSet<string> _upserts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deletes = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounce;
    private int _paused;

    public event EventHandler<LibraryChange>? Changed;

    public void Start(string rootPath)
    {
        Stop();
        if (!Directory.Exists(rootPath))
            return;

        var watcher = new FileSystemWatcher(rootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            InternalBufferSize = 64 * 1024,
            EnableRaisingEvents = true
        };
        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Deleted += OnDeleted;
        watcher.Renamed += OnRenamed;
        watcher.Error += (_, _) => { };
        _watcher = watcher;
    }

    public void Stop()
    {
        if (_watcher is null)
            return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _watcher = null;
        _debounce?.Cancel();
        lock (_gate)
        {
            _upserts.Clear();
            _deletes.Clear();
        }
    }

    public void Pause() => Interlocked.Increment(ref _paused);

    public void Resume()
    {
        lock (_gate)
        {
            _upserts.Clear();
            _deletes.Clear();
        }

        Interlocked.Decrement(ref _paused);
    }

    public void Dispose() => Stop();

    private void OnChanged(object sender, FileSystemEventArgs args) => Queue(args.FullPath, deleted: false);

    private void OnDeleted(object sender, FileSystemEventArgs args) => Queue(args.FullPath, deleted: true);

    private void OnRenamed(object sender, RenamedEventArgs args)
    {
        Queue(args.OldFullPath, deleted: true);
        Queue(args.FullPath, deleted: false);
    }

    private void Queue(string path, bool deleted)
    {
        if (Volatile.Read(ref _paused) > 0 || !PhotoFormats.IsSupported(path))
            return;

        lock (_gate)
        {
            if (deleted)
            {
                _upserts.Remove(path);
                _deletes.Add(path);
            }
            else
            {
                _deletes.Remove(path);
                _upserts.Add(path);
            }
        }

        _debounce?.Cancel();
        var cts = new CancellationTokenSource();
        _debounce = cts;
        _ = PublishAsync(cts);
    }

    private async Task PublishAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(1200, cts.Token).ConfigureAwait(false);
            List<string> upserts;
            List<string> deletes;
            lock (_gate)
            {
                upserts = _upserts.ToList();
                deletes = _deletes.ToList();
                _upserts.Clear();
                _deletes.Clear();
            }

            if (upserts.Count == 0 && deletes.Count == 0)
                return;
            if (Volatile.Read(ref _paused) > 0)
                return;
            Changed?.Invoke(this, new LibraryChange(upserts, deletes));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
