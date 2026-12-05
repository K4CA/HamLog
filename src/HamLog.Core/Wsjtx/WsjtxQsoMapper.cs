using HamLog.Core.Adif;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.Core.Wsjtx;

public static class WsjtxQsoMapper
{
    public static Qso ToQso(WsjtxQsoLogged message, QsoDefaults defaults)
    {
        var frequencyMhz = message.TxFrequencyHz > 0
            ? Math.Round(message.TxFrequencyHz / 1_000_000d, 6)
            : (double?)null;

        var myCall = AdifMapper.NormalizeCallsign(message.MyCall);
        var operatorCall = AdifMapper.NormalizeCallsign(message.OperatorCall);
        var matchesDefaultCall = myCall is null ||
                                 (!string.IsNullOrWhiteSpace(defaults.Callsign) &&
                                  string.Equals(myCall, defaults.Callsign, StringComparison.OrdinalIgnoreCase));

        var qso = new Qso
        {
            Callsign = message.DxCall.ToUpperInvariant(),
            QsoDateUtc = DateTime.SpecifyKind(message.TimeOffUtc, DateTimeKind.Utc),
            Band = BandPlanner.FromFrequencyHz(message.TxFrequencyHz),
            FrequencyMhz = frequencyMhz,
            Mode = ModeUtil.Normalize(message.Mode),
            RstSent = NullIfEmpty(message.ReportSent),
            RstReceived = NullIfEmpty(message.ReportReceived),
            Name = NullIfEmpty(message.Name),
            GridSquare = NullIfEmpty(message.DxGrid)?.ToUpperInvariant(),
            Comment = NullIfEmpty(message.Comments),
            MyCallsign = myCall ?? defaults.Callsign,
            MyGridSquare = NullIfEmpty(message.MyGrid)?.ToUpperInvariant() ?? (matchesDefaultCall ? defaults.GridSquare : null),
            Operator = operatorCall ?? myCall ?? (matchesDefaultCall ? defaults.Operator : null) ?? defaults.Callsign,
            StationProfileId = matchesDefaultCall ? defaults.StationProfileId : null,
            TxPower = ParsePower(message.TxPower),
            Source = QsoSource.Wsjtx,
            ExternalId = NullIfEmpty(message.Id),
            CreatedUtc = DateTime.UtcNow,
            ModifiedUtc = DateTime.UtcNow,
        };

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(message.ExchangeSent)) notes.Add($"Exchange sent: {message.ExchangeSent.Trim()}");
        if (!string.IsNullOrWhiteSpace(message.ExchangeReceived)) notes.Add($"Exchange received: {message.ExchangeReceived.Trim()}");
        if (notes.Count > 0) qso.Notes = string.Join(Environment.NewLine, notes);

        return qso;
    }

    public static IReadOnlyList<Qso> FromLoggedAdif(
        string adif,
        QsoDefaults defaults,
        List<string> warnings)
    {
        var document = AdifReader.Read(adif);
        warnings.AddRange(document.Warnings);

        var qsos = new List<Qso>(document.Records.Count);
        foreach (var record in document.Records)
        {
            var qso = AdifMapper.ToQso(record, defaults, QsoSource.Wsjtx, warnings);
            if (qso is not null) qsos.Add(qso);
        }

        return qsos;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? ParsePower(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsDigit).Take(6).ToArray());
        return int.TryParse(digits, out var parsed) && parsed > 0 ? parsed : null;
    }
}
