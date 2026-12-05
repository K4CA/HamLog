using System.Globalization;
using HamLog.App.Infrastructure;
using HamLog.Core.Adif;
using HamLog.Core.Models;

namespace HamLog.App.ViewModels;

public sealed class StationProfileEditorViewModel : ObservableObject
{
    private readonly StationProfile? _existing;

    private string _name = string.Empty;
    private string _callsign = string.Empty;
    private string _operatorCallsign = string.Empty;
    private string _gridSquare = string.Empty;
    private string _tqslStationLocation = string.Empty;
    private string _activeFromText = string.Empty;
    private string _activeToText = string.Empty;
    private bool _isDefault;
    private string _notes = string.Empty;
    private string _errorMessage = string.Empty;

    public StationProfileEditorViewModel(StationProfile? existing = null, bool defaultToActive = false)
    {
        _existing = existing;

        if (existing is null)
        {
            _isDefault = defaultToActive;
        }
        else
        {
            _name = existing.Name;
            _callsign = existing.Callsign;
            _operatorCallsign = existing.OperatorCallsign ?? string.Empty;
            _gridSquare = existing.GridSquare ?? string.Empty;
            _tqslStationLocation = existing.TqslStationLocation ?? string.Empty;
            _activeFromText = existing.ActiveFromUtc?.ToString("yyyy-MM-dd") ?? string.Empty;
            _activeToText = existing.ActiveToUtc?.ToString("yyyy-MM-dd") ?? string.Empty;
            _isDefault = existing.IsDefault;
            _notes = existing.Notes ?? string.Empty;
        }
    }

    public string WindowTitle => _existing is null ? "Add station callsign" : "Edit station callsign";

    public string Name { get => _name; set => SetProperty(ref _name, value); }

    public string Callsign { get => _callsign; set => SetProperty(ref _callsign, value); }

    public string OperatorCallsign { get => _operatorCallsign; set => SetProperty(ref _operatorCallsign, value); }

    public string GridSquare { get => _gridSquare; set => SetProperty(ref _gridSquare, value); }

    public string TqslStationLocation { get => _tqslStationLocation; set => SetProperty(ref _tqslStationLocation, value); }

    public string ActiveFromText { get => _activeFromText; set => SetProperty(ref _activeFromText, value); }

    public string ActiveToText { get => _activeToText; set => SetProperty(ref _activeToText, value); }

    public bool IsDefault { get => _isDefault; set => SetProperty(ref _isDefault, value); }

    public string Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (!SetProperty(ref _errorMessage, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool TryBuild(out StationProfile profile, out string error)
    {
        profile = _existing?.Clone() ?? new StationProfile();
        error = string.Empty;

        var callsign = AdifMapper.NormalizeCallsign(Callsign);
        if (callsign is null)
        {
            error = "Enter a valid station callsign (letters, digits, / or -).";
            ErrorMessage = error;
            return false;
        }

        string? operatorCall = null;
        if (!string.IsNullOrWhiteSpace(OperatorCallsign))
        {
            operatorCall = AdifMapper.NormalizeCallsign(OperatorCallsign);
            if (operatorCall is null)
            {
                error = "Operator must be a valid callsign (per ADIF/LoTW rules), or left blank to match the station callsign.";
                ErrorMessage = error;
                return false;
            }
        }

        DateTime? activeFrom = null;
        if (!string.IsNullOrWhiteSpace(ActiveFromText))
        {
            if (!TryParseDate(ActiveFromText, out var parsedFrom))
            {
                error = "Active From must be a date formatted as yyyy-MM-dd (UTC), or blank.";
                ErrorMessage = error;
                return false;
            }

            activeFrom = DateTime.SpecifyKind(parsedFrom.Date, DateTimeKind.Utc);
        }

        DateTime? activeTo = null;
        if (!string.IsNullOrWhiteSpace(ActiveToText))
        {
            if (!TryParseDate(ActiveToText, out var parsedTo))
            {
                error = "Active To must be a date formatted as yyyy-MM-dd (UTC), or blank.";
                ErrorMessage = error;
                return false;
            }

            activeTo = DateTime.SpecifyKind(parsedTo.Date, DateTimeKind.Utc);
        }

        if (activeFrom.HasValue && activeTo.HasValue && activeFrom > activeTo)
        {
            error = "Active From date cannot be later than Active To date.";
            ErrorMessage = error;
            return false;
        }

        var location = TrimOrNull(TqslStationLocation);
        var name = TrimOrNull(Name) ?? location ?? callsign;

        profile.Name = name;
        profile.Callsign = callsign;
        profile.OperatorCallsign = operatorCall;
        profile.GridSquare = TrimOrNull(GridSquare)?.ToUpperInvariant();
        profile.TqslStationLocation = location;
        profile.ActiveFromUtc = activeFrom;
        profile.ActiveToUtc = activeTo;
        profile.IsDefault = IsDefault;
        profile.Notes = TrimOrNull(Notes);
        profile.ModifiedUtc = DateTime.UtcNow;

        if (_existing is null)
        {
            profile.CreatedUtc = DateTime.UtcNow;
        }

        ErrorMessage = string.Empty;
        return true;
    }

    private static bool TryParseDate(string value, out DateTime date) =>
        DateTime.TryParseExact(
            value.Trim(),
            ["yyyy-MM-dd", "yyyy/MM/dd", "MM/dd/yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
