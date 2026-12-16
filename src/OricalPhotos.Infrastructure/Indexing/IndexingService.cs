using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Plugins;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.Storage;

namespace OricalPhotos.Infrastructure.Indexing;

/// <summary>
/// Pipeline borné : un producteur énumère les fichiers, N travailleurs calculent
/// hash / EXIF / vignette, un seul écrivain persiste par lots.
/// Les canaux limitent la mémoire quand le disque est plus lent que le scan.
/// </summary>
internal sealed class IndexingService : IIndexingService
{
    private readonly IPhotoRepository _repository;
    private readonly IMetadataReader _metadata;
    private readonly IThumbnailService _thumbnails;
    private readonly IContentHasher _hasher;
    private readonly ISettingsService _settings;
    private readonly IReadOnlyList<IAnalysisPlugin> _analyzers;
    private readonly IReadOnlyList<IEmbeddingProvider> _embeddings;
    private readonly ILogger<IndexingService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _running;

    public IndexingService(
        IPhotoRepository repository,
        IMetadataReader metadata,
        IThumbnailService thumbnails,
        IContentHasher hasher,
        ISettingsService settings,
        IEnumerable<IAnalysisPlugin> analyzers,
        IEnumerable<IEmbeddingProvider> embeddings,
        ILogger<IndexingService> logger)
    {
        _repository = repository;
        _metadata = metadata;
        _thumbnails = thumbnails;
        _hasher = hasher;
        _settings = settings;
        _analyzers = analyzers.ToList();
        _embeddings = embeddings.ToList();
        _logger = logger;
    }

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    public async Task IndexLibraryAsync(string rootPath, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        var root = SqlPaths.Normalize(rootPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Dossier introuvable : {root}");

        await _repository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Une indexation est déjà en cours.");

        Interlocked.Exchange(ref _running, 1);
        try
        {
            var generation = await _repository.BeginScanAsync(cancellationToken).ConfigureAwait(false);
            var signatures = await _repository.LoadSignaturesAsync(root, cancellationToken).ConfigureAwait(false);
            var options = await ReadOptionsAsync(cancellationToken).ConfigureAwait(false);
            var counters = new Counters();
            var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            await RunPipelineAsync(
                EnumerateLibrary(root, signatures, folders, generation, counters, progress, cancellationToken),
                options,
                root,
                generation,
                counters,
                progress,
                sweepStale: true,
                cancellationToken).ConfigureAwait(false);

            var removed = await _repository.SoftDeleteStaleAsync(root, generation, cancellationToken).ConfigureAwait(false);
            await _repository.UpdateFolderCountsAsync(cancellationToken).ConfigureAwait(false);
            await _repository.RebuildSmartAlbumsAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Indexation terminée. découverts={Discovered} analysés={Processed} inchangés={Skipped} échecs={Failed} absents={Removed}",
                counters.Discovered, counters.Processed, counters.Skipped, counters.Failed, removed);
            progress?.Report(new IndexProgress("done", counters.Discovered, counters.Processed, counters.Skipped, counters.Failed, null, true));
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            _gate.Release();
        }
    }

    public async Task IndexFilesAsync(IReadOnlyList<string> paths, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        if (paths.Count == 0)
            return;

        await _repository.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _running, 1);
        try
        {
            var generation = await _repository.GetScanGenerationAsync(cancellationToken).ConfigureAwait(false);
            var settings = await _settings.GetAsync(cancellationToken).ConfigureAwait(false);
            var root = string.IsNullOrWhiteSpace(settings.LibraryRoot) ? null : SqlPaths.Normalize(settings.LibraryRoot);
            var options = await ReadOptionsAsync(cancellationToken).ConfigureAwait(false);
            var counters = new Counters();
            var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var existing = root is null
                ? new Dictionary<string, PhotoSignature>(StringComparer.OrdinalIgnoreCase)
                : await _repository.LoadSignaturesAsync(root, cancellationToken).ConfigureAwait(false);

            await RunPipelineAsync(
                EnumeratePaths(paths, existing, folders, root, generation, counters, progress, cancellationToken),
                options,
                root,
                generation,
                counters,
                progress,
                sweepStale: false,
                cancellationToken).ConfigureAwait(false);

            await _repository.UpdateFolderCountsAsync(cancellationToken).ConfigureAwait(false);
            await _repository.RebuildSmartAlbumsAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(new IndexProgress("done", counters.Discovered, counters.Processed, counters.Skipped, counters.Failed, null, true));
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            _gate.Release();
        }
    }

    private async IAsyncEnumerable<PendingFile> EnumerateLibrary(
        string root,
        IReadOnlyDictionary<string, PhotoSignature> signatures,
        Dictionary<string, long> folders,
        long generation,
        Counters counters,
        IProgress<IndexProgress>? progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var unchanged = new List<string>(512);
        foreach (var file in EnumerateFiles(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pending = await ConsiderAsync(file, signatures, folders, root, generation, counters, unchanged, progress, cancellationToken)
                .ConfigureAwait(false);
            if (pending is not null)
                yield return pending.Value;
        }

        if (unchanged.Count > 0)
            await _repository.TouchUnchangedAsync(unchanged, generation, cancellationToken).ConfigureAwait(false);
    }

    private async IAsyncEnumerable<PendingFile> EnumeratePaths(
        IReadOnlyList<string> paths,
        IReadOnlyDictionary<string, PhotoSignature> signatures,
        Dictionary<string, long> folders,
        string? root,
        long generation,
        Counters counters,
        IProgress<IndexProgress>? progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var unchanged = new List<string>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(path) || !PhotoFormats.IsSupported(path))
                continue;
            var pending = await ConsiderAsync(SqlPaths.Normalize(path), signatures, folders, root, generation, counters, unchanged, progress, cancellationToken)
                .ConfigureAwait(false);
            if (pending is not null)
                yield return pending.Value;
        }

        if (unchanged.Count > 0)
            await _repository.TouchUnchangedAsync(unchanged, generation, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PendingFile?> ConsiderAsync(
        string file,
        IReadOnlyDictionary<string, PhotoSignature> signatures,
        Dictionary<string, long> folders,
        string? root,
        long generation,
        Counters counters,
        List<string> unchanged,
        IProgress<IndexProgress>? progress,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref counters.Discovered);
        var info = new FileInfo(file);
        var modified = Timestamps.FromFileTimeUtc(info.LastWriteTimeUtc);
        var thumbMissing = signatures.TryGetValue(file, out var signature)
            && !string.IsNullOrWhiteSpace(signature.ThumbnailPath)
            && !File.Exists(signature.ThumbnailPath);
        if (signature is not null
            && signature.Size == info.Length
            && signature.ModifiedUtc == modified
            && !thumbMissing)
        {
            unchanged.Add(file);
            Interlocked.Increment(ref counters.Skipped);
            if (unchanged.Count >= 400)
            {
                var batch = unchanged.ToArray();
                unchanged.Clear();
                await _repository.TouchUnchangedAsync(batch, generation, cancellationToken).ConfigureAwait(false);
            }

            Report(progress, counters, "discover", file, completed: false);
            return null;
        }

        var directory = info.DirectoryName ?? root ?? Path.GetDirectoryName(file)!;
        var folderId = await FolderHierarchy.EnsureAsync(_repository, directory, root, folders, cancellationToken).ConfigureAwait(false);
        Report(progress, counters, "discover", file, completed: false);
        return new PendingFile(file, info.Length, modified, folderId);
    }

    private async Task RunPipelineAsync(
        IAsyncEnumerable<PendingFile> files,
        IndexOptions options,
        string? libraryRoot,
        long generation,
        Counters counters,
        IProgress<IndexProgress>? progress,
        bool sweepStale,
        CancellationToken cancellationToken)
    {
        _ = libraryRoot;
        _ = sweepStale;
        var input = Channel.CreateBounded<PendingFile>(new BoundedChannelOptions(256)
        {
            SingleWriter = true,
            SingleReader = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        var output = Channel.CreateBounded<PhotoDraft>(new BoundedChannelOptions(256)
        {
            SingleWriter = false,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = linked.Token;
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var file in files.WithCancellation(token).ConfigureAwait(false))
                    await input.Writer.WriteAsync(file, token).ConfigureAwait(false);
                input.Writer.TryComplete();
            }
            catch (Exception exception)
            {
                input.Writer.TryComplete(exception);
                throw;
            }
        }, token);

        var workers = Enumerable.Range(0, options.Parallelism).Select(_ => Task.Run(async () =>
        {
            await foreach (var file in input.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                counters.Current = file.Path;
                try
                {
                    var draft = await AnalyzeAsync(file, options.ThumbnailSize, token).ConfigureAwait(false);
                    await output.Writer.WriteAsync(draft, token).ConfigureAwait(false);
                    Interlocked.Increment(ref counters.Processed);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    Interlocked.Increment(ref counters.Failed);
                    _logger.LogWarning(exception, "Fichier ignoré : {Path}", file.Path);
                }

                Report(progress, counters, "analyze", file.Path, completed: false);
            }
        }, token)).ToArray();

        var writer = Task.Run(async () =>
        {
            var batch = new List<PhotoDraft>(48);
            await foreach (var draft in output.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                batch.Add(draft);
                if (batch.Count >= 48)
                {
                    await _repository.UpsertPhotosAsync(batch, generation, token).ConfigureAwait(false);
                    batch.Clear();
                }
            }

            if (batch.Count > 0)
                await _repository.UpsertPhotosAsync(batch, generation, token).ConfigureAwait(false);
        }, token);

        try
        {
            await producer.ConfigureAwait(false);
            await Task.WhenAll(workers).ConfigureAwait(false);
            output.Writer.TryComplete();
            await writer.ConfigureAwait(false);
            progress?.Report(Snapshot(counters, "finalize", null, completed: false));
        }
        catch
        {
            await linked.CancelAsync().ConfigureAwait(false);
            input.Writer.TryComplete();
            output.Writer.TryComplete();
            throw;
        }
    }

    private async Task<PhotoDraft> AnalyzeAsync(PendingFile file, int thumbnailSize, CancellationToken cancellationToken)
    {
        var info = new FileInfo(file.Path);
        var exif = _metadata.Read(file.Path);
        var hash = await _hasher.HashAsync(file.Path, cancellationToken).ConfigureAwait(false);
        var thumb = await _thumbnails.CreateAsync(file.Path, hash, thumbnailSize, exif.Orientation, cancellationToken).ConfigureAwait(false);
        var (width, height) = DisplaySize(exif.Width ?? thumb.Width, exif.Height ?? thumb.Height, exif.Orientation);
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(exif.Error))
            errors.Add(exif.Error);

        var request = new AnalysisRequest(
            file.Path,
            info.Name,
            PhotoFormats.NormalizeExtension(info.Extension),
            file.Size,
            width,
            height,
            exif.TakenAt,
            exif.CameraMake,
            exif.CameraModel,
            exif.Lens,
            null,
            null,
            thumb.Path);

        var tags = new List<string>();
        foreach (var analyzer in _analyzers)
        {
            try
            {
                tags.AddRange(analyzer.Analyze(request));
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Plugin {Plugin} en échec sur {Path}", analyzer.Id, file.Path);
                errors.Add(analyzer.Id + ": " + exception.Message);
            }
        }

        string? embeddingProvider = null;
        float[]? embedding = null;
        foreach (var provider in _embeddings)
        {
            try
            {
                var vector = await provider.ComputeAsync(request, cancellationToken).ConfigureAwait(false);
                if (vector is { Length: > 0 })
                {
                    embeddingProvider = provider.Id;
                    embedding = vector;
                    break;
                }
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Embedding {Plugin} en échec sur {Path}", provider.Id, file.Path);
            }
        }

        return new PhotoDraft
        {
            FilePath = file.Path,
            FileName = info.Name,
            Extension = PhotoFormats.NormalizeExtension(info.Extension),
            FileSize = file.Size,
            ModifiedUtc = file.ModifiedUtc,
            FolderId = file.FolderId,
            ContentHash = hash,
            PerceptualHash = thumb.PerceptualHash is ulong value ? PerceptualHashMath.ToSigned(value) : null,
            Width = width,
            Height = height,
            TakenAt = exif.TakenAt,
            CameraMake = exif.CameraMake,
            CameraModel = exif.CameraModel,
            Lens = exif.Lens,
            FocalLength = exif.FocalLength,
            Aperture = exif.Aperture,
            ExposureTime = exif.ExposureTime,
            Iso = exif.Iso,
            Latitude = null,
            Longitude = null,
            Orientation = exif.Orientation,
            ThumbnailPath = thumb.Path,
            IndexError = errors.Count == 0 ? null : string.Join(" | ", errors),
            AutoTags = tags,
            EmbeddingProvider = embeddingProvider,
            Embedding = embedding
        };
    }

    private async Task<IndexOptions> ReadOptionsAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.GetAsync(cancellationToken).ConfigureAwait(false);
        var parallelism = settings.IndexParallelism <= 0
            ? Math.Min(4, Environment.ProcessorCount)
            : settings.IndexParallelism;
        return new IndexOptions(Math.Clamp(parallelism, 1, 16), Math.Clamp(settings.ThumbnailSize, 96, 512));
    }

    private static (int? Width, int? Height) DisplaySize(int? width, int? height, int? orientation)
    {
        if (width is null || height is null)
            return (width, height);
        return orientation is 5 or 6 or 7 or 8 ? (height, width) : (width, height);
    }

    private static void Report(IProgress<IndexProgress>? progress, Counters counters, string stage, string? path, bool completed)
    {
        var done = counters.Processed + counters.Skipped + counters.Failed;
        if (!completed && done % 25 != 0 && counters.Discovered % 50 != 0)
            return;
        progress?.Report(Snapshot(counters, stage, path, completed));
    }

    private static IndexProgress Snapshot(Counters counters, string stage, string? path, bool completed) => new(
        stage,
        counters.Discovered,
        counters.Processed,
        counters.Skipped,
        counters.Failed,
        path ?? counters.Current,
        completed);

    private IEnumerable<string> EnumerateFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            IEnumerable<string> children;
            IEnumerable<string> files;
            try
            {
                children = Directory.EnumerateDirectories(directory);
                files = Directory.EnumerateFiles(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Dossier inaccessible : {Directory}", directory);
                continue;
            }

            foreach (var child in children)
                pending.Push(child);

            foreach (var file in files)
            {
                if (PhotoFormats.IsSupported(file))
                    yield return Path.GetFullPath(file);
            }
        }
    }

    private sealed class Counters
    {
        public int Discovered;
        public int Processed;
        public int Skipped;
        public int Failed;
        public string? Current;
    }

    private readonly record struct IndexOptions(int Parallelism, int ThumbnailSize);

    private readonly record struct PendingFile(string Path, long Size, string ModifiedUtc, long FolderId);
}
