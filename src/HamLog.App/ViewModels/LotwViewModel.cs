using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Lotw;
using HamLog.Core.Models;
using Microsoft.Win32;

namespace HamLog.App.ViewModels;

public sealed record LotwUploadTargetOption(string Label, StationProfile? Profile);

public sealed record LotwDownloadCallOption(string Label, string? Callsign);

public sealed record LotwDownloadScopeOption(string Label, bool ConfirmedOnly);

public sealed class LotwViewModel : ObservableObject
{
    private const int CustomPeriodDays = -1;

    private readonly ILogbookRepository _repository;
    private readonly IStationProfileRepository _profiles;
    private readonly LotwService _lotw;
    private readonly AppSettings _settings;
    private readonly IAppLogger _logger;
    private CancellationTokenSource? _transfer;
    private readonly AsyncRelayCommand _saveCommand;
    private readonly AsyncRelayCommand _uploadCommand;
    private readonly AsyncRelayCommand _downloadCommand;
    private readonly RelayCommand _browseTqslCommand;
    private readonly RelayCommand _openLotwCommand;
    private readonly RelayCommand _manageProfilesCommand;
    private readonly RelayCommand _clearActivityCommand;

    private IReadOnlyList<StationProfile> _configuredProfiles = [];
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string _tqslPath = string.Empty;
    private bool _rememberPassword = true;
    private bool _importUnmatched;
    private bool _resubmitAlreadySent;
    private bool _busy;
    private string _busyText = string.Empty;
    private int _pendingUploadCount;
    private string _uploadStatus = string.Empty;
    private ActivityLevel _uploadStatusLevel = ActivityLevel.Info;
    private string _downloadStatus = string.Empty;
    private ActivityLevel _downloadStatusLevel = ActivityLevel.Info;
    private string _tqslStatus = string.Empty;
    private ActivityLevel _tqslStatusLevel = ActivityLevel.Info;
    private string _profilesSummary = string.Empty;
    private ActivityLevel _profilesSummaryLevel = ActivityLevel.Info;
    private LotwUploadTargetOption? _selectedUploadTarget;
    private LotwDownloadCallOption? _selectedDownloadCall;
    private LotwDownloadScopeOption _selectedDownloadScope;
    private PeriodOption _selectedUploadPeriod;
    private PeriodOption _selectedDownloadPeriod;
    private string _customFromText = string.Empty;
    private string _customToText = string.Empty;
    private string _statusMessage = string.Empty;
    private ActivityLevel _statusLevel = ActivityLevel.Info;

    public LotwViewModel(
        ILogbookRepository repository,
        IStationProfileRepository profiles,
        LotwService lotw,
        AppSettings settings,
        IAppLogger? logger = null)
    {
        _repository = repository;
        _profiles = profiles;
        _lotw = lotw;
        _settings = settings;
        _logger = logger ?? NullAppLogger.Instance;

        DownloadPeriods =
        [
            new PeriodOption("Last 7 days", 7),
            new PeriodOption("Last 30 days", 30),
            new PeriodOption("Last 90 days", 90),
            new PeriodOption("Last 12 months", 365),
            new PeriodOption("Everything", 36500),
        ];

        UploadPeriods =
        [
            .. DownloadPeriods,
            new PeriodOption("Custom date range", CustomPeriodDays),
        ];

        DownloadScopes =
        [
            new LotwDownloadScopeOption("Confirmations only (QSLs)", true),
            new LotwDownloadScopeOption("All accepted QSOs & QSLs", false),
        ];

        _selectedUploadPeriod = UploadPeriods[1];
        _selectedDownloadPeriod = DownloadPeriods[1];
        _selectedDownloadScope = DownloadScopes[0];
        _customFromText = DateTime.UtcNow.AddYears(-1).ToString("yyyy-MM-dd");
        _customToText = DateTime.UtcNow.ToString("yyyy-MM-dd");

        StopTransferCommand = new RelayCommand(StopTransfer, () => _transfer is { IsCancellationRequested: false });
        _saveCommand = new AsyncRelayCommand(SaveSettingsAsync, () => !Busy);
        _uploadCommand = new AsyncRelayCommand(UploadAsync, () => !Busy);
        _downloadCommand = new AsyncRelayCommand(DownloadAsync, () => !Busy);
        _browseTqslCommand = new RelayCommand(BrowseForTqsl);
        _openLotwCommand = new RelayCommand(OpenLotwWebsite);
        _manageProfilesCommand = new RelayCommand(() => ManageProfilesRequested?.Invoke(this, EventArgs.Empty));
        _clearActivityCommand = new RelayCommand(() =>
        {
            Activity.Clear();
            OnPropertyChanged(nameof(HasActivity));
        });
    }

    public ObservableCollection<ActivityLine> Activity { get; } = [];

    public ObservableCollection<LotwUploadTargetOption> UploadTargets { get; } = [];

    public ObservableCollection<LotwDownloadCallOption> DownloadCallOptions { get; } = [];

    public bool HasActivity => Activity.Count > 0;

    public IReadOnlyList<PeriodOption> UploadPeriods { get; }

    public IReadOnlyList<PeriodOption> DownloadPeriods { get; }

    public IReadOnlyList<LotwDownloadScopeOption> DownloadScopes { get; }

    public RelayCommand StopTransferCommand { get; }

    public AsyncRelayCommand SaveSettingsCommand => _saveCommand;

    public AsyncRelayCommand UploadCommand => _uploadCommand;

    public AsyncRelayCommand DownloadCommand => _downloadCommand;

    public RelayCommand BrowseTqslCommand => _browseTqslCommand;

    public RelayCommand OpenLotwCommand => _openLotwCommand;

    public RelayCommand ManageProfilesCommand => _manageProfilesCommand;

    public RelayCommand ClearActivityCommand => _clearActivityCommand;

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    public string TqslPath
    {
        get => _tqslPath;
        set
        {
            if (!SetProperty(ref _tqslPath, value)) return;
            UpdateTqslStatus();
        }
    }

    public bool RememberPassword
    {
        get => _rememberPassword;
        set => SetProperty(ref _rememberPassword, value);
    }

    public bool ImportUnmatched
    {
        get => _importUnmatched;
        set => SetProperty(ref _importUnmatched, value);
    }

    public bool ResubmitAlreadySent
    {
        get => _resubmitAlreadySent;
        set => SetProperty(ref _resubmitAlreadySent, value);
    }

    public LotwUploadTargetOption? SelectedUploadTarget
    {
        get => _selectedUploadTarget;
        set
        {
            if (!SetProperty(ref _selectedUploadTarget, value)) return;
            if (value?.Profile is { } profile)
            {
                if (profile.ActiveFromUtc.HasValue) CustomFromText = profile.ActiveFromUtc.Value.ToString("yyyy-MM-dd");
                if (profile.ActiveToUtc.HasValue) CustomToText = profile.ActiveToUtc.Value.ToString("yyyy-MM-dd");
            }

            _ = RefreshPendingAsync();
        }
    }

    public LotwDownloadCallOption? SelectedDownloadCall
    {
        get => _selectedDownloadCall;
        set => SetProperty(ref _selectedDownloadCall, value);
    }

    public LotwDownloadScopeOption SelectedDownloadScope
    {
        get => _selectedDownloadScope;
        set
        {
            if (value is null) return;
            SetProperty(ref _selectedDownloadScope, value);
        }
    }

    public PeriodOption SelectedUploadPeriod
    {
        get => _selectedUploadPeriod;
        set
        {
            if (value is null) return;
            if (!SetProperty(ref _selectedUploadPeriod, value)) return;
            if (value.Days > 0) _settings.LotwUploadPeriodDays = value.Days;
            OnPropertyChanged(nameof(IsCustomUploadPeriod));
        }
    }

    public bool IsCustomUploadPeriod => SelectedUploadPeriod.Days == CustomPeriodDays;

    public string CustomFromText
    {
        get => _customFromText;
        set => SetProperty(ref _customFromText, value);
    }

    public string CustomToText
    {
        get => _customToText;
        set => SetProperty(ref _customToText, value);
    }

    public PeriodOption SelectedDownloadPeriod
    {
        get => _selectedDownloadPeriod;
        set
        {
            if (value is null) return;
            if (!SetProperty(ref _selectedDownloadPeriod, value)) return;
            _settings.LotwDownloadPeriodDays = value.Days;
        }
    }

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            _saveCommand.RaiseCanExecuteChanged();
            _uploadCommand.RaiseCanExecuteChanged();
            _downloadCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !Busy;

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public int PendingUploadCount
    {
        get => _pendingUploadCount;
        private set
        {
            if (!SetProperty(ref _pendingUploadCount, value)) return;
            OnPropertyChanged(nameof(PendingText));
        }
    }

    public string PendingText => $"{PendingUploadCount:N0} QSO{(PendingUploadCount == 1 ? string.Empty : "s")} waiting for LoTW";

    public string LastUploadText => _settings.LastLotwUploadUtc.HasValue
        ? $"Last check-in: {_settings.LastLotwUploadUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
        : "Last check-in: never";

    public string LastDownloadText => _settings.LastLotwDownloadUtc.HasValue
        ? $"Last check-out: {_settings.LastLotwDownloadUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
        : "Last check-out: never";

    public string UploadStatus
    {
        get => _uploadStatus;
        private set
        {
            if (!SetProperty(ref _uploadStatus, value)) return;
            OnPropertyChanged(nameof(HasUploadStatus));
        }
    }

    public bool HasUploadStatus => !string.IsNullOrWhiteSpace(UploadStatus);

    public ActivityLevel UploadStatusLevel
    {
        get => _uploadStatusLevel;
        private set => SetProperty(ref _uploadStatusLevel, value);
    }

    public string DownloadStatus
    {
        get => _downloadStatus;
        private set
        {
            if (!SetProperty(ref _downloadStatus, value)) return;
            OnPropertyChanged(nameof(HasDownloadStatus));
        }
    }

    public bool HasDownloadStatus => !string.IsNullOrWhiteSpace(DownloadStatus);

    public ActivityLevel DownloadStatusLevel
    {
        get => _downloadStatusLevel;
        private set => SetProperty(ref _downloadStatusLevel, value);
    }

    public string TqslStatus
    {
        get => _tqslStatus;
        private set => SetProperty(ref _tqslStatus, value);
    }

    public ActivityLevel TqslStatusLevel
    {
        get => _tqslStatusLevel;
        private set => SetProperty(ref _tqslStatusLevel, value);
    }

    public string ProfilesSummary
    {
        get => _profilesSummary;
        private set => SetProperty(ref _profilesSummary, value);
    }

    public ActivityLevel ProfilesSummaryLevel
    {
        get => _profilesSummaryLevel;
        private set => SetProperty(ref _profilesSummaryLevel, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (!SetProperty(ref _statusMessage, value)) return;
            OnPropertyChanged(nameof(HasStatusMessage));
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public ActivityLevel StatusLevel
    {
        get => _statusLevel;
        private set => SetProperty(ref _statusLevel, value);
    }

    public event EventHandler? DataChanged;

    public event EventHandler? ManageProfilesRequested;

    public async Task InitializeAsync()
    {
        Username = _settings.LotwUsername;
        Password = _settings.LotwPassword;
        TqslPath = _settings.TqslPath;
        RememberPassword = _settings.RememberLotwPassword;
        ImportUnmatched = _settings.LotwImportUnmatched;

        SelectedUploadPeriod = FindUploadPeriod(_settings.LotwUploadPeriodDays);
        SelectedDownloadPeriod = FindDownloadPeriod(_settings.LotwDownloadPeriodDays);

        UpdateTqslStatus();
        await RefreshProfilesAsync().ConfigureAwait(true);
        await RefreshPendingAsync().ConfigureAwait(true);
        OnPropertyChanged(nameof(LastUploadText));
        OnPropertyChanged(nameof(LastDownloadText));
    }

    public async Task RefreshProfilesAsync()
    {
        try
        {
            _configuredProfiles = await _profiles.GetAllAsync().ConfigureAwait(true);
            var loggedCalls = await _repository.GetDistinctStationCallsignsAsync().ConfigureAwait(true);

            var prevUploadId = SelectedUploadTarget?.Profile?.Id;
            UploadTargets.Clear();
            UploadTargets.Add(new LotwUploadTargetOption("All configured callsigns (auto-split)", null));
            foreach (var profile in _configuredProfiles)
            {
                var locSuffix = string.IsNullOrWhiteSpace(profile.TqslStationLocation)
                    ? " — no TQSL location"
                    : $" · {profile.TqslStationLocation}";
                UploadTargets.Add(new LotwUploadTargetOption($"{profile.DisplayLabel}{locSuffix}", profile));
            }

            SelectedUploadTarget = prevUploadId.HasValue
                ? UploadTargets.FirstOrDefault(t => t.Profile?.Id == prevUploadId.Value) ?? UploadTargets[0]
                : UploadTargets[0];

            var prevDownloadCall = SelectedDownloadCall?.Callsign;
            DownloadCallOptions.Clear();
            DownloadCallOptions.Add(new LotwDownloadCallOption("All callsigns on account", null));
            var allCalls = _configuredProfiles
                .Select(p => p.Callsign)
                .Concat(loggedCalls)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase);

            foreach (var call in allCalls)
            {
                DownloadCallOptions.Add(new LotwDownloadCallOption(call, call));
            }

            SelectedDownloadCall = prevDownloadCall is not null
                ? DownloadCallOptions.FirstOrDefault(o => string.Equals(o.Callsign, prevDownloadCall, StringComparison.OrdinalIgnoreCase)) ?? DownloadCallOptions[0]
                : DownloadCallOptions[0];

            UpdateProfilesSummary();
            await RefreshPendingAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh LoTW station profiles: {ex.Message}");
        }
    }

    private void UpdateProfilesSummary()
    {
        if (_configuredProfiles.Count == 0)
        {
            ProfilesSummary = "No station callsigns configured yet. Add your current and previous callsigns in Settings before uploading.";
            ProfilesSummaryLevel = ActivityLevel.Warning;
            return;
        }

        var missingLoc = _configuredProfiles.Where(p => string.IsNullOrWhiteSpace(p.TqslStationLocation)).ToList();
        var listText = string.Join(
            "  ·  ",
            _configuredProfiles.Select(p =>
                string.IsNullOrWhiteSpace(p.TqslStationLocation)
                    ? $"{p.Callsign} (no TQSL location)"
                    : $"{p.Callsign} → {p.TqslStationLocation}"));

        if (missingLoc.Count > 0)
        {
            ProfilesSummary = $"Station callsigns: {listText}. Set a TQSL Station Location in Settings for every callsign you upload.";
            ProfilesSummaryLevel = ActivityLevel.Warning;
        }
        else
        {
            ProfilesSummary = $"Station callsigns ready ({_configuredProfiles.Count}): {listText}";
            ProfilesSummaryLevel = ActivityLevel.Success;
        }
    }

    private async Task SaveSettingsAsync()
    {
        if (await PersistSettingsAsync(announce: true).ConfigureAwait(true))
        {
            SetStatus("LoTW account settings saved.", ActivityLevel.Success);
        }
    }

    private void StopTransfer()
    {
        if (_transfer is not { IsCancellationRequested: false } transfer) return;
        BusyText = "Stopping transfer…";
        transfer.Cancel();
        StopTransferCommand.RaiseCanExecuteChanged();
    }

    private CancellationTokenSource BeginTransfer()
    {
        _transfer = new CancellationTokenSource();
        Busy = true;
        StopTransferCommand.RaiseCanExecuteChanged();
        return _transfer;
    }

    private void EndTransfer()
    {
        _transfer = null;
        StopTransferCommand.RaiseCanExecuteChanged();
    }

    private async Task UploadAsync()
    {
        if (Busy) return;

        var validation = ValidateCredentials();
        if (validation is not null)
        {
            SetUploadStatus(validation, ActivityLevel.Error);
            return;
        }

        if (!await PersistSettingsAsync(announce: false).ConfigureAwait(true)) return;

        var profiles = await _profiles.GetAllAsync().ConfigureAwait(true);
        _configuredProfiles = profiles;
        if (profiles.Count == 0)
        {
            SetUploadStatus("Configure at least one station callsign and TQSL station location in Settings first.", ActivityLevel.Error);
            return;
        }

        var now = DateTime.UtcNow;
        DateTime fromUtc;
        DateTime toUtc;
        if (IsCustomUploadPeriod)
        {
            if (!TryParseDate(CustomFromText, out var parsedFrom) || !TryParseDate(CustomToText, out var parsedTo))
            {
                SetUploadStatus("Enter valid custom From and To dates formatted as yyyy-MM-dd (UTC).", ActivityLevel.Error);
                return;
            }

            fromUtc = DateTime.SpecifyKind(parsedFrom.Date, DateTimeKind.Utc);
            toUtc = DateTime.SpecifyKind(parsedTo.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
        }
        else
        {
            fromUtc = now.AddDays(-SelectedUploadPeriod.Days);
            toUtc = now.AddDays(1);
        }

        var targetProfile = SelectedUploadTarget?.Profile;
        var activeProfile = targetProfile ?? profiles.FirstOrDefault(p => p.IsDefault) ?? profiles[0];

        // Another transfer may have started while settings and profiles were loading.
        if (Busy) return;
        using var transfer = BeginTransfer();
        BusyText = "Preparing the upload…";
        UploadStatus = string.Empty;

        try
        {
            var request = new LotwUploadRequest(
                new LotwCredentials(
                    Username.Trim(),
                    Password,
                    activeProfile.Callsign,
                    activeProfile.TqslStationLocation,
                    string.IsNullOrWhiteSpace(TqslPath) ? null : TqslPath.Trim()),
                fromUtc,
                toUtc,
                Profiles: profiles,
                TargetProfileId: targetProfile?.Id,
                ResubmitAlreadySent: ResubmitAlreadySent);

            var progress = new Progress<string>(text =>
            {
                if (_transfer == transfer && !transfer.IsCancellationRequested) BusyText = text;
            });
            var outcome = await _lotw.UploadAsync(request, progress, transfer.Token).ConfigureAwait(true);
            EndTransfer();

            if (outcome.Success)
            {
                var level = outcome.Warnings is { Count: > 0 } ? ActivityLevel.Warning : ActivityLevel.Success;
                SetUploadStatus(outcome.Message, level);
                AddActivity(outcome.Message, level);
                foreach (var batch in outcome.Batches ?? [])
                {
                    AddActivity(
                        $"{batch.Callsign} ({batch.StationLocation}): {batch.UploadedCount:N0}/{batch.CandidateCount:N0} uploaded.",
                        batch.Success ? ActivityLevel.Success : ActivityLevel.Error);
                }

                foreach (var warning in outcome.Warnings ?? []) AddActivity(warning, ActivityLevel.Warning);

                if (outcome.UploadedCount > 0)
                {
                    _settings.LastLotwUploadUtc = outcome.CompletedUtc ?? DateTime.UtcNow;
                    await _settings.SaveAsync().ConfigureAwait(true);
                    OnPropertyChanged(nameof(LastUploadText));
                }

                await RefreshPendingAsync().ConfigureAwait(true);
                DataChanged?.Invoke(this, EventArgs.Empty);
                SetStatus($"LoTW check-in complete · {outcome.UploadedCount:N0} uploaded.", level);
            }
            else
            {
                SetUploadStatus(outcome.Message, ActivityLevel.Error);
                AddActivity(outcome.Message, ActivityLevel.Error);
                foreach (var warning in outcome.Warnings ?? []) AddActivity(warning, ActivityLevel.Warning);
                if (!string.IsNullOrWhiteSpace(outcome.KeptFilesPath))
                {
                    AddActivity($"Unsigned/signed files kept at {outcome.KeptFilesPath}", ActivityLevel.Warning);
                }

                if (outcome.UploadedCount > 0)
                {
                    await RefreshPendingAsync().ConfigureAwait(true);
                    DataChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch (OperationCanceledException) when (transfer.IsCancellationRequested)
        {
            const string message = "Upload stopped. Check LoTW before retrying. A submitted file may still be processed.";
            SetUploadStatus(message, ActivityLevel.Warning);
            SetStatus(message, ActivityLevel.Warning);
            AddActivity(message, ActivityLevel.Warning);
            await RefreshPendingAsync().ConfigureAwait(true);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("LoTW upload failed.", ex);
            SetUploadStatus($"LoTW upload failed: {ex.Message}", ActivityLevel.Error);
            AddActivity($"Upload failed: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            if (_transfer != null) EndTransfer();
            Busy = false;
            BusyText = string.Empty;
        }
    }

    private async Task DownloadAsync()
    {
        if (Busy) return;

        var validation = ValidateCredentials();
        if (validation is not null)
        {
            SetDownloadStatus(validation, ActivityLevel.Error);
            return;
        }

        if (!await PersistSettingsAsync(announce: false).ConfigureAwait(true)) return;

        if (Busy) return;
        using var transfer = BeginTransfer();
        BusyText = "Requesting records from LoTW…";
        DownloadStatus = string.Empty;

        try
        {
            var now = DateTime.UtcNow;
            var profiles = await _profiles.GetAllAsync().ConfigureAwait(true);
            var reportPath = Path.Combine(
                AppPaths.LotwDirectory,
                $"lotw-report-{now.ToLocalTime():yyyyMMdd-HHmmss}.adi");

            var request = new LotwDownloadRequest(
                Username.Trim(),
                Password,
                now.AddDays(-SelectedDownloadPeriod.Days),
                ImportUnmatched,
                reportPath,
                OwnCallsign: SelectedDownloadCall?.Callsign,
                ConfirmedOnly: SelectedDownloadScope.ConfirmedOnly,
                Profiles: profiles);

            var progress = new Progress<string>(text =>
            {
                if (_transfer == transfer && !transfer.IsCancellationRequested) BusyText = text;
            });
            var outcome = await _lotw.DownloadAsync(request, progress, transfer.Token).ConfigureAwait(true);
            EndTransfer();

            if (outcome.Success)
            {
                var level = outcome.Unmatched > 0 ? ActivityLevel.Warning : ActivityLevel.Success;
                SetDownloadStatus(outcome.Message, level);
                AddActivity(outcome.Message, level);
                foreach (var warning in outcome.Warnings ?? []) AddActivity(warning, ActivityLevel.Warning);
                if (!string.IsNullOrWhiteSpace(outcome.SavedReportPath))
                {
                    AddActivity($"Report saved to {outcome.SavedReportPath}", ActivityLevel.Info);
                }

                _settings.LastLotwDownloadUtc = outcome.CompletedUtc ?? DateTime.UtcNow;
                await _settings.SaveAsync().ConfigureAwait(true);
                OnPropertyChanged(nameof(LastDownloadText));

                await RefreshProfilesAsync().ConfigureAwait(true);
                DataChanged?.Invoke(this, EventArgs.Empty);
                SetStatus(
                    $"LoTW check-out complete · {outcome.Matched:N0} matched · {outcome.Imported:N0} imported.",
                    ActivityLevel.Success);
            }
            else
            {
                SetDownloadStatus(outcome.Message, ActivityLevel.Error);
                AddActivity(outcome.Message, ActivityLevel.Error);
            }
        }
        catch (OperationCanceledException) when (transfer.IsCancellationRequested)
        {
            const string message = "Download stopped. Changes already saved remain in the logbook.";
            SetDownloadStatus(message, ActivityLevel.Warning);
            SetStatus(message, ActivityLevel.Warning);
            AddActivity(message, ActivityLevel.Warning);
            await RefreshPendingAsync().ConfigureAwait(true);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("LoTW download failed.", ex);
            SetDownloadStatus($"LoTW download failed: {ex.Message}", ActivityLevel.Error);
            AddActivity($"Download failed: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            if (_transfer != null) EndTransfer();
            Busy = false;
            BusyText = string.Empty;
        }
    }

    public async Task RefreshPendingAsync()
    {
        try
        {
            var callFilter = SelectedUploadTarget?.Profile?.Callsign;
            PendingUploadCount = await _repository.CountPendingLotwAsync(callFilter).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not count pending LoTW contacts: {ex.Message}");
        }
    }

    private async Task<bool> PersistSettingsAsync(bool announce)
    {
        try
        {
            _settings.LotwUsername = Username;
            _settings.LotwPassword = Password;
            _settings.TqslPath = TqslPath;
            _settings.RememberLotwPassword = RememberPassword;
            _settings.LotwImportUnmatched = ImportUnmatched;
            if (SelectedUploadPeriod.Days > 0) _settings.LotwUploadPeriodDays = SelectedUploadPeriod.Days;
            _settings.LotwDownloadPeriodDays = SelectedDownloadPeriod.Days;
            await _settings.SaveAsync().ConfigureAwait(true);
            UpdateTqslStatus();

            if (announce) AddActivity("LoTW account settings saved.", ActivityLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Could not save the LoTW settings.", ex);
            SetStatus($"Could not save LoTW settings: {ex.Message}", ActivityLevel.Error);
            return false;
        }
    }

    private string? ValidateCredentials()
    {
        if (string.IsNullOrWhiteSpace(Username))
        {
            return "Enter your LoTW username (the login for lotw.arrl.org).";
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            return "Enter your LoTW password. It is not your TQSL certificate passphrase.";
        }

        return null;
    }

    private void BrowseForTqsl()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Locate tqsl.exe",
            Filter = "TQSL (tqsl.exe)|tqsl.exe|Executables (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            FileName = "tqsl.exe",
        };

        if (dialog.ShowDialog() != true) return;
        TqslPath = dialog.FileName;
    }

    private void UpdateTqslStatus()
    {
        var resolved = TqslSigner.ResolveTqslPath(TqslPath);
        if (resolved is null)
        {
            TqslStatus = "TQSL not found. Install TrustedQSL and point this field at tqsl.exe to sign uploads.";
            TqslStatusLevel = ActivityLevel.Warning;
        }
        else
        {
            TqslStatus = $"TQSL ready · {resolved}";
            TqslStatusLevel = ActivityLevel.Success;
        }
    }

    private void OpenLotwWebsite()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://lotw.arrl.org/") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open the LoTW website: {ex.Message}", ActivityLevel.Error);
        }
    }

    private void AddActivity(string message, ActivityLevel level)
    {
        Activity.Insert(0, new ActivityLine(DateTime.UtcNow, level, message));
        while (Activity.Count > 200) Activity.RemoveAt(Activity.Count - 1);
        OnPropertyChanged(nameof(HasActivity));
    }

    private void SetUploadStatus(string message, ActivityLevel level)
    {
        UploadStatusLevel = level;
        UploadStatus = message;
    }

    private void SetDownloadStatus(string message, ActivityLevel level)
    {
        DownloadStatusLevel = level;
        DownloadStatus = message;
    }

    private void SetStatus(string message, ActivityLevel level)
    {
        StatusLevel = level;
        StatusMessage = message;
    }

    private PeriodOption FindUploadPeriod(int days) =>
        UploadPeriods.FirstOrDefault(p => p.Days == days) ?? UploadPeriods[1];

    private PeriodOption FindDownloadPeriod(int days) =>
        DownloadPeriods.FirstOrDefault(p => p.Days == days) ?? DownloadPeriods[1];

    private static bool TryParseDate(string? value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        return DateTime.TryParseExact(
            value.Trim(),
            ["yyyy-MM-dd", "yyyy/MM/dd", "MM/dd/yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }
}
