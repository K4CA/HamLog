using System.Globalization;
using System.IO;
using System.Windows.Threading;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;
using HamLog.Core.Util;
using Microsoft.Win32;

namespace HamLog.App.ViewModels;

public sealed class LogbookViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private int _displayLimit;
    public IReadOnlyList<int> DisplayLimits { get; } = [500, 1000, 2000, 5000, 10000, 25000, 50000, 0];

    public int DisplayLimit
    {
        get => _displayLimit;
        set
        {
            if (!DisplayLimits.Contains(value) || !SetProperty(ref _displayLimit, value)) return;
            ScheduleRefresh();
            _ = SaveDisplayLimitAsync(value);
        }
    }

    private async Task SaveDisplayLimitAsync(int limit)
    {
        try
        {
            await _settings.SaveLogDisplayLimitAsync(limit);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not save the log display limit.", ex);
            ShowNotice("Could not save the display limit for next time.", ActivityLevel.Error);
        }
    }

    private const string AllStationsLabel = "All stations";
    private const string UnassignedLabel = "Unassigned";

    private readonly ILogbookRepository _repository;
    private readonly IStationProfileRepository _profiles;
    private readonly AdifImportService _importer;
    private readonly IDialogService _dialogs;
    private readonly Func<QsoDefaults> _defaults;
    private readonly IAppLogger _logger;
    private readonly DispatcherTimer _debounce;
    private readonly AsyncRelayCommand _refreshCommand;
    private readonly AsyncRelayCommand _addCommand;
    private readonly AsyncRelayCommand _editCommand;
    private readonly AsyncRelayCommand _deleteCommand;
    private readonly AsyncRelayCommand _assignStationCommand;
    private readonly AsyncRelayCommand _markPendingLotwCommand;
    private readonly AsyncRelayCommand _importCommand;
    private readonly AsyncRelayCommand _exportCommand;
    private readonly RelayCommand _clearFiltersCommand;
    private readonly RelayCommand _dismissNoticeCommand;

    private QsoRow? _selectedRow;
    private List<QsoRow> _selectedRows = [];
    private string _searchText = string.Empty;
    private string _selectedStation = AllStationsLabel;
    private string _selectedBand = "All bands";
    private string _selectedMode = "All modes";
    private bool _confirmedOnly;
    private bool _isBusy;
    private bool _isInitialized;
    private bool _suppressDebounce = true;
    private string _notice = string.Empty;
    private ActivityLevel _noticeLevel = ActivityLevel.Info;
    private string _summaryText = "No contacts loaded.";
    private string _showingText = string.Empty;
    private int _totalQsos;
    private int _confirmed;
    private int _pendingUpload;
    private int _loadVersion;

    public LogbookViewModel(
        ILogbookRepository repository,
        IStationProfileRepository profiles,
        AdifImportService importer,
        IDialogService dialogs,
        AppSettings settings,
        Func<QsoDefaults> defaults,
        IAppLogger? logger = null)
    {
        _repository = repository;
        _profiles = profiles;
        _importer = importer;
        _dialogs = dialogs;
        _settings = settings;
        _displayLimit = DisplayLimits.Contains(settings.LogDisplayLimit) ? settings.LogDisplayLimit : 0;
        _defaults = defaults;
        _logger = logger ?? NullAppLogger.Instance;

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RefreshAsync();
        };

        _refreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        _addCommand = new AsyncRelayCommand(AddQsoAsync, () => !IsBusy);
        _editCommand = new AsyncRelayCommand(EditQsoAsync, () => !IsBusy && SelectedRow is not null && SelectedCount == 1);
        _deleteCommand = new AsyncRelayCommand(DeleteQsoAsync, () => !IsBusy && SelectedRow is not null && SelectedCount == 1);
        _assignStationCommand = new AsyncRelayCommand(AssignStationAsync, () => !IsBusy && SelectedCount > 0);
        _markPendingLotwCommand = new AsyncRelayCommand(MarkPendingLotwAsync, () => !IsBusy && SelectedCount > 0);
        _importCommand = new AsyncRelayCommand(ImportAsync, () => !IsBusy);
        _exportCommand = new AsyncRelayCommand(ExportAsync, () => !IsBusy);
        _clearFiltersCommand = new RelayCommand(ClearFilters, () => HasActiveFilters && !IsBusy);
        _dismissNoticeCommand = new RelayCommand(() => Notice = string.Empty);

        _stationFilters = [AllStationsLabel];
        Bands = ["All bands", .. BandPlanner.Bands];
        Modes = ["All modes", .. ModeUtil.CommonModes];
    }

    public IReadOnlyList<QsoRow> Rows { get; private set; } = [];

    private IReadOnlyList<string> _stationFilters;

    public IReadOnlyList<string> StationFilters
    {
        get => _stationFilters;
        private set => SetProperty(ref _stationFilters, value);
    }

    public IReadOnlyList<string> Bands { get; }

    public IReadOnlyList<string> Modes { get; }

    public AsyncRelayCommand RefreshCommand => _refreshCommand;

    public AsyncRelayCommand AddQsoCommand => _addCommand;

    public AsyncRelayCommand EditQsoCommand => _editCommand;

    public AsyncRelayCommand DeleteQsoCommand => _deleteCommand;

    public AsyncRelayCommand AssignStationCommand => _assignStationCommand;

    public AsyncRelayCommand MarkPendingLotwCommand => _markPendingLotwCommand;

    public AsyncRelayCommand ImportCommand => _importCommand;

    public AsyncRelayCommand ExportCommand => _exportCommand;

    public RelayCommand ClearFiltersCommand => _clearFiltersCommand;

    public RelayCommand DismissNoticeCommand => _dismissNoticeCommand;

    public QsoRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value)) return;
            if (_selectedRows.Count <= 1)
            {
                _selectedRows = value is null ? [] : [value];
                NotifySelectionChanged();
            }
        }
    }

    public int SelectedCount => _selectedRows.Count;

    public bool HasSelection => SelectedCount > 0;

    public string SelectionText =>
        SelectedCount == 1 ? "1 contact selected" : $"{SelectedCount:N0} contacts selected";

    public void UpdateSelection(IReadOnlyList<QsoRow> selectedRows)
    {
        _selectedRows = selectedRows.ToList();
        _selectedRow = _selectedRows.Count > 0 ? _selectedRows[0] : null;
        OnPropertyChanged(nameof(SelectedRow));
        NotifySelectionChanged();
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value)) return;
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyMessage));
            _clearFiltersCommand.RaiseCanExecuteChanged();
            ScheduleRefresh();
        }
    }

    public string SelectedStation
    {
        get => _selectedStation;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) value = AllStationsLabel;
            if (!SetProperty(ref _selectedStation, value)) return;
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyMessage));
            _clearFiltersCommand.RaiseCanExecuteChanged();
            ScheduleRefresh();
        }
    }

    public string SelectedBand
    {
        get => _selectedBand;
        set
        {
            if (!SetProperty(ref _selectedBand, value)) return;
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyMessage));
            _clearFiltersCommand.RaiseCanExecuteChanged();
            ScheduleRefresh();
        }
    }

    public string SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (!SetProperty(ref _selectedMode, value)) return;
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyMessage));
            _clearFiltersCommand.RaiseCanExecuteChanged();
            ScheduleRefresh();
        }
    }

    public bool ConfirmedOnly
    {
        get => _confirmedOnly;
        set
        {
            if (!SetProperty(ref _confirmedOnly, value)) return;
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyMessage));
            _clearFiltersCommand.RaiseCanExecuteChanged();
            ScheduleRefresh();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsEmpty));
            _refreshCommand.RaiseCanExecuteChanged();
            _addCommand.RaiseCanExecuteChanged();
            _editCommand.RaiseCanExecuteChanged();
            _deleteCommand.RaiseCanExecuteChanged();
            _assignStationCommand.RaiseCanExecuteChanged();
            _markPendingLotwCommand.RaiseCanExecuteChanged();
            _importCommand.RaiseCanExecuteChanged();
            _exportCommand.RaiseCanExecuteChanged();
            _clearFiltersCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsEmpty => !IsBusy && Rows.Count == 0;

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(SearchText) ||
        !string.Equals(SelectedStation, AllStationsLabel, StringComparison.Ordinal) ||
        !string.Equals(SelectedBand, "All bands", StringComparison.Ordinal) ||
        !string.Equals(SelectedMode, "All modes", StringComparison.Ordinal) ||
        ConfirmedOnly;

    public string EmptyTitle => HasActiveFilters ? "No contacts match these filters" : "Your logbook is empty";

    public string EmptyMessage => HasActiveFilters
        ? "Try clearing the filters, or search for a different callsign or place."
        : "Import an ADIF file, or log your first contact.";

    public string Notice
    {
        get => _notice;
        private set
        {
            if (!SetProperty(ref _notice, value)) return;
            OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(Notice);

    public ActivityLevel NoticeLevel
    {
        get => _noticeLevel;
        private set => SetProperty(ref _noticeLevel, value);
    }

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string ShowingText
    {
        get => _showingText;
        private set => SetProperty(ref _showingText, value);
    }

    public int TotalQsos
    {
        get => _totalQsos;
        private set => SetProperty(ref _totalQsos, value);
    }

    public int Confirmed
    {
        get => _confirmed;
        private set => SetProperty(ref _confirmed, value);
    }

    public int PendingUpload
    {
        get => _pendingUpload;
        private set => SetProperty(ref _pendingUpload, value);
    }

    public event EventHandler? DataChanged;

    public async Task InitializeAsync()
    {
        _isInitialized = true;
        await RefreshStationFiltersAsync().ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        _suppressDebounce = false;
    }

    public async Task RefreshStationFiltersAsync()
    {
        try
        {
            var profileCalls = (await _profiles.GetAllAsync().ConfigureAwait(true))
                .Select(p => p.Callsign)
                .Where(c => !string.IsNullOrWhiteSpace(c));
            var loggedCalls = await _repository.GetDistinctStationCallsignsAsync().ConfigureAwait(true);

            var ordered = profileCalls
                .Concat(loggedCalls)
                .Select(c => c.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var previous = SelectedStation;
            var desired = new List<string> { AllStationsLabel };
            desired.AddRange(ordered);
            desired.Add(UnassignedLabel);

            if (!StationFilters.SequenceEqual(desired, StringComparer.Ordinal))
            {
                _suppressDebounce = true;
                try
                {
                    var nextSelected = desired.Contains(previous, StringComparer.Ordinal) ? previous : AllStationsLabel;
                    StationFilters = desired;
                    _selectedStation = string.Empty;
                    OnPropertyChanged(nameof(SelectedStation));
                    _selectedStation = nextSelected;
                    OnPropertyChanged(nameof(SelectedStation));
                }
                finally
                {
                    _suppressDebounce = false;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not refresh station filters: {ex.Message}");
        }
    }

    public async Task RefreshAsync()
    {
        if (!_isInitialized) return;

        var version = Interlocked.Increment(ref _loadVersion);
        IsBusy = true;

        try
        {
            var query = BuildQuery();
            // SQLite reads can complete synchronously. Keep large logs off the UI thread.
            var rows = await Task.Run(async () =>
            {
                var qsos = await _repository.QueryAsync(query);
                return qsos.Select(qso => new QsoRow(qso)).ToArray();
            });
            var stats = await _repository.GetStatsAsync(query.StationCallsign).ConfigureAwait(true);

            if (version != _loadVersion) return;

            _selectedRows = [];
            SelectedRow = null;
            NotifySelectionChanged();
            Rows = rows;
            OnPropertyChanged(nameof(Rows));

            TotalQsos = stats.TotalQsos;
            Confirmed = stats.LotwConfirmed;
            PendingUpload = stats.LotwPendingUpload;
            var stationPrefix = SelectedStation == AllStationsLabel ? string.Empty : $"{SelectedStation} · ";
            SummaryText = $"{stationPrefix}{stats.TotalQsos:N0} QSOs · {stats.LotwConfirmed:N0} LoTW confirmed · {stats.LotwPendingUpload:N0} pending upload";
            ShowingText = Rows.Count == query.Limit
                ? $"Showing the newest {Rows.Count:N0}"
                : $"Showing {Rows.Count:N0} QSO{(Rows.Count == 1 ? string.Empty : "s")}";
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (Exception ex)
        {
            _logger.Error("Could not load the logbook.", ex);
            ShowNotice($"Could not load the logbook: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            if (version == _loadVersion) IsBusy = false;
        }
    }

    public async Task NotifyExternalChangeAsync()
    {
        if (!_isInitialized) return;
        await RefreshStationFiltersAsync().ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    private LogbookQuery BuildQuery()
    {
        string? stationFilter = SelectedStation switch
        {
            AllStationsLabel or "" or null => null,
            UnassignedLabel => LogbookQuery.UnassignedStation,
            var call => call,
        };

        return new LogbookQuery
        {
            SearchText = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            StationCallsign = stationFilter,
            Band = SelectedBand == "All bands" ? null : SelectedBand,
            Mode = SelectedMode == "All modes" ? null : SelectedMode,
            ConfirmedOnly = ConfirmedOnly,
            Limit = DisplayLimit == 0 ? null : DisplayLimit,
        };
    }

    private async Task AddQsoAsync()
    {
        var qso = _dialogs.ShowQsoEditor(null);
        if (qso is null) return;

        IsBusy = true;
        try
        {
            var id = await _repository.AddAsync(qso).ConfigureAwait(true);
            if (id == 0)
            {
                ShowNotice(
                    $"{qso.Callsign} at {qso.QsoDateUtc:yyyy-MM-dd HH:mm} UTC is already in the logbook.",
                    ActivityLevel.Warning);
                return;
            }

            ShowNotice($"Logged {qso.Callsign} · {qso.Band} · {qso.Mode}.", ActivityLevel.Success);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not save the QSO.", ex);
            ShowNotice($"Could not save the QSO: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshStationFiltersAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task EditQsoAsync()
    {
        if (SelectedRow is null) return;

        Qso? existing;
        try
        {
            existing = await _repository.GetAsync(SelectedRow.Qso.Id).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not load the selected QSO.", ex);
            ShowNotice($"Could not load the selected contact: {ex.Message}", ActivityLevel.Error);
            return;
        }

        if (existing is null)
        {
            ShowNotice("The selected contact no longer exists.", ActivityLevel.Warning);
            await RefreshAsync().ConfigureAwait(true);
            return;
        }

        var edited = _dialogs.ShowQsoEditor(existing);
        if (edited is null) return;

        IsBusy = true;
        try
        {
            await _repository.UpdateAsync(edited).ConfigureAwait(true);
            ShowNotice($"Updated {edited.Callsign}.", ActivityLevel.Success);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not update the QSO.", ex);
            ShowNotice($"Could not update the contact: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshStationFiltersAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task AssignStationAsync()
    {
        if (_selectedRows.Count == 0) return;

        var profiles = await _profiles.GetAllAsync().ConfigureAwait(true);
        if (profiles.Count == 0)
        {
            ShowNotice("Add at least one station callsign profile in Settings first.", ActivityLevel.Warning);
            return;
        }

        var choice = _dialogs.ShowAssignStationProfile(_selectedRows.Count, profiles);
        if (choice is null) return;

        var ids = _selectedRows.Select(r => r.Qso.Id).ToArray();
        IsBusy = true;
        try
        {
            var updated = await _repository.AssignStationProfileAsync(ids, choice.Profile, choice.ResetLotwSent).ConfigureAwait(true);
            var suffix = choice.ResetLotwSent ? " and marked pending for LoTW." : ".";
            ShowNotice(
                $"Assigned {updated:N0} contact{(updated == 1 ? string.Empty : "s")} to {choice.Profile.DisplayLabel}{suffix}",
                ActivityLevel.Success);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not assign station profile.", ex);
            ShowNotice($"Could not assign station profile: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshStationFiltersAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task MarkPendingLotwAsync()
    {
        if (_selectedRows.Count == 0) return;

        var ids = _selectedRows.Select(r => r.Qso.Id).ToArray();
        if (!_dialogs.Confirm(
                "Mark for LoTW upload",
                $"Mark {ids.Length:N0} selected contact{(ids.Length == 1 ? string.Empty : "s")} as pending LoTW upload?\n\n" +
                "They will be included the next time you sign and upload on the LoTW page.",
                "Mark pending"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var updated = await _repository.MarkLotwPendingAsync(ids).ConfigureAwait(true);
            ShowNotice(
                $"Marked {updated:N0} contact{(updated == 1 ? string.Empty : "s")} as pending LoTW upload.",
                ActivityLevel.Success);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not mark contacts pending for LoTW.", ex);
            ShowNotice($"Could not update LoTW status: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task DeleteQsoAsync()
    {
        var row = SelectedRow;
        if (row is null) return;

        if (!_dialogs.Confirm(
                "Delete contact",
                $"Delete {row.Callsign} — {row.DateText} {row.TimeText} UTC · {row.Band} {row.Mode}?\n\nThis cannot be undone.",
                "Delete contact"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _repository.DeleteAsync(row.Qso.Id).ConfigureAwait(true);
            ShowNotice($"Deleted {row.Callsign}.", ActivityLevel.Success);
            SelectedRow = null;
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("Could not delete the QSO.", ex);
            ShowNotice($"Could not delete the contact: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshStationFiltersAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import an ADIF log",
            Filter = "ADIF files (*.adi;*.adif)|*.adi;*.adif|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        if (dialog.ShowDialog() != true) return;

        IsBusy = true;
        ShowNotice($"Importing {Path.GetFileName(dialog.FileName)}…", ActivityLevel.Info);

        try
        {
            var result = await _importer
                .ImportFileAsync(dialog.FileName, _defaults(), skipDuplicates: true)
                .ConfigureAwait(true);

            var message = $"Imported {result.Imported:N0} of {result.TotalRecords:N0} records" +
                          $" · {result.Skipped:N0} duplicate{(result.Skipped == 1 ? string.Empty : "s")}" +
                          $" · {result.Invalid:N0} invalid";

            if (result.Warnings.Count > 0)
            {
                message += Environment.NewLine + string.Join(Environment.NewLine, result.Warnings.Take(4).Select(w => "• " + w));
                if (result.Warnings.Count > 4) message += Environment.NewLine + $"…and {result.Warnings.Count - 4} more warning(s).";
            }

            ShowNotice(
                message,
                result.Invalid > 0 || result.Warnings.Count > 0 ? ActivityLevel.Warning : ActivityLevel.Success);
            DataChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error($"ADIF import failed for '{dialog.FileName}'.", ex);
            ShowNotice($"Import failed: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
            await RefreshStationFiltersAsync().ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    private async Task ExportAsync()
    {
        IsBusy = true;
        try
        {
            var qsos = await _repository.GetForExportAsync(BuildQuery()).ConfigureAwait(true);
            if (qsos.Count == 0)
            {
                ShowNotice("There are no contacts matching the current filters to export.", ActivityLevel.Warning);
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Export ADIF log",
                Filter = "ADIF files (*.adi)|*.adi|All files (*.*)|*.*",
                DefaultExt = ".adi",
                AddExtension = true,
                FileName = $"hamlog-{DateTime.UtcNow:yyyyMMdd}.adi",
            };

            if (dialog.ShowDialog() != true) return;

            await AdifImportService.ExportFileAsync(dialog.FileName, qsos).ConfigureAwait(true);
            ShowNotice(
                $"Exported {qsos.Count:N0} QSO{(qsos.Count == 1 ? string.Empty : "s")} to {Path.GetFileName(dialog.FileName)}.",
                ActivityLevel.Success);
        }
        catch (Exception ex)
        {
            _logger.Error("ADIF export failed.", ex);
            ShowNotice($"Export failed: {ex.Message}", ActivityLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ClearFilters()
    {
        _suppressDebounce = true;
        SearchText = string.Empty;
        SelectedStation = AllStationsLabel;
        SelectedBand = "All bands";
        SelectedMode = "All modes";
        ConfirmedOnly = false;
        _suppressDebounce = false;
        _ = RefreshAsync();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        _editCommand.RaiseCanExecuteChanged();
        _deleteCommand.RaiseCanExecuteChanged();
        _assignStationCommand.RaiseCanExecuteChanged();
        _markPendingLotwCommand.RaiseCanExecuteChanged();
    }

    private void ScheduleRefresh()
    {
        if (!_isInitialized || _suppressDebounce) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void ShowNotice(string message, ActivityLevel level)
    {
        NoticeLevel = level;
        Notice = message;
    }
}
