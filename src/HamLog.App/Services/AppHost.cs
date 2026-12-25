using HamLog.App.Infrastructure;
using HamLog.App.Services;
using HamLog.App.ViewModels;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Lotw;
using HamLog.Core.Models;
using HamLog.Core.Wsjtx;

namespace HamLog.App.Services;

public sealed class AppHostOptions
{
    public string? DatabasePath { get; init; }

    public bool DemoMode { get; init; }

    public bool AutoStartUdp { get; init; } = true;
}

/// <summary>Composition root for the application.</summary>
public sealed class AppHost : IAsyncDisposable
{
    private readonly HttpLotwClient _httpClient;

    private AppHost(
        FileLogger logger,
        LogbookDatabase database,
        LogbookRepository repository,
        StationProfileRepository profiles,
        SettingsRepository settingsStore,
        AppSettings settings,
        HttpLotwClient httpClient,
        WsjtxIngestService wsjtx,
        MainViewModel main)
    {
        Logger = logger;
        Database = database;
        Repository = repository;
        Profiles = profiles;
        SettingsStore = settingsStore;
        Settings = settings;
        _httpClient = httpClient;
        Wsjtx = wsjtx;
        Main = main;
    }

    public FileLogger Logger { get; }

    public LogbookDatabase Database { get; }

    public LogbookRepository Repository { get; }

    public StationProfileRepository Profiles { get; }

    public SettingsRepository SettingsStore { get; }

    public AppSettings Settings { get; }

    public WsjtxIngestService Wsjtx { get; }

    public MainViewModel Main { get; }

    public static async Task<AppHost> CreateAsync(AppHostOptions options)
    {
        var logger = new FileLogger();
        logger.Info($"HamLog starting · data directory {AppPaths.DataDirectory}");

        var databasePath = options.DatabasePath ??
                           (options.DemoMode ? AppPaths.DemoDatabasePath : AppPaths.DatabasePath);

        var database = new LogbookDatabase(databasePath);
        database.Initialize();
        if (!string.IsNullOrWhiteSpace(database.LastMigrationBackupPath))
        {
            logger.Info($"Pre-migration database backup written to {database.LastMigrationBackupPath}.");
        }

        var repository = new LogbookRepository(database);
        var profiles = new StationProfileRepository(database);
        var settingsStore = new SettingsRepository(database);
        var settings = await AppSettings.LoadAsync(
            settingsStore,
            new DpapiSecretProtector(),
            database.DatabasePath).ConfigureAwait(true);

        if (options.DemoMode)
        {
            var (seededProfiles, seededQsos) = await DemoData.SeedAsync(repository, profiles).ConfigureAwait(true);
            logger.Info(seededQsos > 0
                ? $"Seeded {seededProfiles} demo station profiles and {seededQsos} demo contacts."
                : "Demo database already contains contacts.");
        }

        var activeProfile = await profiles.GetDefaultAsync().ConfigureAwait(true);
        if (activeProfile is not null)
        {
            settings.ApplyActiveProfile(activeProfile);
        }

        if (!options.AutoStartUdp)
        {
            settings.WsjtxAutoStart = false;
        }

        var importer = new AdifImportService(repository, logger, profiles);
        var lotwDebugLog = new LotwDebugLog(AppPaths.LotwDebugFilePath, () => settings.LotwDebug, logger);
        var httpClient = new HttpLotwClient(debugLog: lotwDebugLog);
        var lotwService = new LotwService(
            repository,
            new TqslSigner(),
            httpClient,
            logger,
            () => settings.ToQsoDefaults());

        var wsjtx = new WsjtxIngestService(repository, logger, () => settings.ToQsoDefaults(), profiles: profiles);
        var dialogs = new DialogService(
            () => settings.ToQsoDefaults(),
            () => profiles.GetAllAsync().GetAwaiter().GetResult());

        var main = new MainViewModel(
            repository,
            profiles,
            settings,
            database,
            importer,
            lotwService,
            wsjtx,
            dialogs,
            logger);

        logger.Info($"Database ready at {databasePath}.");

        return new AppHost(
            logger,
            database,
            repository,
            profiles,
            settingsStore,
            settings,
            httpClient,
            wsjtx,
            main);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Wsjtx.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Error stopping the WSJT-X listener: {ex.Message}");
        }

        _httpClient.Dispose();
        Logger.Info("HamLog stopped.");
    }
}
