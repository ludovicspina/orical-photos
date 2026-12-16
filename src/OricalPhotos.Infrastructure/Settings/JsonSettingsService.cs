using System.Text.Json;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;

namespace OricalPhotos.Infrastructure.Settings;

internal sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly IAppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings? _cache;

    public JsonSettingsService(IAppPaths paths) => _paths = paths;

    public async Task<AppSettings> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache is not null)
                return _cache.Clone();

            if (!File.Exists(_paths.SettingsPath))
            {
                _cache = new AppSettings();
                return _cache.Clone();
            }

            await using var stream = File.OpenRead(_paths.SettingsPath);
            _cache = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                ?? new AppSettings();
            return _cache.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var copy = settings.Clone();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_paths.DataDirectory);
            var temporary = _paths.SettingsPath + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(copy, JsonOptions), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, _paths.SettingsPath, overwrite: true);
            _cache = copy.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }
}
