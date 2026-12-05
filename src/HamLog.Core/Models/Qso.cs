using System.Text;

namespace HamLog.Core.Models;

/// <summary>
/// A single amateur radio contact. All timestamps are stored and handled in UTC.
/// </summary>
public sealed class Qso
{
    public long Id { get; set; }

    public string Callsign { get; set; } = string.Empty;

    /// <summary>QSO start time in UTC.</summary>
    public DateTime QsoDateUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Optional QSO end time in UTC (ADIF QSO_DATE_OFF / TIME_OFF).</summary>
    public DateTime? QsoDateOffUtc { get; set; }

    public string Band { get; set; } = string.Empty;

    public double? FrequencyMhz { get; set; }

    public string Mode { get; set; } = string.Empty;

    public string? Submode { get; set; }

    public string? RstSent { get; set; }

    public string? RstReceived { get; set; }

    public string? Name { get; set; }

    public string? Qth { get; set; }

    public string? GridSquare { get; set; }

    public string? Country { get; set; }

    public string? State { get; set; }

    public string? County { get; set; }

    public string? Email { get; set; }

    public string? Comment { get; set; }

    public string? Notes { get; set; }

    public int? TxPower { get; set; }

    public string? ContestId { get; set; }

    public string? Stx { get; set; }

    public string? Srx { get; set; }

    public string? StxString { get; set; }

    public string? SrxString { get; set; }

    public string? MyCallsign { get; set; }

    public string? MyGridSquare { get; set; }

    public string? Operator { get; set; }

    /// <summary>Optional link to the configured <see cref="StationProfile"/> used for this contact.</summary>
    public long? StationProfileId { get; set; }

    public int? Dxcc { get; set; }

    public int? CqZone { get; set; }

    public int? ItuZone { get; set; }

    public string? PropMode { get; set; }

    public string? SatName { get; set; }

    public string? PotaRef { get; set; }

    public string? SotaRef { get; set; }

    public string? QslSent { get; set; }

    public string? QslReceived { get; set; }

    /// <summary>ADIF LOTW_QSL_SENT: Y, N, R, Q or I.</summary>
    public string? LotwQslSent { get; set; }

    public DateTime? LotwQslSentDate { get; set; }

    /// <summary>ADIF LOTW_QSL_RCVD: Y, N, R, Q or I.</summary>
    public string? LotwQslReceived { get; set; }

    public DateTime? LotwQslReceivedDate { get; set; }

    /// <summary>Where the record came from: Manual, ADIF, WSJT-X, LoTW, Demo.</summary>
    public string Source { get; set; } = QsoSource.Manual;

    /// <summary>Optional identifier supplied by a source application (for example the WSJT-X instance id).</summary>
    public string? ExternalId { get; set; }

    /// <summary>Unmapped ADIF fields, preserved so an import/export round-trip does not lose data.</summary>
    public Dictionary<string, string> ExtraFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;

    public bool IsLotwConfirmed => string.Equals(LotwQslReceived, "Y", StringComparison.OrdinalIgnoreCase);

    public bool IsLotwSent => string.Equals(LotwQslSent, "Y", StringComparison.OrdinalIgnoreCase);

    public string BuildDedupeKey()
    {
        var key = string.Join(
            '|',
            Callsign.Trim().ToUpperInvariant(),
            QsoDateUtc.ToUniversalTime().ToString("yyyyMMddHHmmss"),
            Band.Trim().ToLowerInvariant(),
            Mode.Trim().ToUpperInvariant(),
            (Submode ?? string.Empty).Trim().ToUpperInvariant());

        return key;
    }

    public Qso Clone()
    {
        var clone = (Qso)MemberwiseClone();
        clone.ExtraFields = new Dictionary<string, string>(ExtraFields, StringComparer.OrdinalIgnoreCase);
        return clone;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Callsign);
        if (!string.IsNullOrWhiteSpace(Band)) sb.Append(" ").Append(Band);
        if (!string.IsNullOrWhiteSpace(Mode)) sb.Append(" ").Append(Mode);
        sb.Append(" ").Append(QsoDateUtc.ToString("yyyy-MM-dd HH:mm"));
        return sb.ToString();
    }
}

public static class QsoSource
{
    public const string Manual = "Manual";
    public const string Adif = "ADIF";
    public const string Wsjtx = "WSJT-X";
    public const string Lotw = "LoTW";
    public const string Demo = "Demo";
}

/// <summary>Station defaults applied to newly created or imported contacts.</summary>
public sealed record QsoDefaults(
    string? Callsign = null,
    string? GridSquare = null,
    string? Operator = null,
    long? StationProfileId = null);
