using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Plugins;
using OricalPhotos.Infrastructure.Backup;
using OricalPhotos.Infrastructure.Duplicates;
using OricalPhotos.Infrastructure.Files;
using OricalPhotos.Infrastructure.Imaging;
using OricalPhotos.Infrastructure.Indexing;
using OricalPhotos.Infrastructure.Metadata;
using OricalPhotos.Infrastructure.Persistence;
using OricalPhotos.Infrastructure.Search;
using OricalPhotos.Infrastructure.Settings;
using OricalPhotos.Infrastructure.Watching;
using Serilog;

namespace OricalPhotos.Infrastructure.DependencyInjection;

public static class OricalPhotosServiceCollectionExtensions
{
    /// <summary>
    /// Enregistre le socle : index SQLite, analyse, recherche, doublons et sauvegarde locale.
    /// <paramref name="dataRoot"/> permet aux tests d'isoler les fichiers.
    /// </summary>
    public static IServiceCollection AddOricalPhotos(this IServiceCollection services, string? dataRoot = null)
    {
        var paths = new AppPaths(dataRoot);
        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "orical-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddSerilog(logger, dispose: true);
        });

        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<IPhotoRepository, SqlitePhotoRepository>();
        services.AddSingleton<IMetadataReader, MetadataExtractorReader>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddSingleton<IContentHasher, Sha256ContentHasher>();
        services.AddSingleton<ISearchService, SearchService>();
        services.AddSingleton<IIndexingService, IndexingService>();
        services.AddSingleton<IDuplicateService, DuplicateService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<ISettingsService, JsonSettingsService>();
        services.AddSingleton<IPhotoFileService, PhotoFileService>();
        services.AddSingleton<ILibraryWatcher, LibraryWatcher>();
        services.AddSingleton<BasicAutoTagger>();
        services.AddSingleton<IAnalysisPlugin>(provider => provider.GetRequiredService<BasicAutoTagger>());
        services.AddSingleton<IPhotoPlugin>(provider => provider.GetRequiredService<BasicAutoTagger>());
        return services;
    }
}

internal sealed class AppPaths : IAppPaths
{
    public AppPaths(string? root = null)
    {
        DataDirectory = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OricalPhotos");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ThumbnailDirectory);
        Directory.CreateDirectory(RecycleDirectory);
        Directory.CreateDirectory(LogDirectory);
    }

    public string DataDirectory { get; }
    public string DatabasePath => Path.Combine(DataDirectory, "library.db");
    public string ThumbnailDirectory => Path.Combine(DataDirectory, "thumbs");
    public string RecycleDirectory => Path.Combine(DataDirectory, "recycle");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public string ThumbnailPathFor(string contentHash)
    {
        var prefix = contentHash.Length >= 2 ? contentHash[..2] : "00";
        var directory = Path.Combine(ThumbnailDirectory, prefix);
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, contentHash + ".jpg");
    }
}
