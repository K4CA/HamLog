using System.Globalization;
using HamLog.Core.Models;

namespace HamLog.App.ViewModels;

public sealed class QsoRow
{
    public QsoRow(Qso qso)
    {
        Qso = qso;
    }

    public Qso Qso { get; }

    public string DateText => Qso.QsoDateUtc.ToString("yyyy-MM-dd");

    public string TimeText => Qso.QsoDateUtc.ToString("HH:mm:ss");

    public string Callsign => Qso.Callsign;

    public string MyCallsign => string.IsNullOrWhiteSpace(Qso.MyCallsign) ? "—" : Qso.MyCallsign;

    public string Band => string.IsNullOrWhiteSpace(Qso.Band) ? "—" : Qso.Band;

    public string FrequencyText =>
        Qso.FrequencyMhz is > 0 ? Qso.FrequencyMhz.Value.ToString("0.0000", CultureInfo.InvariantCulture) : "—";

    public string Mode => string.IsNullOrWhiteSpace(Qso.Mode) ? "—" : Qso.Mode;

    public string RstText
    {
        get
        {
            var sent = string.IsNullOrWhiteSpace(Qso.RstSent) ? "–" : Qso.RstSent;
            var received = string.IsNullOrWhiteSpace(Qso.RstReceived) ? "–" : Qso.RstReceived;
            return $"{sent} / {received}";
        }
    }

    public string Country => string.IsNullOrWhiteSpace(Qso.Country) ? "—" : Qso.Country;

    public string Grid => string.IsNullOrWhiteSpace(Qso.GridSquare) ? "—" : Qso.GridSquare;

    public string LotwStatus => Qso.IsLotwConfirmed ? "Confirmed" : Qso.IsLotwSent ? "Uploaded" : "Pending";

    public string Source => Qso.Source;

    public string ToolTipText
    {
        get
        {
            var lines = new List<string>
            {
                $"{Qso.Callsign} · {DateText} {TimeText} UTC",
                $"{Band} · {FrequencyText} MHz · {Mode} · RST {RstText}",
            };

            if (!string.IsNullOrWhiteSpace(Qso.MyCallsign))
            {
                var stationLine = $"My Station: {Qso.MyCallsign}";
                if (!string.IsNullOrWhiteSpace(Qso.MyGridSquare)) stationLine += $" ({Qso.MyGridSquare})";
                lines.Add(stationLine);
            }

            if (!string.IsNullOrWhiteSpace(Qso.Name)) lines.Add($"Name: {Qso.Name}");
            if (!string.IsNullOrWhiteSpace(Qso.Qth)) lines.Add($"QTH: {Qso.Qth}");
            if (!string.IsNullOrWhiteSpace(Qso.Country)) lines.Add($"Country: {Qso.Country}");
            if (!string.IsNullOrWhiteSpace(Qso.Notes)) lines.Add($"Notes: {Qso.Notes}");
            if (!string.IsNullOrWhiteSpace(Qso.Comment)) lines.Add($"Comment: {Qso.Comment}");

            lines.Add(Qso.IsLotwConfirmed
                ? $"LoTW confirmed{(Qso.LotwQslReceivedDate.HasValue ? $" on {Qso.LotwQslReceivedDate:yyyy-MM-dd}" : string.Empty)}"
                : Qso.IsLotwSent ? "LoTW uploaded" : "Not uploaded to LoTW");

            return string.Join(Environment.NewLine, lines);
        }
    }
}
