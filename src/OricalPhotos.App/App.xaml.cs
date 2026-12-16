using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using OricalPhotos.App.ViewModels;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Infrastructure.DependencyInjection;

namespace OricalPhotos.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;
    public static Window? MainWindow { get; private set; }
    public static CancellationTokenSource Shutdown { get; } = new();

    public App()
    {
        ApplyLanguage();
        UnhandledException += (_, args) => WriteCrash(args.Exception, args.Message);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var services = new ServiceCollection();
            services.AddOricalPhotos();
            services.AddSingleton<LibraryViewModel>();
            services.AddSingleton<BackupViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<BackgroundJobs>();
            Services = services.BuildServiceProvider();

            var window = new MainWindow();
            MainWindow = window;
            window.Closed += (_, _) => Shutdown.Cancel();
            Services.GetRequiredService<BackgroundJobs>().Start(Shutdown.Token);
            window.Activate();
        }
        catch (Exception exception)
        {
            WriteCrash(exception, exception.Message);
            throw;
        }
    }

    private static void WriteCrash(Exception? exception, string? message)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OricalPhotos");
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "startup-crash.txt"),
                (message ?? "") + Environment.NewLine + exception);
        }
        catch (Exception)
        {
        }
    }

    public static T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    private static void ApplyLanguage()
    {
        var language = "fr-FR";
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OricalPhotos",
                "settings.json");
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.TryGetProperty("Language", out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } stored)
                {
                    language = stored;
                }
            }
        }
        catch (Exception)
        {
            language = "fr-FR";
        }

        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
    }
}

public sealed class BackgroundJobs
{
    private readonly ISettingsService _settings;
    private readonly IBackupService _backup;
    private readonly ILogger<BackgroundJobs> _logger;

    public BackgroundJobs(ISettingsService settings, IBackupService backup, ILogger<BackgroundJobs> logger)
    {
        _settings = settings;
        _backup = backup;
        _logger = logger;
    }

    public void Start(CancellationToken cancellationToken) => _ = LoopAsync(cancellationToken);

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var settings = await _settings.GetAsync(cancellationToken);
                var destination = OricalPhotos.Infrastructure.Backup.BackupDisk.Locate(settings);
                if (settings.BackupIntervalHours <= 0
                    || destination is null
                    || string.IsNullOrWhiteSpace(settings.LibraryRoot))
                {
                    continue;
                }

                if (DateTime.TryParseExact(settings.LastBackupUtc, "yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var last)
                    && DateTime.UtcNow - DateTime.SpecifyKind(last, DateTimeKind.Utc) < TimeSpan.FromHours(settings.BackupIntervalHours))
                {
                    continue;
                }

                await _backup.RunAsync(settings.LibraryRoot, destination, progress: null, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Planificateur de sauvegarde");
        }
    }
}
