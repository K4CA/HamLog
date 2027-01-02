using System.Globalization;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.Core.Adif;

public static class AdifMapper
{
    /// <summary>ADIF tags that map to first-class <see cref="Qso"/> properties.</summary>
    public static readonly HashSet<string> KnownTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "CALL", "QSO_DATE", "TIME_ON", "QSO_DATE_OFF", "TIME_OFF", "BAND", "FREQ", "MODE", "SUBMODE",
        "RST_SENT", "RST_RCVD", "NAME", "QTH", "GRIDSQUARE", "COUNTRY", "STATE", "CNTY", "EMAIL",
        "COMMENT", "NOTES", "TX_PWR", "CONTEST_ID", "STX", "SRX", "STX_STRING", "SRX_STRING",
        "STATION_CALLSIGN", "APP_LOTW_OWNCALL", "MY_CALLSIGN", "MY_GRIDSQUARE", "OPERATOR", "DXCC", "CQZ", "ITUZ", "PROP_MODE", "SAT_NAME",
        "POTA_REF", "SOTA_REF", "QSL_SENT", "QSL_RCVD",
        "LOTW_QSL_SENT", "LOTW_QSLSDATE", "LOTW_QSL_RCVD", "LOTW_QSLRDATE",
        "EOR", "EOH", "ADIF_VER", "CREATED_BY", "PROGRAMID", "PROGRAMVERSION", "CREATED_TIMESTAMP",
    };

    public static Qso? ToQso(AdifRecord record, QsoDefaults defaults, string source, List<string> warnings)
    {
        var callsign = NormalizeCallsign(record.Get("CALL"));
        if (callsign is null)
        {
            warnings.Add("Record skipped: missing or invalid CALL.");
            return null;
        }

        if (!DateTimeUtil.TryParseAdifDateTime(record.Get("QSO_DATE"), record.Get("TIME_ON"), out var qsoDate))
        {
            warnings.Add($"Record for {callsign} skipped: missing or invalid QSO_DATE.");
            return null;
        }

        if (!DateTimeUtil.TryParseAdifTime(record.Get("TIME_ON"), out _))
        {
            warnings.Add($"{callsign}: missing or invalid TIME_ON; using 00:00:00 UTC.");
        }

        var qso = new Qso
        {
            Callsign = callsign,
            QsoDateUtc = qsoDate,
            Source = source,
            CreatedUtc = DateTime.UtcNow,
            ModifiedUtc = DateTime.UtcNow,
        };

        var offDate = record.Get("QSO_DATE_OFF");
        var offTime = record.Get("TIME_OFF");
        if (DateTimeUtil.TryParseAdifDateTime(offDate, offTime, out var offDateUtc))
        {
            if (string.IsNullOrWhiteSpace(offDate) && offDateUtc < qsoDate) offDateUtc = offDateUtc.AddDays(1);
            if (offDateUtc >= qsoDate) qso.QsoDateOffUtc = offDateUtc;
        }

        var frequency = ParseDouble(record.Get("FREQ"));
        if (frequency is >= 1_000_000) frequency /= 1_000_000d; // tolerate writers that export Hz
        qso.FrequencyMhz = frequency is > 0 ? Math.Round(frequency.Value, 6) : null;

        var band = BandPlanner.Normalize(record.Get("BAND"));
        if (band is null && qso.FrequencyMhz is > 0) band = BandPlanner.FromFrequency(qso.FrequencyMhz.Value);
        qso.Band = band ?? string.Empty;

        var mode = ModeUtil.Normalize(record.Get("MODE"));
        var submode = ModeUtil.NormalizeSubmode(record.Get("SUBMODE"));
        if (mode.Length == 0 && submode.Length > 0)
        {
            mode = submode;
            submode = string.Empty;
        }

        qso.Mode = mode;
        qso.Submode = submode.Length > 0 ? submode : null;

        if (qso.Band.Length == 0) warnings.Add($"{callsign}: no BAND and no usable FREQ; LoTW matching may not find this contact.");
        if (qso.Mode.Length == 0) warnings.Add($"{callsign}: no MODE.");

        qso.RstSent = Clean(record.Get("RST_SENT"));
        qso.RstReceived = Clean(record.Get("RST_RCVD"));
        qso.Name = Clean(record.Get("NAME"));
        qso.Qth = Clean(record.Get("QTH"));
        qso.GridSquare = Upper(record.Get("GRIDSQUARE"));
        qso.Country = Clean(record.Get("COUNTRY"));
        qso.State = Upper(record.Get("STATE"));
        qso.County = Clean(record.Get("CNTY"));
        qso.Email = Clean(record.Get("EMAIL"));
        qso.Comment = Clean(record.Get("COMMENT"));
        qso.Notes = Clean(record.Get("NOTES"));
        qso.TxPower = ParseInt(record.Get("TX_PWR"));
        qso.ContestId = Upper(record.Get("CONTEST_ID"));
        qso.Stx = Clean(record.Get("STX"));
        qso.Srx = Clean(record.Get("SRX"));
        qso.StxString = Clean(record.Get("STX_STRING"));
        qso.SrxString = Clean(record.Get("SRX_STRING"));
        var operatorCall = NormalizeCallsign(record.Get("OPERATOR"));
        var recordStationCall = NormalizeCallsign(record.Get("STATION_CALLSIGN")) ??
                                NormalizeCallsign(record.Get("APP_LOTW_OWNCALL")) ??
                                NormalizeCallsign(record.Get("MY_CALLSIGN")) ??
                                operatorCall;
        var matchesDefaultCall = recordStationCall is null ||
                                 (!string.IsNullOrWhiteSpace(defaults.Callsign) &&
                                  string.Equals(recordStationCall, defaults.Callsign, StringComparison.OrdinalIgnoreCase));

        qso.MyCallsign = recordStationCall ?? defaults.Callsign;
        qso.MyGridSquare = Upper(record.Get("MY_GRIDSQUARE")) ?? (matchesDefaultCall ? defaults.GridSquare : null);
        qso.Operator = operatorCall ?? (matchesDefaultCall ? defaults.Operator : null) ?? qso.MyCallsign;
        qso.StationProfileId = matchesDefaultCall ? defaults.StationProfileId : null;
        qso.Dxcc = ParseInt(record.Get("DXCC"));
        qso.CqZone = ParseInt(record.Get("CQZ"));
        qso.ItuZone = ParseInt(record.Get("ITUZ"));
        qso.PropMode = Upper(record.Get("PROP_MODE"));
        qso.SatName = Upper(record.Get("SAT_NAME"));
        qso.PotaRef = Upper(record.Get("POTA_REF"));
        qso.SotaRef = Upper(record.Get("SOTA_REF"));
        qso.QslSent = NormalizeQslFlag(record.Get("QSL_SENT"));
        qso.QslReceived = NormalizeQslFlag(record.Get("QSL_RCVD"));

        // In LoTW reports QSLSDATE/QSLRDATE are LoTW dates. Anywhere else they belong to paper QSL cards
        // and are kept with the unmapped fields below.
        var isLotwReport = source == QsoSource.Lotw;
        qso.LotwQslSent = NormalizeQslFlag(record.Get("LOTW_QSL_SENT"));
        qso.LotwQslSentDate =
            ParseAdifDate(record.Get("LOTW_QSLSDATE")) ??
            (isLotwReport ? ParseAdifDate(record.Get("QSLSDATE")) : null);

        qso.LotwQslReceived = NormalizeQslFlag(record.Get("LOTW_QSL_RCVD"));
        qso.LotwQslReceivedDate =
            ParseAdifDate(record.Get("LOTW_QSLRDATE")) ??
            (isLotwReport ? ParseAdifDate(record.Get("QSLRDATE")) : null);

        foreach (var (tag, value) in record.Fields)
        {
            if (KnownTags.Contains(tag)) continue;
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (isLotwReport && tag.ToUpperInvariant() is ("QSLSDATE" or "QSLRDATE")) continue;
            qso.ExtraFields[tag] = value;
        }

        return qso;
    }

    public static string? NormalizeCallsign(string? callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return null;

        var text = callsign.Trim().ToUpperInvariant();
        if (text.Length is < 2 or > 30) return null;
        if (!text.All(c => char.IsLetterOrDigit(c) || c == '/' || c == '-')) return null;
        return text;
    }

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    private static string? Upper(string? value)
    {
        var cleaned = Clean(value);
        return cleaned?.ToUpperInvariant();
    }

    private static double? ParseDouble(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
               double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private static int? ParseInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var digits = new string(value.Where(char.IsDigit).Take(9).ToArray());
        return int.TryParse(digits, out var parsed) && parsed > 0 ? parsed : null;
    }

    private static DateTime? ParseAdifDate(string? value) =>
        DateTimeUtil.TryParseAdifDate(value, out var date) ? date : null;

    private static string? NormalizeQslFlag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var flag = value.Trim().ToUpperInvariant()[0];
        return flag switch
        {
            'Y' or 'N' or 'R' or 'Q' or 'I' => flag.ToString(),
            'V' => "Y", // verified
            _ => null,
        };
    }
}
