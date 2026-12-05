using System.Globalization;
using System.Text;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.Core.Adif;

public static class AdifWriter
{
    public const string Version = "3.1.4";
    public const string ProgramId = "HamLog";

    public static string ToText(IEnumerable<Qso> qsos, string programVersion = AppInfo.Version)
    {
        var sb = new StringBuilder();

        AppendField(sb, "ADIF_VER", Version);
        AppendField(sb, "PROGRAMID", ProgramId);
        AppendField(sb, "PROGRAMVERSION", programVersion);
        AppendField(sb, "CREATED_TIMESTAMP", DateTimeUtil.ToAdifTimestamp(DateTime.UtcNow));
        sb.Append("<EOH>").AppendLine().AppendLine();

        foreach (var qso in qsos)
        {
            WriteQso(sb, qso);
            sb.AppendLine().AppendLine();
        }

        return sb.ToString();
    }

    public static async Task WriteFileAsync(
        string path,
        IEnumerable<Qso> qsos,
        string programVersion = AppInfo.Version,
        CancellationToken cancellationToken = default)
    {
        var text = ToText(qsos, programVersion);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
    }

    public static void WriteQso(StringBuilder sb, Qso qso)
    {
        AppendField(sb, "CALL", qso.Callsign.Trim().ToUpperInvariant());
        AppendField(sb, "QSO_DATE", DateTimeUtil.ToAdifDate(qso.QsoDateUtc));
        AppendField(sb, "TIME_ON", DateTimeUtil.ToAdifTime(qso.QsoDateUtc));

        if (qso.QsoDateOffUtc.HasValue)
        {
            AppendField(sb, "QSO_DATE_OFF", DateTimeUtil.ToAdifDate(qso.QsoDateOffUtc.Value));
            AppendField(sb, "TIME_OFF", DateTimeUtil.ToAdifTime(qso.QsoDateOffUtc.Value));
        }

        if (!string.IsNullOrWhiteSpace(qso.Band)) AppendField(sb, "BAND", qso.Band);
        if (qso.FrequencyMhz is > 0)
        {
            AppendField(sb, "FREQ", qso.FrequencyMhz.Value.ToString("0.######", CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(qso.Mode)) AppendField(sb, "MODE", qso.Mode);
        if (!string.IsNullOrWhiteSpace(qso.Submode)) AppendField(sb, "SUBMODE", qso.Submode);

        AppendField(sb, "RST_SENT", qso.RstSent);
        AppendField(sb, "RST_RCVD", qso.RstReceived);
        AppendField(sb, "NAME", qso.Name);
        AppendField(sb, "QTH", qso.Qth);
        AppendField(sb, "GRIDSQUARE", qso.GridSquare);
        AppendField(sb, "COUNTRY", qso.Country);
        AppendField(sb, "STATE", qso.State);
        AppendField(sb, "CNTY", qso.County);
        AppendField(sb, "EMAIL", qso.Email);
        AppendField(sb, "COMMENT", qso.Comment);
        AppendField(sb, "NOTES", qso.Notes);
        if (qso.TxPower is > 0) AppendField(sb, "TX_PWR", qso.TxPower.Value.ToString(CultureInfo.InvariantCulture));

        AppendField(sb, "CONTEST_ID", qso.ContestId);
        AppendField(sb, "STX", qso.Stx);
        AppendField(sb, "SRX", qso.Srx);
        AppendField(sb, "STX_STRING", qso.StxString);
        AppendField(sb, "SRX_STRING", qso.SrxString);
        AppendField(sb, "STATION_CALLSIGN", qso.MyCallsign);
        AppendField(sb, "MY_GRIDSQUARE", qso.MyGridSquare);
        var validOperator = AdifMapper.NormalizeCallsign(qso.Operator);
        if (validOperator is not null) AppendField(sb, "OPERATOR", validOperator);

        if (qso.Dxcc is > 0) AppendField(sb, "DXCC", qso.Dxcc.Value.ToString(CultureInfo.InvariantCulture));
        if (qso.CqZone is > 0) AppendField(sb, "CQZ", qso.CqZone.Value.ToString(CultureInfo.InvariantCulture));
        if (qso.ItuZone is > 0) AppendField(sb, "ITUZ", qso.ItuZone.Value.ToString(CultureInfo.InvariantCulture));

        AppendField(sb, "PROP_MODE", qso.PropMode);
        AppendField(sb, "SAT_NAME", qso.SatName);
        AppendField(sb, "POTA_REF", qso.PotaRef);
        AppendField(sb, "SOTA_REF", qso.SotaRef);
        AppendField(sb, "QSL_SENT", qso.QslSent);
        AppendField(sb, "QSL_RCVD", qso.QslReceived);
        AppendField(sb, "LOTW_QSL_SENT", qso.LotwQslSent);
        if (qso.LotwQslSentDate.HasValue)
        {
            AppendField(sb, "LOTW_QSLSDATE", DateTimeUtil.ToAdifDate(qso.LotwQslSentDate.Value));
        }

        AppendField(sb, "LOTW_QSL_RCVD", qso.LotwQslReceived);
        if (qso.LotwQslReceivedDate.HasValue)
        {
            AppendField(sb, "LOTW_QSLRDATE", DateTimeUtil.ToAdifDate(qso.LotwQslReceivedDate.Value));
        }

        foreach (var (tag, value) in qso.ExtraFields)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (AdifMapper.KnownTags.Contains(tag)) continue;
            if (tag.Equals("EOR", StringComparison.OrdinalIgnoreCase) ||
                tag.Equals("EOH", StringComparison.OrdinalIgnoreCase) ||
                tag.Equals("ADIF_VER", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cleanTag = tag.Trim().ToUpperInvariant();
            if (cleanTag.Length == 0 || !cleanTag.All(c => char.IsLetterOrDigit(c) || c == '_')) continue;
            AppendField(sb, cleanTag, value);
        }

        sb.Append("<EOR>");
    }

    private static void AppendField(StringBuilder sb, string tag, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        sb.Append('<').Append(tag).Append(':').Append(AdifReader.CountCodePoints(value)).Append('>').Append(value);
    }
}

public static class AppInfo
{
    public const string Version = "1.0.1";

    public const string ProductName = "HamLog";
}
