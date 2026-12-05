namespace HamLog.Core.Models;

/// <summary>
/// Represents one station owner callsign and operating location configuration
/// (for example a current primary callsign, a previous callsign, or a portable QTH).
/// Maps directly to ADIF STATION_CALLSIGN / OPERATOR / MY_GRIDSQUARE and TQSL -c / -l.
/// </summary>
public sealed class StationProfile
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Over-the-air station callsign (ADIF STATION_CALLSIGN and TQSL -c).</summary>
    public string Callsign { get; set; } = string.Empty;

    /// <summary>Logging operator callsign (ADIF OPERATOR). Defaults to Callsign when blank.</summary>
    public string? OperatorCallsign { get; set; }

    /// <summary>Station Maidenhead grid square (ADIF MY_GRIDSQUARE).</summary>
    public string? GridSquare { get; set; }

    /// <summary>TQSL Station Location name configured in TrustedQSL (TQSL -l).</summary>
    public string? TqslStationLocation { get; set; }

    /// <summary>Optional UTC start date when this callsign/location was active.</summary>
    public DateTime? ActiveFromUtc { get; set; }

    /// <summary>Optional UTC end date when this callsign/location ceased to be active.</summary>
    public DateTime? ActiveToUtc { get; set; }

    /// <summary>Marks the active/default station profile used for new QSOs and WSJT-X fallback.</summary>
    public bool IsDefault { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;

    public string EffectiveOperator =>
        string.IsNullOrWhiteSpace(OperatorCallsign) ? Callsign : OperatorCallsign;

    public string DisplayLabel
    {
        get
        {
            var call = string.IsNullOrWhiteSpace(Callsign) ? "(No callsign)" : Callsign;
            if (!string.IsNullOrWhiteSpace(Name) && !Name.Equals(call, StringComparison.OrdinalIgnoreCase))
            {
                return $"{call} — {Name}";
            }

            if (!string.IsNullOrWhiteSpace(TqslStationLocation))
            {
                return $"{call} ({TqslStationLocation})";
            }

            return call;
        }
    }

    public string DateRangeSummary
    {
        get
        {
            if (ActiveFromUtc.HasValue && ActiveToUtc.HasValue)
            {
                return $"{ActiveFromUtc.Value:yyyy-MM-dd} to {ActiveToUtc.Value:yyyy-MM-dd}";
            }

            if (ActiveFromUtc.HasValue)
            {
                return $"From {ActiveFromUtc.Value:yyyy-MM-dd}";
            }

            if (ActiveToUtc.HasValue)
            {
                return $"Through {ActiveToUtc.Value:yyyy-MM-dd}";
            }

            return "Any date";
        }
    }

    public bool CoversDate(DateTime qsoDateUtc)
    {
        var date = qsoDateUtc.Date;
        if (ActiveFromUtc.HasValue && date < ActiveFromUtc.Value.Date) return false;
        if (ActiveToUtc.HasValue && date > ActiveToUtc.Value.Date) return false;
        return true;
    }

    public QsoDefaults ToQsoDefaults() => new(
        string.IsNullOrWhiteSpace(Callsign) ? null : Callsign.Trim().ToUpperInvariant(),
        string.IsNullOrWhiteSpace(GridSquare) ? null : GridSquare.Trim().ToUpperInvariant(),
        string.IsNullOrWhiteSpace(EffectiveOperator) ? null : EffectiveOperator.Trim().ToUpperInvariant(),
        Id > 0 ? Id : null);

    public StationProfile Clone() => (StationProfile)MemberwiseClone();

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Resolves which configured <see cref="StationProfile"/> applies to a QSO based on explicit link,
/// station callsign, active date range, and grid square.
/// </summary>
public static class StationProfileResolver
{
    public static StationProfile? Resolve(IReadOnlyCollection<StationProfile> profiles, Qso qso)
    {
        if (profiles.Count == 0) return null;

        if (qso.StationProfileId.HasValue)
        {
            var direct = profiles.FirstOrDefault(p => p.Id == qso.StationProfileId.Value);
            if (direct is not null &&
                (string.IsNullOrWhiteSpace(qso.MyCallsign) ||
                 string.Equals(direct.Callsign, qso.MyCallsign, StringComparison.OrdinalIgnoreCase)))
            {
                return direct;
            }
        }

        var myCall = qso.MyCallsign?.Trim();
        if (string.IsNullOrWhiteSpace(myCall)) return null;

        var matchingCall = profiles
            .Where(p => string.Equals(p.Callsign, myCall, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matchingCall.Count == 0) return null;
        if (matchingCall.Count == 1) return matchingCall[0];

        var matchingDate = matchingCall.Where(p => p.CoversDate(qso.QsoDateUtc)).ToList();
        var pool = matchingDate.Count > 0 ? matchingDate : matchingCall;

        if (!string.IsNullOrWhiteSpace(qso.MyGridSquare))
        {
            var grid = qso.MyGridSquare.Trim();
            var gridMatch = pool.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.GridSquare) &&
                (p.GridSquare.Equals(grid, StringComparison.OrdinalIgnoreCase) ||
                 p.GridSquare.StartsWith(grid, StringComparison.OrdinalIgnoreCase) ||
                 grid.StartsWith(p.GridSquare, StringComparison.OrdinalIgnoreCase)));
            if (gridMatch is not null) return gridMatch;
        }

        return pool.FirstOrDefault(p => p.IsDefault) ?? pool[0];
    }
}
