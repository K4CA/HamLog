using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;
using Microsoft.Win32;

namespace HamLog.App.ViewModels;

public sealed class StationProfileRow
{
    public StationProfileRow(StationProfile profile, int qsoCount)
    {
        Profile = profile;
        QsoCount = qsoCount;
    }

    public StationProfile Profile { get; }

    public int QsoCount { get; }

    public string Callsign => Profile.Callsign;

    public string Name => Profile.Name;

    public bool IsDefault => Profile.IsDefault;

    public bool IsNotDefault => !Profile.IsDefault;

    public string TqslLocationText =>
        string.IsNullOrWhiteSpace(Profile.TqslStationLocation) ? "TQSL location not set" : $"TQSL: {Profile.TqslStationLocation}";

    public bool HasTqslLocation => !string.IsNullOrWhiteSpace(Profile.TqslStationLocation);

    public string DetailsText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Profile.GridSquare)) parts.Add($"Grid {Profile.GridSquare}");
            if (!string.IsNullOrWhiteSpace(Profile.OperatorCallsign) &&
                !Profile.OperatorCallsign.Equals(Profile.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add($"Op {Profile.OperatorCallsign}");
            }

            if (Profile.ActiveFromUtc.HasValue || Profile.ActiveToUtc.HasValue)
            {
                parts.Add(Profile.DateRangeSummary);
            }

            return parts.Count == 0 ? "No extra details" : string.Join(" · ", parts);
        }
    }

    public string QsoCountText => $"{QsoCount:N0} QSO{(QsoCount == 1 ? string.Empty : "s")}";

    public string? Notes => Profile.Notes;

    public bool HasNotes => !string.IsNullOrWhiteSpace(Profile.Notes);
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly LogbookDatabase _database;
    private readonly ILogbookRepository _repository;
    private readonly IStationProfileRepository _profiles;
    private readonly IAppLogger _logger;
    private readonly IDialogService _dialogs;
    private readonly AsyncRelayCommand _addProfileCommand;
    private readonly AsyncRelayCommand<StationProfileRow> _editProfileCommand;
    private readonly AsyncRelayCommand<StationProfileRow> _deleteProfileCommand;
    private readonly AsyncRelayCommand<StationProfileRow> _setDefaultProfileCommand;
    private readonly AsyncRelayCommand _createUnconfiguredProfileCommand;
    private readonly AsyncRelayCommand _backupCommand;
    private readonly AsyncRelayCommand _restoreCommand;
    private readonly AsyncRelayCommand _cleanDuplicatesCommand;
    private readonly RelayCommand _openFolderCommand;

    private string _databaseSizeText = "—";
    private string _qsoCountText = "—";
    private string _statusMessage = string.Empty;
    private ActivityLevel _statusLevel = ActivityLevel.Info;
    private string _unconfiguredNotice = string.Empty;
    private string? _firstUnconfiguredCallsign;
    private int _duplicatePairCount;
    private bool _cleaningDuplicates;
    private string _duplicateStatus = string.Empty;
    private ActivityLevel _duplicateStatusLevel = ActivityLevel.Info;

    public SettingsViewModel(
        AppSettings settings,
        LogbookDatabase database,
        ILogbookRepository repository,
        IStationProfileRepository profiles,
        IDialogService dialogs,
        IAppLogger? logger = null)
    {
        _settings = settings;
        _database = database;
        _repository = repository;
        _profiles = profiles;
        _dialogs = dialogs;
        _logger = logger ?? NullAppLogger.Instance;

        _addProfileCommand = new AsyncRelayCommand(AddProfileAsync);
        _editProfileCommand = new AsyncRelayCommand<StationProfileRow>(EditProfileAsync, row => row is not null);
        _deleteProfileCommand = new AsyncRelayCommand<StationProfileRow>(DeleteProfileAsync, row => row is not null);
        _setDefaultProfileCommand = new AsyncRelayCommand<StationProfileRow>(SetDefaultProfileAsync, row => row is { IsDefault: false });
        _createUnconfiguredProfileCommand = new AsyncRelayCommand(CreateFirstUnconfiguredProfileAsync, () => !string.IsNullOrWhiteSpace(_firstUnconfiguredCallsign));
        _backupCommand = new AsyncRelayCommand(BackupAsync);
        _restoreCommand = new AsyncRelayCommand(RestoreBackupAsync);
        _cleanDuplicatesCommand = new AsyncRelayCommand(
            CleanDuplicatesAsync,
            () => DuplicatePairCount > 0 && !_cleaningDuplicates);
        _openFolderCommand = new RelayCommand(OpenDataFolder);
    }

    public ObservableCollection<StationProfileRow> Profiles { get; } = [];

    public bool HasProfiles => Profiles.Count > 0;

    public bool HasNoProfiles => Profiles.Count == 0;

    public AsyncRelayCommand AddProfileCommand => _addProfileCommand;

    public AsyncRelayCommand<StationProfileRow> EditProfileCommand => _editProfileCommand;

    public AsyncRelayCommand<StationProfileRow> DeleteProfileCommand => _deleteProfileCommand;

    public AsyncRelayCommand<StationProfileRow> SetDefaultProfileCommand => _setDefaultProfileCommand;

    public AsyncRelayCommand CreateUnconfiguredProfileCommand => _createUnconfiguredProfileCommand;

    public AsyncRelayCommand BackupCommand => _backupCommand;

    public AsyncRelayCommand RestoreCommand => _restoreCommand;

    public AsyncRelayCommand CleanDuplicatesCommand => _cleanDuplicatesCommand;

    public RelayCommand OpenFolderCommand => _openFolderCommand;

    public string UnconfiguredNotice
    {
        get => _unconfiguredNotice;
        private set
        {
            if (!SetProperty(ref _unconfiguredNotice, value)) return;
            OnPropertyChanged(nameof(HasUnconfiguredNotice));
        }
    }

    public bool HasUnconfiguredNotice => !string.IsNullOrWhiteSpace(UnconfiguredNotice);

    public string CreateUnconfiguredButtonText =>
        string.IsNullOrWhiteSpace(_firstUnconfiguredCallsign)
            ? "Add profile"
            : $"Add profile for {_firstUnconfiguredCallsign}";

    public bool CanCreateUnconfiguredProfile => !string.IsNullOrWhiteSpace(_firstUnconfiguredCallsign);

    public string DatabasePath => _settings.DatabasePath;

    public bool LotwDebug
    {
        get => _settings.LotwDebug;
        set
        {
            if (_settings.LotwDebug == value) return;
            _settings.LotwDebug = value;
            OnPropertyChanged();
            _ = SaveLotwDebugAsync();
        }
    }

    public string LotwDebugFilePath => AppPaths.LotwDebugFilePath;

    private async Task SaveLotwDebugAsync()
    {
        try
        {
            await _settings.SaveLotwDebugAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not save the LOTW Debug setting: {ex.Message}");
            StatusMessage = $"Could not save the LOTW Debug setting: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    public string DatabaseSizeText
    {
        get => _databaseSizeText;
        private set => SetProperty(ref _databaseSizeText, value);
    }

    public string QsoCountText
    {
        get => _qsoCountText;
        private set => SetProperty(ref _qsoCountText, value);
    }

    public string VersionText => AppInfo.Version;

    public string RuntimeText => RuntimeInformation.FrameworkDescription;

    public string OsText => RuntimeInformation.OSDescription;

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

    public int DuplicatePairCount
    {
        get => _duplicatePairCount;
        private set
        {
            if (!SetProperty(ref _duplicatePairCount, value)) return;
            OnPropertyChanged(nameof(DuplicateSummary));
            OnPropertyChanged(nameof(HasDuplicatePairs));
            _cleanDuplicatesCommand.RaiseCanExecuteChanged();
        }
    }

    public bool HasDuplicatePairs => DuplicatePairCount > 0;

    public string DuplicateSummary => DuplicatePairCount == 0
        ? "No WSJT-X duplicate pairs found"
        : $"{DuplicatePairCount:N0} WSJT-X duplicate pair{(DuplicatePairCount == 1 ? string.Empty : "s")} found";

    public string DuplicateStatus
    {
        get => _duplicateStatus;
        private set
        {
            if (!SetProperty(ref _duplicateStatus, value)) return;
            OnPropertyChanged(nameof(HasDuplicateStatus));
        }
    }

    public bool HasDuplicateStatus => !string.IsNullOrWhiteSpace(DuplicateStatus);

    public ActivityLevel DuplicateStatusLevel
    {
        get => _duplicateStatusLevel;
        private set => SetProperty(ref _duplicateStatusLevel, value);
    }

    public event EventHandler? ProfilesChanged;

    public event EventHandler? DataChanged;

    public event EventHandler? DatabaseRestored;

    public async Task InitializeAsync()
    {
        await RefreshProfilesAsync().ConfigureAwait(true);
        await RefreshInfoAsync().ConfigureAwait(true);
        await RefreshDuplicateCountAsync().ConfigureAwait(true);
    }

    public async Task RefreshProfilesAsync()
    {
        try
        {
            var allProfiles = await _profiles.GetAllAsync().ConfigureAwait(true);
            var countsByCall = await _profiles.GetQsoCountsByCallsignAsync().ConfigureAwait(true);
            var countsByProfile = await _profiles.GetQsoCountsByProfileIdAsync().ConfigureAwait(true);

            var callCountsMultipleProfiles = allProfiles
                .GroupBy(p => p.Callsign, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            Profiles.Clear();
            foreach (var profile in allProfiles)
            {
                var qsoCount = callCountsMultipleProfiles.TryGetValue(profile.Callsign, out var shareCount) && shareCount > 1
                    ? countsByProfile.GetValueOrDefault(profile.Id)
                    : countsByCall.GetValueOrDefault(profile.Callsign);
                Profiles.Add(new StationProfileRow(profile, qsoCount));
            }

            OnPropertyChanged(nameof(HasProfiles));
            OnPropertyChanged(nameof(HasNoProfiles));

            var configuredCalls = new HashSet<string>(
                allProfiles.Select(p => p.Callsign),
                StringComparer.OrdinalIgnoreCase);

            var unconfigured = countsByCall
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !configuredCalls.Contains(kv.Key))
                .OrderByDescending(kv => kv.Value)
                .ToList();

            var unassignedCount = countsByCall.GetValueOrDefault(string.Empty);

            _firstUnconfiguredCallsign = unconfigured.FirstOrDefault().Key;
            var notices = new List<string>();
            if (unconfigured.Count > 0)
            {
                var summary = string.Join(", ", unconfigured.Take(5).Select(kv => $"{kv.Key} ({kv.Value:N0})"));
                notices.Add($"Logged QSOs found for unconfigured callsigns: {summary}. Add a station profile with its TQSL location to upload them to LoTW.");
            }

            if (unassignedCount > 0)
            {
                notices.Add($"{unassignedCount:N0} QSO{(unassignedCount == 1 ? " has" : "s have")} no station callsign set. Select them in the Logbook and click Assign station to tag them.");
            }

            UnconfiguredNotice = string.Join(" ", notices);
            OnPropertyChanged(nameof(CreateUnconfiguredButtonText));
            OnPropertyChanged(nameof(CanCreateUnconfiguredProfile));
            _createUnconfiguredProfileCommand.RaiseCanExecuteChanged();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not load station profiles: {ex.Message}");
        }
    }

    public async Task RefreshInfoAsync()
    {
        try
        {
            var count = await _repository.CountAsync().ConfigureAwait(true);
            QsoCountText = $"{count:N0}";
            DatabaseSizeText = FormatBytes(_database.GetFileSizeBytes());
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not read database information: {ex.Message}");
        }
    }

    public async Task RefreshDuplicateCountAsync()
    {
        try
        {
            DuplicatePairCount = await _repository.CountWsjtxDuplicatePairsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not count WSJT-X duplicate pairs: {ex.Message}");
            DuplicatePairCount = 0;
        }
    }

    private async Task AddProfileAsync()
    {
        var created = _dialogs.ShowStationProfileEditor(null);
        if (created is null) return;

        try
        {
            await _profiles.AddAsync(created).ConfigureAwait(true);
            await SyncDefaultSettingsAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            StatusMessage = $"Added station callsign {created.DisplayLabel}.";
            StatusLevel = ActivityLevel.Success;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not add station profile.", ex);
            StatusMessage = $"Could not add station callsign: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task CreateFirstUnconfiguredProfileAsync()
    {
        if (string.IsNullOrWhiteSpace(_firstUnconfiguredCallsign)) return;

        var template = new StationProfile
        {
            Callsign = _firstUnconfiguredCallsign,
            Name = _firstUnconfiguredCallsign,
            IsDefault = Profiles.Count == 0,
        };

        var created = _dialogs.ShowStationProfileEditor(template);
        if (created is null) return;

        created.Id = 0;
        try
        {
            await _profiles.AddAsync(created).ConfigureAwait(true);
            await SyncDefaultSettingsAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            StatusMessage = $"Added station callsign {created.DisplayLabel}.";
            StatusLevel = ActivityLevel.Success;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not add station profile.", ex);
            StatusMessage = $"Could not add station callsign: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task EditProfileAsync(StationProfileRow? row)
    {
        if (row is null) return;

        var edited = _dialogs.ShowStationProfileEditor(row.Profile);
        if (edited is null) return;

        try
        {
            await _profiles.UpdateAsync(edited).ConfigureAwait(true);
            await SyncDefaultSettingsAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            StatusMessage = $"Updated station callsign {edited.DisplayLabel}.";
            StatusLevel = ActivityLevel.Success;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not update station profile.", ex);
            StatusMessage = $"Could not update station callsign: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task DeleteProfileAsync(StationProfileRow? row)
    {
        if (row is null) return;

        if (!_dialogs.Confirm(
                "Delete station profile",
                $"Remove station profile '{row.Profile.DisplayLabel}'?\n\n" +
                "Logged QSOs will NOT be deleted—their My Callsign field stays intact.",
                "Remove profile"))
        {
            return;
        }

        try
        {
            await _profiles.DeleteAsync(row.Profile.Id).ConfigureAwait(true);
            await SyncDefaultSettingsAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            StatusMessage = $"Removed station profile {row.Profile.DisplayLabel}.";
            StatusLevel = ActivityLevel.Success;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not delete station profile.", ex);
            StatusMessage = $"Could not remove station profile: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task SetDefaultProfileAsync(StationProfileRow? row)
    {
        if (row is null || row.IsDefault) return;

        try
        {
            await _profiles.SetDefaultAsync(row.Profile.Id).ConfigureAwait(true);
            await SyncDefaultSettingsAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            StatusMessage = $"Active station switched to {row.Profile.DisplayLabel}.";
            StatusLevel = ActivityLevel.Success;
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not set active station profile.", ex);
            StatusMessage = $"Could not switch active station: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task SyncDefaultSettingsAsync()
    {
        var active = await _profiles.GetDefaultAsync().ConfigureAwait(true);
        _settings.ApplyActiveProfile(active);
        if (active is null)
        {
            _settings.StationCallsign = string.Empty;
            _settings.StationOperator = string.Empty;
            _settings.StationGrid = string.Empty;
            _settings.LotwCallsign = string.Empty;
            _settings.LotwStationLocation = string.Empty;
        }

        await _settings.SaveAsync().ConfigureAwait(true);
    }

    private async Task BackupAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Back up the HamLog database",
            Filter = "SQLite database (*.db)|*.db|All files (*.*)|*.*",
            DefaultExt = ".db",
            AddExtension = true,
            FileName = $"hamlog-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db",
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            _database.BackupTo(dialog.FileName);
            StatusMessage = $"Backup written to {dialog.FileName}.";
            StatusLevel = ActivityLevel.Success;
            await RefreshInfoAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("Database backup failed.", ex);
            StatusMessage = $"Backup failed: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task RestoreBackupAsync()
    {
        var backupDirectory = Path.Combine(AppPaths.DataDirectory, "backups");
        var initialDirectory = Directory.Exists(backupDirectory)
            ? backupDirectory
            : Path.GetDirectoryName(_database.DatabasePath);

        var dialog = new OpenFileDialog
        {
            Title = "Restore a HamLog database backup",
            Filter = "SQLite database (*.db)|*.db|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = initialDirectory,
        };

        if (dialog.ShowDialog() != true) return;

        var inspection = _database.InspectBackup(dialog.FileName);
        if (!inspection.IsValid)
        {
            StatusMessage = inspection.ErrorMessage ?? "The selected file is not a valid HamLog backup.";
            StatusLevel = ActivityLevel.Error;
            return;
        }

        var currentCount = 0;
        try
        {
            currentCount = await _repository.CountAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not count current QSOs before restore: {ex.Message}");
        }

        var backupSummary = $"{inspection.QsoCount:N0} QSO{(inspection.QsoCount == 1 ? string.Empty : "s")}";
        if (inspection.StationProfileCount > 0)
        {
            backupSummary += $", {inspection.StationProfileCount:N0} station profile{(inspection.StationProfileCount == 1 ? string.Empty : "s")}";
        }

        if (!_dialogs.Confirm(
                "Restore database backup",
                $"Replace the current logbook ({currentCount:N0} QSO{(currentCount == 1 ? string.Empty : "s")}) with " +
                $"'{Path.GetFileName(dialog.FileName)}' ({backupSummary})?\n\n" +
                "All current contacts, station profiles, and settings will be overwritten. " +
                "A safety backup of your current database will be written to the backups folder first.",
                "Restore and overwrite"))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(backupDirectory);
            var safetyBackupPath = Path.Combine(
                backupDirectory,
                $"hamlog-before-restore-{DateTime.Now:yyyyMMdd-HHmmss-fff}.db");

            await Task.Run(() => _database.RestoreFrom(dialog.FileName, safetyBackupPath)).ConfigureAwait(true);

            await _settings.ReloadAsync().ConfigureAwait(true);
            OnPropertyChanged(nameof(LotwDebug));
            var active = await _profiles.GetDefaultAsync().ConfigureAwait(true);
            _settings.ApplyActiveProfile(active);

            await RefreshProfilesAsync().ConfigureAwait(true);
            await RefreshInfoAsync().ConfigureAwait(true);
            await RefreshDuplicateCountAsync().ConfigureAwait(true);

            var restoredCount = await _repository.CountAsync().ConfigureAwait(true);
            _logger.Info($"Restored database from '{dialog.FileName}' ({restoredCount} QSOs). Safety backup: '{safetyBackupPath}'.");
            StatusMessage =
                $"Restored {restoredCount:N0} QSO{(restoredCount == 1 ? string.Empty : "s")} from {Path.GetFileName(dialog.FileName)}. " +
                $"Previous database saved to {safetyBackupPath}.";
            StatusLevel = ActivityLevel.Success;

            DatabaseRestored?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error($"Database restore failed from '{dialog.FileName}'.", ex);
            StatusMessage = $"Restore failed: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private async Task CleanDuplicatesAsync()
    {
        if (DuplicatePairCount == 0) return;

        var pairLabel = DuplicatePairCount == 1 ? "pair" : "pairs";
        if (!_dialogs.Confirm(
                "Remove WSJT-X duplicates",
                $"Merge and remove {DuplicatePairCount:N0} duplicate WSJT-X {pairLabel}?\n\n" +
                "A database backup is written first. Only QSO_LOGGED/LOGGED_ADIF duplicates are touched; " +
                "imported ADIF history is left alone.",
                "Remove duplicates"))
        {
            return;
        }

        _cleaningDuplicates = true;
        _cleanDuplicatesCommand.RaiseCanExecuteChanged();
        DuplicateStatus = string.Empty;

        try
        {
            var backupDirectory = Path.Combine(AppPaths.DataDirectory, "backups");
            Directory.CreateDirectory(backupDirectory);
            var backupPath = Path.Combine(
                backupDirectory,
                $"hamlog-before-duplicate-cleanup-{DateTime.Now:yyyyMMdd-HHmmss-fff}.db");

            _database.BackupTo(backupPath);
            var result = await _repository.RemoveWsjtxDuplicatePairsAsync().ConfigureAwait(true);

            var message = $"Removed {result.ContactsDeleted:N0} duplicate contact{(result.ContactsDeleted == 1 ? string.Empty : "s")} " +
                          $"from {result.PairsCleaned:N0} {pairLabel}.";
            if (result.Warnings.Count > 0)
            {
                message += $" {result.Warnings.Count} warning{(result.Warnings.Count == 1 ? string.Empty : "s")}.";
                foreach (var warning in result.Warnings) _logger.Warn(warning);
            }

            DuplicateStatus = $"{message} Backup: {backupPath}";
            DuplicateStatusLevel = result.Warnings.Count > 0 ? ActivityLevel.Warning : ActivityLevel.Success;
            StatusMessage = $"{message} Backup saved.";
            StatusLevel = DuplicateStatusLevel;

            await RefreshInfoAsync().ConfigureAwait(true);
            await RefreshProfilesAsync().ConfigureAwait(true);
            await RefreshDuplicateCountAsync().ConfigureAwait(true);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("WSJT-X duplicate cleanup failed.", ex);
            DuplicateStatus = $"Duplicate cleanup failed: {ex.Message}";
            DuplicateStatusLevel = ActivityLevel.Error;
            StatusMessage = DuplicateStatus;
            StatusLevel = ActivityLevel.Error;
        }
        finally
        {
            _cleaningDuplicates = false;
            _cleanDuplicatesCommand.RaiseCanExecuteChanged();
        }
    }

    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{Path.GetDirectoryName(_database.DatabasePath)}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not open the data folder: {ex.Message}");
            StatusMessage = $"Could not open the folder: {ex.Message}";
            StatusLevel = ActivityLevel.Error;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
