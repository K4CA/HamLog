using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Lotw;
using HamLog.Core.Models;
using HamLog.Core.Wsjtx;

namespace HamLog.App.ViewModels;

public sealed record NavItem(string Title, string Glyph, object Page);

public sealed class MainViewModel : ObservableObject
{
    private readonly ILogbookRepository _repository;
    private readonly IStationProfileRepository _profiles;
    private readonly AppSettings _settings;
    private readonly IAppLogger _logger;
    private readonly RelayCommand _logQsoCommand;
    private readonly RelayCommand _openDataFolderCommand;

    private NavItem? _selectedNav;
    private object? _currentPage;
    private StationProfile? _activeStationProfile;
    private bool _suppressActiveSwitch;
    private string _statusText = "Ready.";
    private int _totalQsos;
    private int _confirmed;
    private int _pendingLotw;

    public MainViewModel(
        ILogbookRepository repository,
        IStationProfileRepository profiles,
        AppSettings settings,
        LogbookDatabase database,
        AdifImportService importer,
        LotwService lotw,
        WsjtxIngestService wsjtx,
        IDialogService dialogs,
        IAppLogger? logger = null)
    {
        _repository = repository;
        _profiles = profiles;
        _settings = settings;
        _logger = logger ?? NullAppLogger.Instance;

        Logbook = new LogbookViewModel(repository, profiles, importer, dialogs, settings, () => settings.ToQsoDefaults(), logger);
        Lotw = new LotwViewModel(repository, profiles, lotw, settings, logger);
        Wsjtx = new WsjtxViewModel(wsjtx, settings, logger);
        SettingsPage = new SettingsViewModel(settings, database, repository, profiles, dialogs, logger);

        NavItems =
        [
            new NavItem("Logbook", "\uE8F1", Logbook),
            new NavItem("LoTW", "\uE73E", Lotw),
            new NavItem("WSJT-X", "\uE896", Wsjtx),
            new NavItem("Settings", "\uE713", SettingsPage),
        ];

        _selectedNav = NavItems[0];
        _currentPage = _selectedNav.Page;

        _logQsoCommand = new RelayCommand(
            () => Logbook.AddQsoCommand.Execute(null),
            () => !Logbook.IsBusy);

        _openDataFolderCommand = new RelayCommand(OpenDataFolder);

        Logbook.DataChanged += OnLogbookDataChanged;
        Logbook.PropertyChanged += OnLogbookPropertyChanged;
        Lotw.DataChanged += OnLotwDataChanged;
        Lotw.ManageProfilesRequested += OnManageProfilesRequested;
        Wsjtx.PropertyChanged += OnWsjtxPropertyChanged;
        Wsjtx.QsoLogged += OnWsjtxQsoLogged;
        SettingsPage.ProfilesChanged += OnProfilesChanged;
        SettingsPage.DataChanged += OnSettingsDataChanged;
        SettingsPage.DatabaseRestored += OnDatabaseRestored;
    }

    public LogbookViewModel Logbook { get; }

    public LotwViewModel Lotw { get; }

    public WsjtxViewModel Wsjtx { get; }

    public SettingsViewModel SettingsPage { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    public ObservableCollection<StationProfile> StationProfiles { get; } = [];

    public bool HasMultipleStationProfiles => StationProfiles.Count > 1;

    public StationProfile? ActiveStationProfile
    {
        get => _activeStationProfile;
        set
        {
            if (!SetProperty(ref _activeStationProfile, value)) return;
            if (!_suppressActiveSwitch && value is not null)
            {
                _ = SwitchActiveProfileAsync(value);
            }
        }
    }

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!SetProperty(ref _selectedNav, value)) return;
            CurrentPage = value?.Page;
        }
    }

    public object? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public RelayCommand LogQsoCommand => _logQsoCommand;

    public RelayCommand OpenDataFolderCommand => _openDataFolderCommand;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsUdpListening => Wsjtx.IsListening;

    public string UdpStatusText => Wsjtx.IsListening
        ? $"WSJT-X UDP {Wsjtx.Port} · listening"
        : "WSJT-X UDP · stopped";

    public string StationCallsignText =>
        string.IsNullOrWhiteSpace(_settings.StationCallsign) ? "No callsign set" : _settings.StationCallsign;

    public string StationGridText =>
        string.IsNullOrWhiteSpace(_settings.StationGrid) ? "Grid not set" : _settings.StationGrid;

    public string StationOperatorText =>
        string.IsNullOrWhiteSpace(_settings.StationOperator)
            ? string.Empty
            : $"Operator {_settings.StationOperator}";

    public string StatsText => $"{_totalQsos:N0} QSOs · {_confirmed:N0} confirmed";

    public string PendingLotwText => $"{_pendingLotw:N0} pending LoTW";

    public string LastSyncText
    {
        get
        {
            var dates = new[] { _settings.LastLotwUploadUtc, _settings.LastLotwDownloadUtc }
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .ToArray();

            return dates.Length == 0
                ? "LoTW not synced yet"
                : $"LoTW synced {dates.Max().ToLocalTime():MMM d HH:mm}";
        }
    }

    public string AppVersionText => $"v{AppInfo.Version}";

    public async Task InitializeAsync()
    {
        await RefreshStationProfilesAsync().ConfigureAwait(true);

        try
        {
            await Logbook.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("Logbook initialization failed.", ex);
        }

        try
        {
            await Lotw.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("LoTW initialization failed.", ex);
        }

        try
        {
            await Wsjtx.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("WSJT-X initialization failed.", ex);
        }

        try
        {
            await SettingsPage.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("Settings initialization failed.", ex);
        }

        await RefreshSummaryAsync().ConfigureAwait(true);
        StatusText = "Ready.";

        if (_settings.WsjtxAutoStart)
        {
            await Wsjtx.AutoStartAsync().ConfigureAwait(true);
        }
    }

    public async Task RefreshStationProfilesAsync()
    {
        try
        {
            var profiles = await _profiles.GetAllAsync().ConfigureAwait(true);
            _suppressActiveSwitch = true;
            try
            {
                StationProfiles.Clear();
                foreach (var profile in profiles) StationProfiles.Add(profile);

                var active = profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault();
                ActiveStationProfile = active;
                _settings.ApplyActiveProfile(active);
            }
            finally
            {
                _suppressActiveSwitch = false;
            }

            OnPropertyChanged(nameof(HasMultipleStationProfiles));
            NotifyStationIdentityChanged();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not load station profiles: {ex.Message}");
        }
    }

    public async Task RefreshSummaryAsync()
    {
        try
        {
            var stats = await _repository.GetStatsAsync().ConfigureAwait(true);
            _totalQsos = stats.TotalQsos;
            _confirmed = stats.LotwConfirmed;
            _pendingLotw = stats.LotwPendingUpload;
            OnPropertyChanged(nameof(StatsText));
            OnPropertyChanged(nameof(PendingLotwText));
            OnPropertyChanged(nameof(LastSyncText));
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh summary counts: {ex.Message}");
        }

        try
        {
            await Lotw.RefreshPendingAsync().ConfigureAwait(true);
            await SettingsPage.RefreshInfoAsync().ConfigureAwait(true);
            await SettingsPage.RefreshProfilesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh secondary counters: {ex.Message}");
        }
    }

    private async Task SwitchActiveProfileAsync(StationProfile profile)
    {
        try
        {
            await _profiles.SetDefaultAsync(profile.Id).ConfigureAwait(true);
            _settings.ApplyActiveProfile(profile);
            await _settings.SaveAsync().ConfigureAwait(true);

            await RefreshStationProfilesAsync().ConfigureAwait(true);
            await SettingsPage.RefreshProfilesAsync().ConfigureAwait(true);
            await Lotw.RefreshProfilesAsync().ConfigureAwait(true);
            StatusText = $"Active station switched to {profile.DisplayLabel}.";
        }
        catch (Exception ex)
        {
            _logger.Error("Could not switch active station profile.", ex);
            StatusText = $"Could not switch station: {ex.Message}";
        }
    }

    private void NotifyStationIdentityChanged()
    {
        OnPropertyChanged(nameof(StationCallsignText));
        OnPropertyChanged(nameof(StationGridText));
        OnPropertyChanged(nameof(StationOperatorText));
    }

    private void UpdateSummaryFromLogbook()
    {
        _totalQsos = Logbook.TotalQsos;
        _confirmed = Logbook.Confirmed;
        _pendingLotw = Logbook.PendingUpload;
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(PendingLotwText));
    }

    private void OnLogbookDataChanged(object? sender, EventArgs e) => _ = HandleLogbookDataChangedAsync();

    private async Task HandleLogbookDataChangedAsync()
    {
        await RefreshSummaryAsync().ConfigureAwait(true);
        await Lotw.RefreshProfilesAsync().ConfigureAwait(true);
    }

    private void OnLogbookPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogbookViewModel.SummaryText))
        {
            OnPropertyChanged(nameof(LastSyncText));
        }
        else if (e.PropertyName == nameof(LogbookViewModel.IsBusy))
        {
            _logQsoCommand.RaiseCanExecuteChanged();
        }
    }

    private void OnLotwDataChanged(object? sender, EventArgs e) => _ = HandleLotwChangedAsync();

    private void OnManageProfilesRequested(object? sender, EventArgs e)
    {
        SelectedNav = NavItems[3]; // Settings
    }

    private async Task HandleLotwChangedAsync()
    {
        StatusText = "LoTW updated the logbook.";
        try
        {
            await Logbook.NotifyExternalChangeAsync().ConfigureAwait(true);
            await RefreshSummaryAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh after LoTW: {ex.Message}");
        }
    }

    private void OnWsjtxQsoLogged(object? sender, WsjtxLoggedQsoEventArgs args) => _ = HandleWsjtxQsoAsync(args);

    private async Task HandleWsjtxQsoAsync(WsjtxLoggedQsoEventArgs args)
    {
        var qso = args.Qso;
        StatusText = args.IsNew
            ? $"Logged {qso.Callsign} · {qso.Band} {qso.Mode} from WSJT-X."
            : $"Corrected the WSJT-X contact {qso.Callsign} · {qso.QsoDateUtc:HH:mm:ss} UTC.";

        try
        {
            await Logbook.NotifyExternalChangeAsync().ConfigureAwait(true);
            await RefreshSummaryAsync().ConfigureAwait(true);
            await Lotw.RefreshProfilesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh after a WSJT-X contact: {ex.Message}");
        }
    }

    private void OnWsjtxPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WsjtxViewModel.IsListening) or nameof(WsjtxViewModel.PortText))
        {
            OnPropertyChanged(nameof(IsUdpListening));
            OnPropertyChanged(nameof(UdpStatusText));
        }
    }

    private void OnProfilesChanged(object? sender, EventArgs e) => _ = HandleProfilesChangedAsync();

    private async Task HandleProfilesChangedAsync()
    {
        await RefreshStationProfilesAsync().ConfigureAwait(true);
        await Logbook.RefreshStationFiltersAsync().ConfigureAwait(true);
        await Lotw.RefreshProfilesAsync().ConfigureAwait(true);
        StatusText = "Station callsigns updated.";
    }

    private void OnSettingsDataChanged(object? sender, EventArgs e) =>
        _ = HandleSettingsDataChangedAsync();

    private void OnDatabaseRestored(object? sender, EventArgs e) =>
        _ = HandleDatabaseRestoredAsync();

    private async Task HandleDatabaseRestoredAsync()
    {
        try
        {
            await RefreshStationProfilesAsync().ConfigureAwait(true);
            await Logbook.NotifyExternalChangeAsync().ConfigureAwait(true);
            await Lotw.InitializeAsync().ConfigureAwait(true);
            await Wsjtx.InitializeAsync().ConfigureAwait(true);
            await RefreshSummaryAsync().ConfigureAwait(true);
            StatusText = "Database backup restored.";
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh all views after restoring database: {ex.Message}");
        }
    }

    private async Task HandleSettingsDataChangedAsync()
    {
        StatusText = "Logbook maintenance updated the contact count.";
        try
        {
            await Logbook.NotifyExternalChangeAsync().ConfigureAwait(true);
            await RefreshSummaryAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh after logbook maintenance: {ex.Message}");
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{AppPaths.DataDirectory}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not open the data folder: {ex.Message}");
        }
    }
}
