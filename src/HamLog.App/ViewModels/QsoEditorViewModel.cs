using System.Globalization;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.App.ViewModels;

public sealed class QsoEditorViewModel : ObservableObject
{
    private readonly Qso? _existing;
    private readonly QsoDefaults _defaults;
    private readonly IReadOnlyList<StationProfile> _profiles;

    private string _callsign = string.Empty;
    private string _dateText = string.Empty;
    private string _timeText = string.Empty;
    private string _band = string.Empty;
    private string _frequencyText = string.Empty;
    private string _mode = string.Empty;
    private string _rstSent = string.Empty;
    private string _rstReceived = string.Empty;
    private StationProfile? _selectedProfile;
    private string _myCallsign = string.Empty;
    private string _myGrid = string.Empty;
    private string _operatorName = string.Empty;
    private bool _markForLotwReupload;
    private string _name = string.Empty;
    private string _qth = string.Empty;
    private string _grid = string.Empty;
    private string _country = string.Empty;
    private string _state = string.Empty;
    private string _county = string.Empty;
    private string _email = string.Empty;
    private string _comment = string.Empty;
    private string _notes = string.Empty;
    private string _txPower = string.Empty;
    private string _contestId = string.Empty;
    private string _potaRef = string.Empty;
    private string _sotaRef = string.Empty;
    private string _errorMessage = string.Empty;

    public QsoEditorViewModel(
        QsoDefaults defaults,
        Qso? existing = null,
        IReadOnlyList<StationProfile>? profiles = null)
    {
        _defaults = defaults;
        _existing = existing;
        _profiles = profiles ?? [];

        if (existing is null)
        {
            var now = DateTime.UtcNow;
            _dateText = now.ToString("yyyy-MM-dd");
            _timeText = now.ToString("HH:mm:ss");
            _selectedProfile = _profiles.FirstOrDefault(p => p.Id == defaults.StationProfileId)
                               ?? _profiles.FirstOrDefault(p => p.IsDefault);
            _myCallsign = _selectedProfile?.Callsign ?? defaults.Callsign ?? string.Empty;
            _myGrid = _selectedProfile?.GridSquare ?? defaults.GridSquare ?? string.Empty;
            _operatorName = _selectedProfile?.EffectiveOperator ?? defaults.Operator ?? string.Empty;
            _txPower = string.Empty;
        }
        else
        {
            _callsign = existing.Callsign;
            _dateText = existing.QsoDateUtc.ToString("yyyy-MM-dd");
            _timeText = existing.QsoDateUtc.ToString("HH:mm:ss");
            _band = existing.Band;
            _frequencyText = existing.FrequencyMhz?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
            _mode = existing.Mode;
            _rstSent = existing.RstSent ?? string.Empty;
            _rstReceived = existing.RstReceived ?? string.Empty;
            _myCallsign = existing.MyCallsign ?? string.Empty;
            _myGrid = existing.MyGridSquare ?? string.Empty;
            _operatorName = existing.Operator ?? string.Empty;
            _selectedProfile = StationProfileResolver.Resolve(_profiles, existing);
            _name = existing.Name ?? string.Empty;
            _qth = existing.Qth ?? string.Empty;
            _grid = existing.GridSquare ?? string.Empty;
            _country = existing.Country ?? string.Empty;
            _state = existing.State ?? string.Empty;
            _county = existing.County ?? string.Empty;
            _email = existing.Email ?? string.Empty;
            _comment = existing.Comment ?? string.Empty;
            _notes = existing.Notes ?? string.Empty;
            _txPower = existing.TxPower?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _contestId = existing.ContestId ?? string.Empty;
            _potaRef = existing.PotaRef ?? string.Empty;
            _sotaRef = existing.SotaRef ?? string.Empty;
        }
    }

    public IReadOnlyList<StationProfile> Profiles => _profiles;

    public bool HasProfiles => _profiles.Count > 0;

    public StationProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!SetProperty(ref _selectedProfile, value) || value is null) return;
            MyCallsign = value.Callsign;
            OperatorName = value.EffectiveOperator;
            if (!string.IsNullOrWhiteSpace(value.GridSquare)) MyGrid = value.GridSquare;
        }
    }

    public bool CanMarkForLotwReupload => _existing is { IsLotwSent: true };

    public bool MarkForLotwReupload
    {
        get => _markForLotwReupload;
        set => SetProperty(ref _markForLotwReupload, value);
    }

    public string WindowTitle => _existing is null ? "Log a QSO" : "Edit QSO";

    public string Callsign { get => _callsign; set => SetProperty(ref _callsign, value); }

    public string DateText { get => _dateText; set => SetProperty(ref _dateText, value); }

    public string TimeText { get => _timeText; set => SetProperty(ref _timeText, value); }

    public string Band { get => _band; set => SetProperty(ref _band, value); }

    public string FrequencyText { get => _frequencyText; set => SetProperty(ref _frequencyText, value); }

    public string Mode { get => _mode; set => SetProperty(ref _mode, value); }

    public string RstSent { get => _rstSent; set => SetProperty(ref _rstSent, value); }

    public string RstReceived { get => _rstReceived; set => SetProperty(ref _rstReceived, value); }

    public string MyCallsign { get => _myCallsign; set => SetProperty(ref _myCallsign, value); }

    public string MyGrid { get => _myGrid; set => SetProperty(ref _myGrid, value); }

    public string OperatorName { get => _operatorName; set => SetProperty(ref _operatorName, value); }

    public string Name { get => _name; set => SetProperty(ref _name, value); }

    public string Qth { get => _qth; set => SetProperty(ref _qth, value); }

    public string Grid { get => _grid; set => SetProperty(ref _grid, value); }

    public string Country { get => _country; set => SetProperty(ref _country, value); }

    public string State { get => _state; set => SetProperty(ref _state, value); }

    public string County { get => _county; set => SetProperty(ref _county, value); }

    public string Email { get => _email; set => SetProperty(ref _email, value); }

    public string Comment { get => _comment; set => SetProperty(ref _comment, value); }

    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public string TxPower { get => _txPower; set => SetProperty(ref _txPower, value); }

    public string ContestId { get => _contestId; set => SetProperty(ref _contestId, value); }

    public string PotaRef { get => _potaRef; set => SetProperty(ref _potaRef, value); }

    public string SotaRef { get => _sotaRef; set => SetProperty(ref _sotaRef, value); }

    public string ErrorMessage { get => _errorMessage; private set { SetProperty(ref _errorMessage, value); OnPropertyChanged(nameof(HasError)); } }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string LotwStatusText
    {
        get
        {
            if (_existing is null) return "New contact — not uploaded to LoTW yet.";
            if (_existing.IsLotwConfirmed)
            {
                return _existing.LotwQslReceivedDate.HasValue
                    ? $"LoTW confirmed on {_existing.LotwQslReceivedDate:yyyy-MM-dd}."
                    : "LoTW confirmed.";
            }

            if (_existing.IsLotwSent)
            {
                return _existing.LotwQslSentDate.HasValue
                    ? $"Uploaded to LoTW on {_existing.LotwQslSentDate:yyyy-MM-dd}; waiting for confirmation."
                    : "Uploaded to LoTW; waiting for confirmation.";
            }

            return "Not uploaded to LoTW yet.";
        }
    }

    public string UtcHint => "All times are UTC.";

    public bool TryBuild(out Qso qso, out string error)
    {
        qso = _existing?.Clone() ?? new Qso();
        error = string.Empty;

        var callsign = AdifMapper.NormalizeCallsign(Callsign);
        if (callsign is null)
        {
            error = "Enter a valid callsign (letters, digits, / or -).";
            ErrorMessage = error;
            return false;
        }

        if (!TryParseDate(DateText, out var date))
        {
            error = "Enter the QSO date as yyyy-MM-dd (UTC).";
            ErrorMessage = error;
            return false;
        }

        if (!TryParseTime(TimeText, out var time))
        {
            error = "Enter the start time as HH:mm or HH:mm:ss (UTC).";
            ErrorMessage = error;
            return false;
        }

        var mode = ModeUtil.Normalize(Mode);
        if (mode.Length == 0)
        {
            error = "Enter a mode such as FT8, CW or SSB.";
            ErrorMessage = error;
            return false;
        }

        double? frequency = null;
        if (!string.IsNullOrWhiteSpace(FrequencyText))
        {
            if (!double.TryParse(FrequencyText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
                parsed <= 0 || parsed > 250_000)
            {
                error = "Frequency must be in MHz, for example 14.074.";
                ErrorMessage = error;
                return false;
            }

            frequency = Math.Round(parsed, 6);
        }

        var band = BandPlanner.Normalize(Band) ?? string.Empty;
        if (band.Length == 0 && frequency.HasValue) band = BandPlanner.FromFrequency(frequency.Value);
        if (band.Length == 0)
        {
            error = "Enter a band, or a frequency so the band can be derived.";
            ErrorMessage = error;
            return false;
        }

        int? power = null;
        if (!string.IsNullOrWhiteSpace(TxPower))
        {
            if (!int.TryParse(TxPower.Trim(), out var powerValue) || powerValue is <= 0 or > 100_000)
            {
                error = "TX power must be a whole number of watts.";
                ErrorMessage = error;
                return false;
            }

            power = powerValue;
        }

        qso.Callsign = callsign;
        qso.QsoDateUtc = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Utc);
        qso.Band = band;
        qso.FrequencyMhz = frequency;
        qso.Mode = mode;
        qso.RstSent = TrimOrNull(RstSent);
        qso.RstReceived = TrimOrNull(RstReceived);
        qso.MyCallsign = AdifMapper.NormalizeCallsign(MyCallsign) ?? _defaults.Callsign;
        qso.MyGridSquare = TrimOrNull(MyGrid)?.ToUpperInvariant() ?? _defaults.GridSquare;
        qso.Operator = AdifMapper.NormalizeCallsign(OperatorName) ?? _defaults.Operator ?? qso.MyCallsign;
        if (_selectedProfile is not null &&
            string.Equals(_selectedProfile.Callsign, qso.MyCallsign, StringComparison.OrdinalIgnoreCase))
        {
            qso.StationProfileId = _selectedProfile.Id;
        }
        else
        {
            qso.StationProfileId = StationProfileResolver.Resolve(_profiles, qso)?.Id;
        }

        if (MarkForLotwReupload)
        {
            qso.LotwQslSent = "N";
            qso.LotwQslSentDate = null;
        }
        qso.Name = TrimOrNull(Name);
        qso.Qth = TrimOrNull(Qth);
        qso.GridSquare = TrimOrNull(Grid)?.ToUpperInvariant();
        qso.Country = TrimOrNull(Country);
        qso.State = TrimOrNull(State)?.ToUpperInvariant();
        qso.County = TrimOrNull(County);
        qso.Email = TrimOrNull(Email);
        qso.Comment = TrimOrNull(Comment);
        qso.Notes = TrimOrNull(Notes);
        qso.TxPower = power;
        qso.ContestId = TrimOrNull(ContestId)?.ToUpperInvariant();
        qso.PotaRef = TrimOrNull(PotaRef)?.ToUpperInvariant();
        qso.SotaRef = TrimOrNull(SotaRef)?.ToUpperInvariant();
        qso.ModifiedUtc = DateTime.UtcNow;

        if (_existing is null)
        {
            qso.Source = QsoSource.Manual;
            qso.CreatedUtc = DateTime.UtcNow;
        }
        else
        {
            qso.CreatedUtc = _existing.CreatedUtc;
        }

        ErrorMessage = string.Empty;
        return true;
    }

    private static bool TryParseDate(string? value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        return DateTime.TryParseExact(
            value.Trim(),
            ["yyyy-MM-dd", "yyyy/MM/dd", "MM/dd/yyyy", "dd/MM/yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        return TimeSpan.TryParseExact(
                   text,
                   ["hh\\:mm", "hh\\:mm\\:ss", "h\\:mm"],
                   CultureInfo.InvariantCulture,
                   out time) &&
               time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
